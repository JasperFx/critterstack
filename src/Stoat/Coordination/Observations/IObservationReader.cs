using Stoat.Coordination.Repositories;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Sessions;

namespace Stoat.Coordination.Observations;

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
public sealed class StoatObservationReader : IObservationReader
{
    private readonly IDocumentSessionFactory _store;
    private readonly Stoat.Console.Runs.MonitorRunRegistry? _runs;
    private readonly CheckCountsCache? _checkCounts;
    private readonly PlanRunners.PlanRunnerRegistry? _planRunners;
    private readonly GitHubSweepHealth? _gitHubHealth;
    private readonly NuGet.NuGetFeeds? _feeds;
    private readonly SessionActivityCache? _sessionActivity;

    /// <param name="runs">The run console's registry, when it is composed into this host: the source of
    /// a running gate's live progress (stoat#99). Absent, gates simply carry none.</param>
    /// <param name="checkCounts">Open PRs' CI counts from the GitHub sweep, in memory. Absent, a PR
    /// carries its verdict and no counts.</param>
    /// <param name="planRunners">The resident plan runners (stoat#124): which re-verifying gates the integration branch
    /// has moved past. Absent, no gate is ever stale by branch.</param>
    /// <param name="gitHubHealth">Why the GitHub sweep cannot see GitHub (stoat#168). Absent, a never-observed node says nothing.</param>
    /// <param name="sessionActivity">Each session's latest activity from the session sweep (stoat#272), in memory. Absent, a
    /// session's activity is its last stored transition.</param>
    public StoatObservationReader(IDocumentSessionFactory store, Stoat.Console.Runs.MonitorRunRegistry? runs = null,
        CheckCountsCache? checkCounts = null, PlanRunners.PlanRunnerRegistry? planRunners = null,
        GitHubSweepHealth? gitHubHealth = null, NuGet.NuGetFeeds? feeds = null, SessionActivityCache? sessionActivity = null)
    {
        _sessionActivity = sessionActivity;
        _feeds = feeds;
        _gitHubHealth = gitHubHealth;
        _store = store;
        _runs = runs;
        _checkCounts = checkCounts;
        _planRunners = planRunners;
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

        // A pin a runner on this machine read from its committed branch (stoat#219) is the newer word on that branch: a local pack's
        // pin is never pushed, so GitHub's read of the branch is of what it was before.
        foreach (var local in _planRunners?.LocalPins(Environment.MachineName) ?? [])
        {
            pins.Upsert(new PackagePin(local.Repo, local.Package, local.Version, local.Source, DateTimeOffset.UtcNow, local.Branch, local.Checkout));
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

        var specs = new SpecEvidenceCache();
        if (await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, ct) is { } evidence)
        {
            specs.Upsert(evidence.Latest);
        }

        var sessions = new AgentSessionCache();
        foreach (var state in await session.Query<AgentSessionState>().ToListAsync(ct))
        {
            sessions.Upsert(state.Latest);
        }

        var claims = new ClaimSnapshot(await session.Query<NodeClaim>().ToListAsync(ct));

        // Declarations join the observed sessions HERE, once (stoat#53), so the roster, a plan's
        // claim health and claim correlation all read the same list — and the merge's one rule (a
        // declaration never overrules the probe) cannot be applied in one place and missed in another.
        var declarations = new AgentDeclarationCache(await session.Query<AgentDeclaration>().ToListAsync(ct));
        var merged = AgentDeclarations.Merge(sessions, declarations, DateTimeOffset.UtcNow, Environment.MachineName);

        var repositories = new RepositoryRegistry(
            (await session.Query<RepositoryRecord>().ToListAsync(ct)).Where(x => !x.Archived));

        // A run whose stoat gate exec process is gone is abandoned now, not six hours from now (stoat#107).
        var machine = Environment.MachineName;
        var gates = new Gates.GateEvidenceCache(await session.Query<Gates.GateEvidence>().ToListAsync(ct), DateTimeOffset.UtcNow,
            run => Gates.GateRunLiveness.IsGone(run, machine, Gates.GateRunLiveness.IsAlive));
        var live = new Gates.LiveRunCache(_runs?.ReadAll(all => all
            .Where(r => !r.Finished && !r.Orphaned)
            .Select(Gates.LiveRunProgress.From)
            .ToList()));

        return new ObservationStores(gitHub, pins, nuGet, baselines, runs, specs, claims, merged)
        {
            SessionLimits = new SessionLimitCache(await session.Query<SessionLimit>().ToListAsync(ct)),
            Declarations = declarations,
            Repositories = repositories,
            Gates = gates,
            LiveRuns = live,
            // Which tests a red gate's runs failed (stoat#269): memory, read only for the runs a red gate names, never stored.
            FailingTests = _runs is { } registry
                ? new Gates.FailingTestCache(runId => registry.Read(runId, Gates.GateFailures.From))
                : new Gates.FailingTestCache(),
            CheckCounts = _checkCounts ?? new CheckCountsCache(),
            SessionActivity = _sessionActivity ?? new SessionActivityCache(),
            StaleGates = new Gates.StaleGateCache(_planRunners?.StaleGates()),
            GateProofs = new Gates.GateProofCache(_planRunners?.GateProofs()),
            ResourceWaits = new Gates.ResourceWaitCache(_planRunners?.ResourceWaits()),
            PlanRunners = new PlanRunners.PlanRunnerStateCache(_planRunners?.ByPlan(), _planRunners?.AllByPlan()),
            Reviews = new Reviews.ReviewCache(await session.Query<Reviews.ReviewRecord>().ToListAsync(ct)),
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
