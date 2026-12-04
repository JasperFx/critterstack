using System.Text.Json;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Live;

/// <summary>A plan's derived status, re-computed after the store changed — what the browser folds
/// instead of polling. Wire type <c>plan_status_updated</c>.</summary>
public record PlanStatusUpdated(string Slug, PlanStatusView Status) : CritterStackEvent;

/// <summary>
/// Turns each derivation <see cref="PlanStatusDerivations"/> makes into <see cref="PlanStatusUpdated"/> events on the SignalR
/// batch, pushing only the plans whose derived status actually differs from what was last pushed. It derives nothing itself
/// (critterstack#22): the change signal, the debounce and the one <see cref="PlanStatus.ForAll"/> per change are the shared
/// derivation's, which the supervisor stream reads too. Pushing the full derived view rather than a "something changed" nudge
/// keeps the frontend's fold trivial — the payload is byte-for-byte what <c>GET /api/plans/{slug}/status</c> returns.
/// </summary>
public sealed class PlanStatusBroadcaster : BackgroundService
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PlanStatusDerivations _derivations;
    private readonly SignalRBatchAccumulator _accumulator;
    private readonly ILogger<PlanStatusBroadcaster> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _lastPushed = new();
    private long _pushedSequence;

    public PlanStatusBroadcaster(
        PlanStatusDerivations derivations,
        SignalRBatchAccumulator accumulator,
        ILogger<PlanStatusBroadcaster> logger)
    {
        _derivations = derivations;
        _accumulator = accumulator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Next is taken before Latest is read, so a derivation landing in between still wakes the loop.
                var next = _derivations.Next;
                if (_derivations.Latest is { } latest && latest.Sequence > Interlocked.Read(ref _pushedSequence)) Push(latest);
                else await next.WaitAsync(stoppingToken);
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

    /// <summary>Push what <paramref name="derivation"/> changed since the last push. Returns how many plans were pushed. A
    /// derivation older than one already pushed pushes nothing, so the page never steps back.</summary>
    public int Push(PlanDerivation derivation)
    {
        var pushed = new List<CritterStackEvent>();
        lock (_gate)
        {
            if (derivation.Sequence < _pushedSequence) return 0;
            Interlocked.Exchange(ref _pushedSequence, derivation.Sequence);

            foreach (var (slug, status) in derivation.Statuses)
            {
                var json = JsonSerializer.Serialize(status, jsonOptions);

                if (_lastPushed.TryGetValue(slug, out var last) && last == json) continue;

                _lastPushed[slug] = json;
                pushed.Add(new PlanStatusUpdated(slug, status));
            }

            if (pushed.Count > 0) _accumulator.Enqueue(pushed);
        }

        return pushed.Count;
    }

    /// <summary>Derive now and push what changed. Returns how many plans were pushed. Public so tests can drive it
    /// deterministically.</summary>
    public async Task<int> BroadcastAsync(CancellationToken ct) => Push(await _derivations.DeriveAsync(ct));
}
