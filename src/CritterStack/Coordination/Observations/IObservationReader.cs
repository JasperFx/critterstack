using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Observations;

/// <summary>
/// Loads the read model the status derivation consumes. <see cref="PlanStatus.For"/> stays a
/// pure, synchronous function over an <see cref="ObservationStores"/> snapshot; this is the one
/// async step in front of it, and it is per request on purpose — the store is the system of
/// record, the snapshot is a view of it, and a localhost tool reading a few dozen documents per
/// call needs no warm cache to keep coherent. When subscription-backed push lands (issue #3) a
/// subscription can maintain a warm snapshot behind this same interface.
/// </summary>
public interface IObservationReader
{
    Task<ObservationStores> LoadAsync(CancellationToken ct);
}

/// <summary>
/// The production reader, over the store's inline snapshots. Written to
/// <see cref="IDocumentSessionFactory"/> — the JasperFx.Events document contract — so it names
/// no store; the Wolverine integration registers the host's store as that factory.
/// </summary>
public sealed class CritterStackObservationReader : IObservationReader
{
    private readonly IDocumentSessionFactory _store;
    private readonly global::Bobcat.Ui.Runs.MonitorRunRegistry? _runs;
    private readonly CheckCountsCache? _checkCounts;
    private readonly GitHubSweepHealth? _gitHubHealth;
    private readonly NuGet.NuGetFeeds? _feeds;
    private readonly Leads.LeadPresence? _leads;
    private readonly SessionActivityCache? _sessionActivity;
    private readonly SpecEvidenceMemory _specs;

    /// <param name="runs">The run console's registry, when it is composed into this host: the source of
    /// a running gate's live progress. Absent, gates simply carry none.</param>
    /// <param name="checkCounts">Open PRs' CI counts from the GitHub sweep, in memory. Absent, a PR
    /// carries its verdict and no counts.</param>
    /// <param name="gitHubHealth">Why the GitHub sweep cannot see GitHub. Absent, a never-observed node says nothing.</param>
    /// <param name="leads">The plans' leads heard from lately, in memory. Absent, no lead is heard from.</param>
    /// <param name="sessionActivity">Each session's latest activity from the session sweep, in memory. Absent, a
    /// session's activity is its last stored transition.</param>
    /// <param name="specs">The spec evidence folded in memory and kept level with its stream (critterstack#18). Absent, this
    /// reader keeps its own.</param>
    public CritterStackObservationReader(IDocumentSessionFactory store, global::Bobcat.Ui.Runs.MonitorRunRegistry? runs = null,
        CheckCountsCache? checkCounts = null, GitHubSweepHealth? gitHubHealth = null, NuGet.NuGetFeeds? feeds = null, Leads.LeadPresence? leads = null,
        Sessions.SessionActivityCache? sessionActivity = null, SpecEvidenceMemory? specs = null)
    {
        _specs = specs ?? new SpecEvidenceMemory();
        _leads = leads;
        _sessionActivity = sessionActivity;
        _feeds = feeds;
        _gitHubHealth = gitHubHealth;
        _store = store;
        _runs = runs;
        _checkCounts = checkCounts;
    }

