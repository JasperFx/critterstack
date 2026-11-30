using Stoat.Coordination.GitHub;
using Stoat.Coordination.Live;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;

namespace Stoat.Coordination.Supervisor;

/// <summary>
/// Feeds the supervisor stream (critterstack#8). A PASS derives every plan's status and the monitors' facts, as the plan page does,
/// and appends what changed since the last pass as stored events, with the new baseline in the same commit. It runs when the store
/// changes (the coordination signal, debounced) and on an interval, which catches what is only in memory and moves with no event: a
/// default branch's CI, the sweep's rate limit, a claim's lease running out. Between passes an EPHEMERAL look, every few seconds,
/// sends the facts kept only in memory: CI counts and session activity. Reads only; it starts nothing.
/// </summary>
public sealed class SupervisorFeed : BackgroundService
{
    private readonly SupervisorLog _log;
    private readonly IPlanReader _plans;
    private readonly IObservationReader _observations;
    private readonly IDocumentSessionFactory _store;
    private readonly CoordinationChangeSignal _signal;
    private readonly ILogger<SupervisorFeed> _logger;
    private readonly GitHubSweepHealth? _health;
    private readonly CheckCountsCache? _checkCounts;
    private readonly SessionActivityCache? _sessionActivity;
    private readonly SemaphoreSlim _pass = new(1, 1);

    private SupervisorBaseline? _baseline;
    private bool _loaded;
    private IReadOnlyList<SupervisorFact> _openPrs = [];
    private IReadOnlyDictionary<string, IReadOnlyList<SupervisorNode>> _sessionNodes = new Dictionary<string, IReadOnlyList<SupervisorNode>>();
    private readonly Dictionary<string, SupervisorCounts?> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset Activity, DateTimeOffset Sent)> _activity = new(StringComparer.Ordinal);
    private DateTimeOffset _trimmedAt = DateTimeOffset.MinValue;

    public SupervisorFeed(SupervisorLog log, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        CoordinationChangeSignal signal, ILogger<SupervisorFeed> logger, GitHubSweepHealth? health = null, CheckCountsCache? checkCounts = null,
        SessionActivityCache? sessionActivity = null)
    {
        _log = log;
        _plans = plans;
        _observations = observations;
        _store = store;
        _signal = signal;
        _logger = logger;
        _health = health;
        _checkCounts = checkCounts;
        _sessionActivity = sessionActivity;
    }

    /// <summary>The longest a pass waits with no change in the store.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan EphemeralInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A session's activity goes out at most this often.</summary>
    public static readonly TimeSpan ActivityEvery = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ephemeral = ephemeralLoopAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var changed = _signal.Changed;
            try
            {
                await PassAsync(stoppingToken);
                if (DateTimeOffset.UtcNow - _trimmedAt > TimeSpan.FromHours(1))
                {
                    _trimmedAt = DateTimeOffset.UtcNow;
                    await _log.TrimAsync(_trimmedAt, stoppingToken);
                }

                await CoordinationChangeSignal.WaitAsync(changed, Interval, stoppingToken);
                await Task.Delay(Debounce, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "The supervisor stream's pass failed");
                try { await Task.Delay(Interval, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        try { await ephemeral; }
        catch (OperationCanceledException) { }
    }

    private async Task ephemeralLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(EphemeralInterval, ct);
                LookEphemeral(DateTimeOffset.UtcNow);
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

    /// <summary>One pass: what changed since the last one, appended. The first pass a store ever sees records the baseline and says
    /// nothing, since everything would be "new". Public so tests can drive it.</summary>
    public async Task<IReadOnlyList<SupervisorEvent>> PassAsync(CancellationToken ct)
    {
        await _pass.WaitAsync(ct);
        try
        {
            await _log.InitializeAsync(ct);
            if (!_loaded)
            {
                await using var session = _store.QuerySession();
                _baseline = await session.LoadAsync<SupervisorBaseline>(SupervisorBaseline.Key, ct);
                _loaded = true;
            }

            var now = DateTimeOffset.UtcNow;
            var registry = await _plans.LoadAsync(ct);
            var stores = await _observations.LoadAsync(ct);
            var statuses = registry.All().Any(x => x.IsValid)
                ? PlanStatus.ForAll(registry, stores)
                : new Dictionary<string, PlanStatusView>();
            var facts = SupervisorFacts.Of(registry, statuses, stores, _health?.State(now) ?? GitHubSweepState.Healthy, now);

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
            _sessionNodes = facts.Values.Where(x => x.Key.StartsWith("session/", StringComparison.Ordinal) && x.Nodes.Count > 0)
                .ToDictionary(x => x["session"]!, x => x.Nodes, StringComparer.Ordinal);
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
                var counts = _checkCounts.For(name) is { } c ? new SupervisorCounts(c.Running, c.Passed, c.Failed, c.Total) : null;
                if (counts is null || (_counts.TryGetValue(name, out var last) && last == counts)) continue;

                _counts[name] = counts;
                published.Add(_log.Publish(new SupervisorEvent
                {
                    Kind = SupervisorKinds.CiProgress, At = now, Source = "github", Nodes = pr.Nodes, Repository = pr["repo"],
                    Pr = int.TryParse(pr["number"], out var n) ? n : null, Url = pr["url"], Sha = pr["head"], Counts = counts,
                    Summary = $"{name} CI: {counts.Passed} passed, {counts.Failed} failed, {counts.Running} running of {counts.Total}"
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
                    Kind = SupervisorKinds.SessionActivity, At = now, Source = "sessions", Session = session,
                    Nodes = _sessionNodes.GetValueOrDefault(session) ?? [], State = "active", Detail = activity.ToString("O"),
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
        var counts = run.Progress is { } live
            ? new SupervisorCounts(live.InFlight, live.Passed ?? 0, live.Failed ?? 0, live.Total ?? live.Done)
            : new SupervisorCounts(0, run.Passed ?? 0, run.Failed ?? 0, run.Total ?? run.Finished);
        _log.Publish(new SupervisorEvent
        {
            Kind = activity.Kind, At = activity.At, Source = "bobcat", Nodes = [new SupervisorNode(activity.Plan, activity.Node)],
            RunId = run.RunId, Tag = run.Tag, Session = run.Session, State = run.State, Url = run.Href, Counts = counts,
            Detail = run.Step is null ? run.Suite : $"{run.Suite} (step {run.Step})",
            Summary = activity.Kind switch
            {
                NodeRunActivityKinds.Started => $"run of {run.Suite} started for {activity.Plan}/{activity.Node}",
                NodeRunActivityKinds.Finished => $"run of {run.Suite} for {activity.Plan}/{activity.Node} finished: {run.State}",
                _ => $"run of {run.Suite} for {activity.Plan}/{activity.Node}: {counts.Passed + counts.Failed} done of {counts.Total}"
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
