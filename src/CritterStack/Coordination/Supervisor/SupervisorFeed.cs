using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Supervisor;

/// <summary>
/// Feeds the supervisor stream (critterstack#8). A PASS takes every plan's derived status, the one the plan page shows, and the
/// monitors' facts, and appends what changed since the last pass as stored events, with the new baseline in the same commit. The
/// derivation is the shared one (<see cref="PlanStatusDerivations"/>, critterstack#22): every derivation a change makes is handed
/// here as well as to the page, so a change costs one load and one <see cref="PlanStatus.ForAll"/>. With no derivation for
/// <see cref="Interval"/>, a pass catches what is only in memory and moves with no event (a default branch's CI, the sweep's rate
/// limit, a claim's lease running out): it reuses the latest derivation while that is fresh, and derives alone only when none is.
/// Between passes an EPHEMERAL look, every few seconds, sends the facts kept only in memory: CI counts and session activity. Reads
/// only; it starts nothing.
/// </summary>
public sealed class SupervisorFeed : BackgroundService
{
    private readonly SupervisorLog _log;
    private readonly PlanStatusDerivations _derivations;
    private readonly IDocumentSessionFactory _store;
    private readonly ILogger<SupervisorFeed> _logger;
    private readonly GitHubSweepHealth? _health;
    private readonly CheckCountsCache? _checkCounts;
    private readonly SessionActivityCache? _sessionActivity;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _pass = new(1, 1);

