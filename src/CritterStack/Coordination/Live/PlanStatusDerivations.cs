using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Live;

/// <summary>
/// One derivation of every valid plan's status: the plans and observations it was made from and what
/// <see cref="PlanStatus.ForAll"/> said about them. <see cref="Version"/> is the coordination signal's version read BEFORE the
/// loads, so a change that lands while it is being made leaves it behind the signal. <see cref="Sequence"/> orders derivations.
/// </summary>
public sealed record PlanDerivation(
    PlanRegistry Registry,
    ObservationStores Stores,
    IReadOnlyDictionary<string, PlanStatusView> Statuses,
    long Version,
    DateTimeOffset At,
    long Sequence);

/// <summary>
/// Derives plan status ONCE per change and hands the same result to everyone who wants it (critterstack#22): the page's
/// <see cref="PlanStatusBroadcaster"/> and the supervisor stream's <c>SupervisorFeed</c>, which each loaded every plan and every
/// observation and ran <see cref="PlanStatus.ForAll"/> on their own before. It waits for a change on the
/// <see cref="CoordinationChangeSignal"/>, debounces a burst by <see cref="Debounce"/> (the page's 250 ms: one debounce serves both,
/// since a second, longer one for the stream would re-derive whenever a change landed between the two, which in a burst is every
/// time), derives, and completes <see cref="Next"/>. A consumer that is busy when a derivation lands takes <see cref="Latest"/>, so
/// it can skip one but never falls behind.
/// </summary>
public sealed class PlanStatusDerivations : BackgroundService
{
    private static readonly IReadOnlyDictionary<string, PlanStatusView> none = new Dictionary<string, PlanStatusView>();

    private readonly CoordinationChangeSignal _signal;
    private readonly IPlanReader _plans;
    private readonly IObservationReader _observations;
    private readonly ILogger<PlanStatusDerivations> _logger;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private TaskCompletionSource<PlanDerivation> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PlanDerivation? _latest;
    private long _sequence;
    private long _count;

    public PlanStatusDerivations(CoordinationChangeSignal signal, IPlanReader plans, IObservationReader observations,
        ILogger<PlanStatusDerivations> logger, TimeProvider? clock = null)
    {
        _signal = signal;
        _plans = plans;
        _observations = observations;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>How long a change waits for the rest of its burst (a GitHub sweep can record a dozen observations in a row).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How many derivations this process has made: the seam a test counts them through.</summary>
    public long Count => Interlocked.Read(ref _count);

    /// <summary>The newest derivation made, or null before the first.</summary>
    public PlanDerivation? Latest
    {
        get { lock (_gate) return _latest; }
    }

    /// <summary>Completes with the NEXT derivation made. Take it BEFORE handling <see cref="Latest"/>, so one landing meanwhile
    /// still wakes you.</summary>
    public Task<PlanDerivation> Next
    {
        get { lock (_gate) return _next.Task; }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A change the latest derivation began too early to see is waited for no longer: one that landed while it was
                // being made, or before this loop started, is derived now rather than at the next pulse.
                var changed = _signal.Changed;
                if (_signal.Version == (Latest?.Version ?? 0))
                    await CoordinationChangeSignal.WaitAsync(changed, Timeout.InfiniteTimeSpan, stoppingToken);
                await Task.Delay(Debounce, _clock, stoppingToken);
                await DeriveAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Deriving plan status failed");
            }
        }
    }

    /// <summary>Load the plans and the observations, derive every valid plan once, make it <see cref="Latest"/> and complete
    /// <see cref="Next"/>. Always derives: a caller that can take a recent one asks <see cref="CurrentAsync"/>.</summary>
    public async Task<PlanDerivation> DeriveAsync(CancellationToken ct)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        var version = _signal.Version;
        var at = _clock.GetUtcNow();

        var registry = await _plans.LoadAsync(ct);
        var stores = await _observations.LoadAsync(ct);
        var statuses = registry.All().Any(x => x.IsValid) ? PlanStatus.ForAll(registry, stores) : none;
        Interlocked.Increment(ref _count);

        var derivation = new PlanDerivation(registry, stores, statuses, version, at, sequence);
        TaskCompletionSource<PlanDerivation>? completed = null;
        lock (_gate)
        {
            // Two made at once land in either order; only the one that started later is the newer.
            if (_latest is null || derivation.Sequence > _latest.Sequence)
            {
                _latest = derivation;
                completed = _next;
                _next = new TaskCompletionSource<PlanDerivation>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        completed?.TrySetResult(derivation);
        return derivation;
    }

    /// <summary>True when <paramref name="derivation"/> still stands: the store has not changed since its loads began and it is
    /// younger than <paramref name="freshFor"/>, which bounds what moves with no event (a lease running out, a red default
    /// branch kept in memory).</summary>
    public bool IsFresh(PlanDerivation derivation, TimeSpan freshFor)
        => derivation.Version == _signal.Version && _clock.GetUtcNow() - derivation.At < freshFor;

    /// <summary><see cref="Latest"/> when it is fresh (<see cref="IsFresh"/>), else a derivation of its own.</summary>
    public Task<PlanDerivation> CurrentAsync(TimeSpan freshFor, CancellationToken ct)
        => Latest is { } latest && IsFresh(latest, freshFor) ? Task.FromResult(latest) : DeriveAsync(ct);
}