    public async Task<ObservationStores> LoadAsync(CancellationToken ct)
    {
        await using var session = _store.QuerySession();

        var gitHub = new GitHubStatusCache();
        foreach (var state in await session.Query<GitHubIssueState>().ToListAsync(ct))
        {
            gitHub.Upsert(state.Latest);
        }

        var pins = new PackagePinCache();
        foreach (var state in await session.Query<PackagePinState>().ToListAsync(ct))
        {
            pins.Upsert(state.Latest);
        }

        var nuGet = new NuGetStatusCache();
        foreach (var state in await session.Query<PackageFeedState>().ToListAsync(ct))
        {
            nuGet.Upsert(state.Latest);
        }

        var baselines = new PublishBaselines();
        foreach (var baseline in await session.Query<PublishBaseline>().ToListAsync(ct))
        {
            baselines.Capture(baseline.Plan, baseline.NodeId, baseline.BaselineVersion);
        }

        var runs = new BobcatStatusCache();
        if (await session.LoadAsync<BobcatRunsState>(BobcatRunsState.Key, ct) is { } bobcat)
        {
            runs.Upsert(bobcat.Latest);
        }

        // Not the document (critterstack#18): it held every verdict on the board and every read paid for all of it. The
        // memory folds only what the stream gained since the last read, usually nothing.
        var specs = await _specs.ReadAsync(session, ct);

        var sessions = new AgentSessionCache();
        // A snapshot written while these events folded to nothing (critterstack before #17) holds no observation: skipped, and the
        // session's next observation fills it.
        foreach (var state in await session.Query<AgentSessionState>().ToListAsync(ct))
        {
            if (state.Latest?.SessionId is not null) sessions.Upsert(state.Latest);
        }

        var claims = new ClaimSnapshot(await session.Query<NodeClaim>().ToListAsync(ct));

        // Declarations join the observed sessions HERE, once, so the roster, a plan's
        // claim health and claim correlation all read the same list — and the merge's one rule (a
        // declaration never overrules the probe) cannot be applied in one place and missed in another.
        var declarations = new AgentDeclarationCache((await session.Query<AgentDeclaration>().ToListAsync(ct)).Where(x => x.SessionId is not null));
        var merged = AgentDeclarations.Merge(sessions, declarations, DateTimeOffset.UtcNow, Environment.MachineName);

        var repositories = new RepositoryRegistry(
            (await session.Query<RepositoryRecord>().ToListAsync(ct)).Where(x => !x.Archived));

        // A run whose critterstack gate exec process is gone is abandoned now, not six hours from now.
        var machine = Environment.MachineName;
        var gates = new Gates.GateEvidenceCache(await session.Query<Gates.GateEvidence>().ToListAsync(ct), DateTimeOffset.UtcNow,
            run => Gates.GateRunLiveness.IsGone(run, machine, Gates.GateRunLiveness.IsAlive));
        var live = new Gates.LiveRunCache(_runs?.ReadAll(all => all
            .Where(r => !r.Finished && !r.Orphaned)
            .Select(Gates.LiveRunProgress.From)
            .ToList()));

        // What supervisors asserted lately (critterstack#8): a pending one is laid over what the sweeps observed, so a node waiting
        // on it advances, and both halves are kept so the stream reports and a judge reads only what was observed.
        var readAt = DateTimeOffset.UtcNow;
        var since = readAt - Supervisor.AssertionCache.Window;
        var assertions = new Supervisor.AssertionCache(
            (await session.Query<Supervisor.AssertedObservation>().ToListAsync(ct)).Where(x => (x.JudgedAt ?? x.RecordedAt) > since), readAt);
        var (laidGitHub, laidNuGet) = Supervisor.AssertedObservations.Overlay(gitHub, nuGet, assertions.Pending,
            repo => _checkCounts?.BaseFor(repo)?.Health.Branch);

        return new ObservationStores(laidGitHub, pins, laidNuGet, baselines, runs, specs, claims, merged)
        {
            Assertions = assertions,
            ObservedGitHub = gitHub,
            ObservedNuGet = nuGet,
            Leads = _leads ?? new Leads.LeadPresence(),
            Declarations = declarations,
            Repositories = repositories,
            Gates = gates,
            LiveRuns = live,
            // Which tests a red gate's runs failed: memory, read only for the runs a red gate names, never stored.
            FailingTests = _runs is { } registry
                ? new Gates.FailingTestCache(runId => registry.Read(runId, Gates.GateFailures.From))
                : new Gates.FailingTestCache(),
            CheckCounts = _checkCounts ?? new CheckCountsCache(),
            SessionActivity = _sessionActivity ?? new SessionActivityCache(),
            Reviews = new Reviews.ReviewCache(await session.Query<Reviews.ReviewRecord>().ToListAsync(ct)),
            Progress = (await session.Query<Progress.ProgressRecord>().ToListAsync(ct)).Where(x => x.ProgressId is not null).ToList(),
            MergeRequests = (await session.Query<Merging.MergeRequestRecord>().ToListAsync(ct)).Where(x => x.Plan is not null).ToList(),
            GitHubProblem = _gitHubHealth?.Problem(DateTimeOffset.UtcNow),
            FolderFeeds = _feeds?.FolderFeeds() ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };
    }
}

/// <summary>Hands back a fixed snapshot — the test double.</summary>
public sealed class FixedObservationReader : IObservationReader
{
    private readonly ObservationStores _stores;

    public FixedObservationReader(ObservationStores stores)
    {
        _stores = stores;
    }

    public Task<ObservationStores> LoadAsync(CancellationToken ct) => Task.FromResult(_stores);
}