    private SupervisorBaseline? _baseline;
    private bool _loaded;
    private long _passedSequence;
    private IReadOnlyList<SupervisorFact> _openPrs = [];
    private IReadOnlyDictionary<string, SupervisorFact> _sessions = new Dictionary<string, SupervisorFact>();
    private readonly Dictionary<string, (SupervisorCounts? Counts, string Failed)> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset Activity, DateTimeOffset Sent)> _activity = new(StringComparer.Ordinal);
    private DateTimeOffset _trimmedAt = DateTimeOffset.MinValue;

    public SupervisorFeed(SupervisorLog log, PlanStatusDerivations derivations, IDocumentSessionFactory store, ILogger<SupervisorFeed> logger,
        GitHubSweepHealth? health = null, CheckCountsCache? checkCounts = null, SessionActivityCache? sessionActivity = null,
        TimeProvider? clock = null)
    {
        _log = log;
        _derivations = derivations;
        _store = store;
        _logger = logger;
        _health = health;
        _checkCounts = checkCounts;
        _sessionActivity = sessionActivity;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The longest the feed goes without a pass when no derivation arrives.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How old a derivation the interval pass takes rather than deriving alone, when the store has not changed since it
    /// was made. Short beside <see cref="Interval"/>, so what moves with no event is still caught within about an interval.</summary>
    public TimeSpan FreshFor { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan EphemeralInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A session's activity goes out at most this often.</summary>
    public static readonly TimeSpan ActivityEvery = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ephemeral = ephemeralLoopAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Next is taken before Latest is read, so a derivation landing in between still wakes the loop.
                var next = _derivations.Next;
                if (_derivations.Latest is { } latest && latest.Sequence > Interlocked.Read(ref _passedSequence))
                    await PassAsync(latest, stoppingToken);
                else if (_derivations.Latest is null || !await arrivedAsync(next, stoppingToken))
                    // Nothing derived yet, or nothing for an interval: a pass of its own, over the latest derivation while it is
                    // fresh. One it has to make comes back through Next already passed.
                    await IntervalPassAsync(stoppingToken);
                else continue;

                var now = _clock.GetUtcNow();
                if (now - _trimmedAt > TimeSpan.FromHours(1))
                {
                    _trimmedAt = now;
                    await _log.TrimAsync(_trimmedAt, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "The supervisor stream's pass failed");
                try { await Task.Delay(Interval, _clock, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        try { await ephemeral; }
        catch (OperationCanceledException) { }
    }

    /// <summary>True when a derivation arrived within <see cref="Interval"/>, false when the interval ran out first.</summary>
    private async Task<bool> arrivedAsync(Task<PlanDerivation> next, CancellationToken ct)
    {
        if (next.IsCompleted) return true;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = await Task.WhenAny(next, Task.Delay(Interval, _clock, timeout.Token));
        ct.ThrowIfCancellationRequested();
        timeout.Cancel();
        return first == next;
    }

    private async Task ephemeralLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(EphemeralInterval, _clock, ct);
                LookEphemeral(_clock.GetUtcNow());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "The supervisor stream's ephemeral look failed");
            }
        }
    }

    /// <summary>A pass over a derivation made now (it goes to the page too). Public so tests can drive it.</summary>
    public async Task<IReadOnlyList<SupervisorEvent>> PassAsync(CancellationToken ct)
        => await PassAsync(await _derivations.DeriveAsync(ct), ct);

    /// <summary>The pass the interval makes when no derivation arrived: over the latest one while it is fresh
    /// (<see cref="FreshFor"/>), else over one of its own.</summary>
    public async Task<IReadOnlyList<SupervisorEvent>> IntervalPassAsync(CancellationToken ct)
        => await PassAsync(await _derivations.CurrentAsync(FreshFor, ct), ct);

    /// <summary>One pass over <paramref name="derivation"/>: what changed since the last pass, appended with the new baseline in
    /// one commit. The first pass a store ever sees records the baseline and says nothing, since everything would be "new". A
    /// derivation older than one already passed is skipped, so the stream never steps back.</summary>
    public async Task<IReadOnlyList<SupervisorEvent>> PassAsync(PlanDerivation derivation, CancellationToken ct)
    {
        await _pass.WaitAsync(ct);
        try
        {
            if (derivation.Sequence < Interlocked.Read(ref _passedSequence)) return [];

            await _log.InitializeAsync(ct);
            if (!_loaded)
            {
                await using var session = _store.QuerySession();
                _baseline = await session.LoadAsync<SupervisorBaseline>(SupervisorBaseline.Key, ct);
                _loaded = true;
            }

            var now = _clock.GetUtcNow();
            var stores = derivation.Stores;
            var facts = SupervisorFacts.Of(derivation.Registry, derivation.Statuses, stores, _health?.State(now) ?? GitHubSweepState.Healthy, now);

            var drafts = _baseline is null ? [] : SupervisorFacts.Diff(_baseline.Facts, facts, now, _baseline.At);
            var next = new SupervisorBaseline
            {
                At = now,
                Facts = facts.ToDictionary(x => x.Key, x => new Dictionary<string, string?>(x.Value.Fields, StringComparer.Ordinal), StringComparer.Ordinal)
            };

            IReadOnlyList<SupervisorEvent> appended = [];
            if (drafts.Count > 0 || _baseline is null || !same(_baseline.Facts, next.Facts))
            {
                appended = await _log.AppendAsync(drafts, session => session.Store(next), ct);
                _baseline = next;
            }

            _log.SetNeeds(SupervisorFacts.OpenNeeds(facts, now));
            _openPrs = facts.Values.Where(x => x.Key.StartsWith("pr/", StringComparison.Ordinal) && x["state"] is "open" or "draft").ToList();
            _sessions = facts.Values.Where(x => x.Key.StartsWith("session/", StringComparison.Ordinal) && (x.Nodes.Count > 0 || x.Plans is not null))
                .ToDictionary(x => x["session"]!, StringComparer.Ordinal);

            // Passed only once its baseline is committed: a pass that failed is tried again over the latest derivation.
            Interlocked.Exchange(ref _passedSequence, derivation.Sequence);
            return appended;
        }
        finally
        {
            _pass.Release();
        }
    }

    private static bool same(Dictionary<string, Dictionary<string, string?>> a, Dictionary<string, Dictionary<string, string?>> b)
        => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var other)
                                           && x.Value.Count == other.Count
                                           && x.Value.All(f => other.TryGetValue(f.Key, out var v) && v == f.Value));

    /// <summary>
    /// One look at what is kept only in memory: each open PR's CI counts when they moved, and each session's activity at most once a
    /// minute. Ephemeral events, never stored; a snapshot carries the latest of each. Public so tests can drive it.
    /// </summary>
    public IReadOnlyList<SupervisorEvent> LookEphemeral(DateTimeOffset now)
    {
        var published = new List<SupervisorEvent>();

        if (_checkCounts is not null)
        {
            var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pr in _openPrs)
            {
                var name = $"{pr["repo"]}#{pr["number"]}";
                open.Add(name);
                var live = _checkCounts.LiveFor(name);
                var counts = live?.Counts is { } c ? new SupervisorCounts(c.Running, c.Passed, c.Failed, c.Total) : null;
                // critterstack#38: which checks failed and how each ended, so a job cancelled at its time cap reads apart from a test failure.
                var failed = live?.FailedChecks is { Count: > 0 } checks ? checks : null;
                var failedKey = string.Join("\n", failed?.Select(x => $"{x.Name}\t{x.Conclusion}") ?? []);
                if (counts is null || (_counts.TryGetValue(name, out var last) && last.Counts == counts && last.Failed == failedKey)) continue;

                _counts[name] = (counts, failedKey);
                published.Add(_log.Publish(new SupervisorEvent
                {
                    Kind = SupervisorKinds.CiProgress, At = now, Source = "github", Nodes = pr.Nodes, Repository = pr["repo"],
                    Pr = int.TryParse(pr["number"], out var n) ? n : null, Url = pr["url"], Sha = pr["head"], Counts = counts,
                    FailedChecks = failed,
                    Summary = $"{name} CI: {counts.Passed} passed, {counts.Failed} failed, {counts.Running} running of {counts.Total}"
                              + (failed is null ? "" : $" (failed: {FailedCheckWords.Of(failed)})")
                }, $"ci/{name}"));
            }

            foreach (var gone in _counts.Keys.Where(x => !open.Contains(x)).ToList())
            {
                _counts.Remove(gone);
                _log.Publish(new SupervisorEvent { Kind = SupervisorKinds.CiProgress, At = now }, $"ci/{gone}", ends: true);
            }
        }

        if (_sessionActivity is not null)
        {
            foreach (var (session, activity) in _sessionActivity.All())
            {
                var known = _activity.GetValueOrDefault(session);
                if (activity <= known.Activity || now - known.Sent < ActivityEvery) continue;

                _activity[session] = (activity, now);
                published.Add(_log.Publish(new SupervisorEvent
                {
                    Kind = SupervisorKinds.SessionActivity, At = now, Source = SupervisorFilter.SessionSource, Session = session,
                    Nodes = _sessions.GetValueOrDefault(session)?.Nodes ?? [], Plans = _sessions.GetValueOrDefault(session)?.Plans,
                    State = "active", Detail = activity.ToString("O"),
                    Summary = $"session {session} was active at {activity:u}"
                }, $"session/{session}"));
            }
        }

        return published;
    }
}

