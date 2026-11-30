using System.Text.Json;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;

namespace Stoat.Coordination.Live;

/// <summary>A plan's derived status, re-computed after the store changed — what the browser folds
/// instead of polling. Wire type <c>plan_status_updated</c>.</summary>
public record PlanStatusUpdated(string Slug, PlanStatusView Status) : StoatEvent;

/// <summary>
/// Turns pulses on <see cref="CoordinationChangeSignal"/> into <see cref="PlanStatusUpdated"/>
/// events on the SignalR batch: wait for a change, debounce a burst (a GitHub sweep can record
/// a dozen observations in a row), re-derive every valid plan from one snapshot, and push only
/// the plans whose derived status actually differs from what was last pushed. Pushing the full
/// derived view rather than a "something changed" nudge keeps the frontend's fold trivial —
/// the payload is byte-for-byte what <c>GET /api/plans/{slug}/status</c> returns.
/// </summary>
public sealed class PlanStatusBroadcaster : BackgroundService
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly CoordinationChangeSignal _signal;
    private readonly IPlanReader _plans;
    private readonly IObservationReader _observations;
    private readonly SignalRBatchAccumulator _accumulator;
    private readonly ILogger<PlanStatusBroadcaster> _logger;
    private readonly Dictionary<string, string> _lastPushed = new();

    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(250);

    public PlanStatusBroadcaster(
        CoordinationChangeSignal signal,
        IPlanReader plans,
        IObservationReader observations,
        SignalRBatchAccumulator accumulator,
        ILogger<PlanStatusBroadcaster> logger)
    {
        _signal = signal;
        _plans = plans;
        _observations = observations;
        _accumulator = accumulator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var changed = _signal.Changed;
                await CoordinationChangeSignal.WaitAsync(changed, Timeout.InfiniteTimeSpan, stoppingToken);
                await Task.Delay(Debounce, stoppingToken);
                await BroadcastAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Plan status broadcast failed");
            }
        }
    }

    /// <summary>Re-derive and push what changed. Returns how many plans were pushed. Public so
    /// tests can drive it deterministically.</summary>
    public async Task<int> BroadcastAsync(CancellationToken ct)
    {
        var registry = await _plans.LoadAsync(ct);
        if (registry.All().All(x => !x.IsValid)) return 0;

        var all = PlanStatus.ForAll(registry, await _observations.LoadAsync(ct));
        var pushed = new List<StoatEvent>();

        foreach (var (slug, status) in all)
        {
            var json = JsonSerializer.Serialize(status, jsonOptions);

            if (_lastPushed.TryGetValue(slug, out var last) && last == json) continue;

            _lastPushed[slug] = json;
            pushed.Add(new PlanStatusUpdated(slug, status));
        }

        if (pushed.Count > 0) _accumulator.Enqueue(pushed);
        return pushed.Count;
    }
}