/// <summary>A Bobcat run on a plan node, as ephemeral activity on the supervisor stream: the hook critterstack#16 left for it.</summary>
public sealed class SupervisorRunSink : INodeActivitySink
{
    private readonly SupervisorLog _log;

    public SupervisorRunSink(SupervisorLog log) => _log = log;

    public void Publish(NodeRunActivity activity)
    {
        var run = activity.Run;
        // A size nobody announced stays unknown: falling back to the count so far read "3 done of 3" … "33 done of 33" (critterstack#25).
        var (counts, done) = run.Progress is { } live
            ? (new SupervisorCounts(live.InFlight, live.Passed ?? 0, live.Failed ?? 0, live.Total), live.Done)
            : (new SupervisorCounts(0, run.Passed ?? 0, run.Failed ?? 0, run.Total ?? (run.State == "running" ? null : run.Finished)), run.Finished);
        _log.Publish(new SupervisorEvent
        {
            Kind = activity.Kind, At = activity.At, Source = "bobcat", Nodes = [new SupervisorNode(activity.Plan, activity.Node)],
            RunId = run.RunId, Tag = run.Tag, Session = run.Session, State = run.State, Url = run.Href, Counts = counts,
            Detail = run.Step is null ? run.Suite : $"{run.Suite} (step {run.Step})",
            Summary = activity.Kind switch
            {
                NodeRunActivityKinds.Started => $"run of {run.Suite} started for {activity.Plan}/{activity.Node}",
                NodeRunActivityKinds.Finished => $"run of {run.Suite} for {activity.Plan}/{activity.Node} finished: {run.State}",
                _ => $"run of {run.Suite} for {activity.Plan}/{activity.Node}: {done} done"
                     + (counts.Total is { } total ? $" of {total}" : ", size not known yet")
            }
        }, $"run/{run.RunId}", ends: activity.Kind == NodeRunActivityKinds.Finished);
    }
}

/// <summary>
/// Judges each asserted observation against what the sweeps observed since (critterstack#8): confirmed when a sweep observed the fact,
/// contradicted when a sweep read the subject after the assertion and its grace and did not. The verdict is appended to the
/// assertion's stream, so the node and the stream both say it. Woken by the store and on an interval, since a read that is not news
/// appends nothing.
/// </summary>
public sealed class AssertedObservationJudge : BackgroundService
{
    private readonly IObservationReader _observations;
    private readonly IDocumentSessionFactory _store;
    private readonly ObservationReads _reads;
    private readonly AssertionGrace _grace;
    private readonly Wolverine.Runtime.IWolverineRuntime _runtime;
    private readonly CoordinationChangeSignal _signal;
    private readonly ILogger<AssertedObservationJudge> _logger;

    public AssertedObservationJudge(IObservationReader observations, IDocumentSessionFactory store, ObservationReads reads, AssertionGrace grace,
        Wolverine.Runtime.IWolverineRuntime runtime, CoordinationChangeSignal signal, ILogger<AssertedObservationJudge> logger)
    {
        _store = store;
        _observations = observations;
        _reads = reads;
        _grace = grace;
        _runtime = runtime;
        _signal = signal;
        _logger = logger;
    }

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var changed = _signal.Changed;
            try
            {
                await JudgeAsync(stoppingToken);
                await CoordinationChangeSignal.WaitAsync(changed, Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Judging asserted observations failed");
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>One look at every assertion still open to a verdict. Returns the verdicts recorded.</summary>
    public async Task<IReadOnlyList<AssertedObservation>> JudgeAsync(CancellationToken ct)
    {
        // Nothing awaits a verdict, which is nearly always: no need to read every observation to find that out.
        await using (var session = _store.QuerySession())
        {
            var open = await session.Query<AssertedObservation>().Where(x => x.State != AssertionStates.Confirmed).Take(1).ToListAsync(ct);
            if (open.Count == 0) return [];
        }

        var stores = await _observations.LoadAsync(ct);
        var judged = new List<AssertedObservation>();
        foreach (var assertion in stores.Assertions.All.Where(x => x.State is AssertionStates.Pending or AssertionStates.Contradicted))
        {
            if (AssertedObservations.Judge(assertion, stores.ObservedGitHub, stores.ObservedNuGet, _reads.LastRead, _grace) is not { } verdict) continue;
            if (verdict.Verdict == assertion.State) continue;

            var result = await new Wolverine.Runtime.MessageBus(_runtime).InvokeAsync<AssertionResult>(
                new JudgeAssertedObservation(assertion.AssertionId, verdict.Verdict, verdict.ObservedAt, verdict.Detail), ct);
            if (result is { Appended: true, Assertion: { } recorded }) judged.Add(recorded);
        }

        return judged;
    }
}
