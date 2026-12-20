using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination;

/// <summary>Everything the status derivation reads — one aggregate so the read side has one
/// dependency instead of five. A SNAPSHOT: loaded per request from the coordination store's
/// inline projections by <see cref="Observations.IObservationReader"/>, so <see cref="PlanStatus.ForAll"/>
/// stays a pure synchronous function and the store stays the system of record. Runs is the
/// Bobcat observation: Bobcat is a separate MIT tool that critterstack watches over HTTP, so a
/// test-run-gate renders from a polled snapshot and drills in by linking to Bobcat's own run
/// card — never to a copy of it.</summary>
public record ObservationStores(
    GitHubStatusCache GitHub,
    PackagePinCache Pins,
    NuGetStatusCache NuGet,
    PublishBaselines Baselines,
    BobcatStatusCache Runs,
    SpecEvidenceCache Specs,
    ClaimSnapshot Claims,
    AgentSessionCache Sessions)
{
    /// <summary>The plans' leads heard from lately, from memory: whether a lead is there to answer, beside what the session probe
    /// sees (<see cref="Sessions"/>). Never stored.</summary>
    public Leads.LeadPresence Leads { get; init; } = new();

    /// <summary>
    /// What agents declared about themselves. <see cref="Sessions"/> already has them
    /// merged in — this is the asserted detail the roster shows beside each one.
    /// </summary>
    public AgentDeclarationCache Declarations { get; init; } = new();

    /// <summary>The progresses scripts and agents report (critterstack#51): asserted, describing only. The supervisor stream reads them.</summary>
    public IReadOnlyList<Progress.ProgressRecord> Progress { get; init; } = [];

    /// <summary>Every node's latest merge-when-green request (critterstack#39), open or ended. An agent's request and critterstack's own record of
    /// what it did.</summary>
    public IReadOnlyList<Merging.MergeRequestRecord> MergeRequests { get; init; } = [];

    /// <summary>
    /// The active repositories — what a publish node needs to be attributed to the one
    /// repository whose <c>publishes</c> names its package. Asserted, like the declarations above;
    /// here so a plan's per-repository pills ride the same derivation and the same pushes as its
    /// status.
    /// </summary>
    public RepositoryRegistry Repositories { get; init; } = new([]);

    /// <summary>Test-run gates' own evidence: <c>critterstack gate exec</c> runs, observed, and
    /// asserted results, which decide a gate only where a person allowed them.</summary>
    public Gates.GateEvidenceCache Gates { get; init; } = new();

    /// <summary>In-flight Bobcat runs' live progress, from the run console's memory at load.
    /// Never stored; empty with no console in this process.</summary>
    public Gates.LiveRunCache LiveRuns { get; init; } = new();

    /// <summary>Which tests a red gate's Bobcat runs failed, from the run receiver's memory at load, read only for the runs a
    /// red gate names. Never stored; empty with no console in this process.</summary>
    public Gates.FailingTestCache FailingTests { get; init; } = new();

    /// <summary>Open PRs' CI counts from the GitHub sweep's memory. Never stored; empty until the first
    /// sweep, or with no GitHub token.</summary>
    public CheckCountsCache CheckCounts { get; init; } = new();

    /// <summary>When each session last did anything, from the session sweep's memory. Never stored; empty until the first
    /// sweep, and then the roster's <c>ActiveAt</c> is the stored last transition.</summary>
    public Sessions.SessionActivityCache SessionActivity { get; init; } = new();

    /// <summary>Review nodes' findings and the decisions on them.</summary>
    public Reviews.ReviewCache Reviews { get; init; } = new();

    /// <summary>The configured folder feeds by name: where a local pack is written and read. Configuration, not an
    /// observation; empty when none is configured, and then no publish node is a local pack.</summary>
    public IReadOnlyDictionary<string, string> FolderFeeds { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>What supervisors asserted lately (critterstack#8). A pending one is already laid over <see cref="GitHub"/> and
    /// <see cref="NuGet"/>; a node shows the ones about it.</summary>
    public Supervisor.AssertionCache Assertions { get; init; } = new();

    private GitHubStatusCache? _observedGitHub;
    private NuGetStatusCache? _observedNuGet;

    /// <summary>What the GitHub sweep observed, with no assertion laid over it: what the supervisor stream reports and an assertion
    /// is judged against. The same as <see cref="GitHub"/> when nothing is pending.</summary>
    public GitHubStatusCache ObservedGitHub
    {
        get => _observedGitHub ?? GitHub;
        init => _observedGitHub = value;
    }

    /// <summary>The feeds as observed, with no asserted version laid over them.</summary>
    public NuGetStatusCache ObservedNuGet
    {
        get => _observedNuGet ?? NuGet;
        init => _observedNuGet = value;
    }

    /// <summary>Why the GitHub sweep cannot see GitHub: no token, or a spent rate limit; null when it can.
    /// Memory only. A never-observed issue, pr or consume node carries it as its detail.</summary>
    public string? GitHubProblem { get; init; }

    /// <summary>An empty snapshot — nothing observed, nothing claimed.</summary>
    public static ObservationStores Empty() => new(
        new GitHubStatusCache(), new PackagePinCache(), new NuGetStatusCache(),
        new PublishBaselines(), new BobcatStatusCache(), new SpecEvidenceCache(), new ClaimSnapshot(),
        new AgentSessionCache());
}

public record NodeStatusView(
    string Id,
    string Kind,
    string Title,
    string Status,
    bool Ready,
    string? Ref,
    string? Detail,
    string? ObservedTitle,
    IReadOnlyList<string>? Assignees,
    IReadOnlyList<int>? OpenPrs,
    DateTimeOffset? ObservedAt,
    IReadOnlyList<string> DependsOn)
{
    /// <summary>The plan that OWNS this node. Always set; on a plan's own nodes it is the plan's
    /// slug, on a borrowed node (see <see cref="PlanStatusView.Borrowed"/>) it is the other plan's.</summary>
    public string Plan { get; init; } = "";

    /// <summary>The owning plan's colour — what the board and the DAG paint the node with.</summary>
    public string Color { get; init; } = "";

    /// <summary>The repository this node belongs to, spelled as its <see cref="PlanStatusView.Repositories"/> pill is, because the pills are
    /// counted from this. Null is the plan-level pill: slices, gates, and publishes no single repository claims. Never worked out from <see cref="Ref"/>.</summary>
    public string? Repository { get; init; }

    /// <summary>What a person owes on this node, from <see cref="Plans.NodeNeeds"/>: the same answer as <see cref="PlanStatusView.Needs"/>, with
    /// nothing cut off. What a filter reads. <c>merge</c> is an open PR under <c>manual-review</c>, never the policy.</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>When this node last moved: the newer of its own <see cref="ObservedAt"/> and its latest claim's activity (a claim, a
    /// report, a step, a release). The plan page's table shows it per card; <see cref="PlanStatusView.LastActivityAt"/> is the newest of them.</summary>
    public DateTimeOffset? ActivityAt { get; init; }

    /// <summary>How many nodes, across every plan, transitively wait on this one — its LEVERAGE.
    /// The ready board sorts by it; "blocked on" is the not-done nodes with the most of it.</summary>
    public int Unblocks { get; init; }

    /// <summary>Which of five classes the card is in: <c>you</c> / <c>broken</c> / <c>held</c> / <c>moving</c> / <c>waiting</c>
    /// (<see cref="Plans.Stances"/>). Null when done, unless still <see cref="Landing"/>. <c>you</c> is exactly <see cref="Needs"/> being non-empty.</summary>
    public string? Stance { get; init; }

    /// <summary>The stance in a few words: "your merge", "CI failing", "machine reserved".</summary>
    public string? StanceWhy { get; init; }

    /// <summary>For a waiting card that is not ready, what it is ultimately waiting on, most urgent first, at most
    /// <see cref="Plans.NodeStances.MaxBlockers"/>: the frontier upstream, across plans.</summary>
    public IReadOnlyList<Plans.NodeBlocker>? BlockedBy { get; init; }

    /// <summary>How many root blockers there were before <see cref="BlockedBy"/> was cut.</summary>
    public int? BlockedByTotal { get; init; }

    /// <summary>On a card that needs a person, is broken or is held: how many not-done nodes, across every plan, wait on it.</summary>
    public int? Holds { get; init; }

    /// <summary>The distinct plans among those dependents (excluding the home plan).</summary>
    public IReadOnlyList<string> UnblocksPlans { get; init; } = [];

    /// <summary>For test-run-gate nodes: the correlated run — the drill-in target.</summary>
    public Guid? RunId { get; init; }

    /// <summary>The CI verdict GitHub reports (statusCheckRollup, lower-case: success /
    /// failure / error / pending / expected). For a pr node it is the PR's own head commit;
    /// for an issue node it is the WORST verdict across its open closing PRs — a failing
    /// check anywhere is the fact worth surfacing. Null when nothing has checks.</summary>
    public string? Checks { get; init; }

    /// <summary>The same PR's checks counted: running, passed and failed of the total, from the GitHub
    /// sweep's memory (never stored). For an issue node, the open closing PR <see cref="Checks"/> was
    /// taken from. Null when nothing has checks, or before the first sweep since a restart.</summary>
    public CheckCounts? CheckCounts { get; init; }

    /// <summary>
    /// Every pull request on an issue or pr node, one each: an issue's closing PRs, open, merged and closed,
    /// in GitHub's order, or a pr node's own. Number, state, CI with the failing checks named, review decision and
    /// mergeability. The card's PR line, the "needs a human" strip and the MCP payloads all
    /// read this one list. Null on every other kind, and when nothing has been observed.
    /// </summary>
    public IReadOnlyList<PullRequestView>? Prs { get; init; }

    /// <summary>The agent holding a live monitor claim on this node, if any.</summary>
    public string? ClaimedBy { get; init; }

    /// <summary>The claim's latest report_node note — the agent's own word, clearly asserted.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Whether the agent holding the claim is actually there — <c>held</c> / <c>stalled</c> /
    /// <c>orphaned</c> / <c>unknown</c> / <c>unlinked</c> (<see cref="Sessions.ClaimHealth"/>), from the
    /// session poller. Null when nothing is claiming the node.
    ///
    /// <para>
    /// It never changes <see cref="Status"/> or <see cref="Ready"/>. A stalled claim is still a
    /// claim: the lease is the mechanism that releases it, and quietly making a node claimable
    /// because a session looked idle for a moment would be critterstack deciding something it observed.
    /// Marking is the whole intervention.
    /// </para>
    /// </summary>
    public string? ClaimHealth { get; init; }

    /// <summary>Why the claim is not healthy, in words — the tooltip on the badge.</summary>
    public string? ClaimHealthReason { get; init; }

    /// <summary>The Claude Code session behind the claim: the one the roster correlated, else the one the claimant named, as it
    /// said it. The key the agent page links on.</summary>
    public string? ClaimSession { get; init; }

    /// <summary>What the holder asked a person and is waiting on, or null. Shown, and read by nothing that
    /// decides a status.</summary>
    public Claims.ClaimQuestion? Question { get; init; }

    /// <summary>Where <see cref="Question"/> is waiting: <c>lead</c>, with the plan's live lead, or
    /// <c>person</c>. A person can answer either.</summary>
    public string? QuestionRoute { get; init; }

    /// <summary>A slice node's Event Modeling slice name (the id unless it says otherwise): what the Event Model tools'
    /// warnings and the canvas join on. Null for every other kind.</summary>
    public string? Slice { get; init; }

    /// <summary>The machine resources this ready node waits on: "waiting on heavy". Presentation; the derived status and
    /// readiness are unchanged.</summary>
    public IReadOnlyList<string>? WaitingOn { get; init; }

    /// <summary>This node's own merge turned its repository's default branch red: the merged PR whose merge commit is exactly
    /// where the sweep saw the branch turn, what fails there and since when (<see cref="GitHub.BaseBreaks"/>). The card's amber line, and
    /// the <c>fix-base</c> need while no fix node exists. Null once the branch is green, and for a red no node's merge began.</summary>
    public GitHub.BrokeBaseView? BrokeBase { get; init; }

    /// <summary>This node is a proposed fix for a red default branch (<see cref="Plans.BaseFixes"/>): which red, who proposed it,
    /// whether anyone else has touched it since, and whether the red is over.</summary>
    public Plans.BaseFixView? BaseFix { get; init; }

    /// <summary>The dependencies that are not done, spelled as the plan spells them, or null when every one is. What a merge-on-green
    /// PR waits on: a node can have its PR open before an edge is added under it, and readiness says nothing about a node already past it.</summary>
    public IReadOnlyList<string>? Unmet { get; init; }

    /// <summary>Whether a ready node nobody is on is free for an agent to take, and what holds it when it is not: a
    /// machine resource, an exclusive node. Null for a node that is not ready, is claimed, or is of a kind no
    /// agent works. Presentation; the derived status and readiness are unchanged.</summary>
    public Plans.NodeLaunch? Launch { get; init; }

    /// <summary>The version a consume node's upstream has shipped and its pin has not caught up to. Null while it is still waiting on the publish.</summary>
    public string? BumpDue { get; init; }

    /// <summary>A version diamond on a consume node's pin: an upstream release in the plan needs this package at a higher version than this
    /// repository pins, so NuGet lifts it under the projects that take that release. A warning a person acts on, never a status change.</summary>
    public IReadOnlyList<string>? VersionSkew { get; init; }

    /// <summary>A publish node on a folder feed: the version to pack next, the feed, and the repository's way of
    /// packing. Null for a publish to a real feed.</summary>
    public NuGet.LocalPackView? Pack { get; init; }

    /// <summary>A real publish that a local pack rehearses: the rehearsal's id. A person publishes it, and then the pins
    /// that took the rehearsal are due to move to it.</summary>
    public string? RehearsedBy { get; init; }

    /// <summary>A consume node's pin: the package, the manifest, the branch, and where a rehearsed pin
    /// stands in the replay.</summary>
    public NuGet.ConsumePinView? Pin { get; init; }

    /// <summary>What the node's worker reported leaving out, or null.</summary>
    public Claims.ScopeReport? Partial { get; init; }

    /// <summary>An issue node that reads done while a PR closing it is still open: its status stays done, and its dependents read it
    /// as not done (readiness, <see cref="Unmet"/>, <see cref="BlockedBy"/>) until the PR merges or a person closes it. Null otherwise.</summary>
    public Plans.NodeLanding? Landing { get; init; }

    /// <summary>On a node a person owes a merge: its place in the plan's merge order, upstream first, and the upstream PRs still open that it
    /// should follow (<c>after #790 (weasel-tfm): this depends on it</c>). Null on every other node.</summary>
    public Plans.MergeOrderView? MergeOrder { get; init; }

    /// <summary>The person who accepted the node's partial work, while that acceptance stands; a person can send it back.</summary>
    public Plans.AgentApproval? PartialAccepted { get; init; }

    /// <summary>A person does this node: no agent is offered it or may claim it, and it is an action for them when ready.</summary>
    public bool ForPerson { get; init; }

    /// <summary>The person who marked this node of theirs done, and when.</summary>
    public Plans.AgentApproval? MarkedDone { get; init; }

    /// <summary>A review node's findings and the decisions on them: what the plan page shows a person to decide.</summary>
    public Reviews.ReviewRecord? Review { get; init; }


    /// <summary>The node uses <see cref="Claims.MachineResources.Heavy"/>: one heavy node at a time on the machine. Shown on the card.</summary>
    public bool Heavy { get; init; }

    /// <summary>The node keeps the machine to itself while it runs (<c>exclusive: machine</c>). Shown on the card.</summary>
    public bool Exclusive { get; init; }

    /// <summary><c>cloud</c> when the claim's holder is a cloud agent, which no probe here can see: its
    /// health is its lease. Null for a local holder or no claim.</summary>
    public string? ClaimWhere { get; init; }

    /// <summary>Where a person watches the claim's holder: a cloud session's page, or null.</summary>
    public string? ClaimLink { get; init; }

    /// <summary>A person allowed this test-run gate to be decided by an agent's asserted result
    ///, or null. Without it an assertion is recorded and never moves the gate.</summary>
    public Plans.AgentApproval? AssertionsAllowed { get; init; }

    /// <summary>The latest note a person left on this node: their word, shown, and read by nothing that
    /// decides a status.</summary>
    public Plans.PlanNote? PersonNote { get; init; }

    /// <summary>What decided a test-run gate's status: <c>run</c> (a Bobcat run under its tag),
    /// <c>exec</c> (<c>critterstack gate exec</c>), or <c>asserted</c> (an agent's word, allowed by a
    /// person). Null for every other kind, and for a gate nothing has spoken for yet.</summary>
    public string? Evidence { get; init; }

    /// <summary>A test-run gate's declared steps and where each stands; null when it declares none.</summary>
    public IReadOnlyList<Gates.GateStepView>? Steps { get; init; }

    /// <summary>The repository's own gates on this work, for an issue or pr node in a repository that declares any with a role.</summary>
    public IReadOnlyList<Gates.LocalGateView>? LocalGates { get; init; }

    /// <summary>Set on an issue or pr node whose repository has CI off on purpose: nothing waits for checks, and the work
    /// is proven with the repository's commit gate instead.</summary>
    public Repositories.CiOffView? CiOff { get; init; }

    /// <summary>The Bobcat runs that decided a gate with no steps when its suite was a Bobcat <c>Gate</c>: one per
    /// unit, the same cards a step's units get.</summary>
    public IReadOnlyList<Gates.GateUnitView>? Units { get; init; }

    /// <summary>The one clean commit a done test-run gate's <c>critterstack gate exec</c> evidence passed on
    /// (<see cref="Gates.GateVerdict.ProvenAt"/>); null otherwise, and always null for a gate a
    /// Bobcat run decided.</summary>
    public string? ProvenAt { get; init; }

    /// <summary>What a done test-run gate proved: the commit its runs passed on, and whether the tree was dirty. Null for a
    /// gate whose runs name no single commit.</summary>
    public Gates.GateProofView? Proof { get; init; }

    /// <summary>Why a test-run gate's pass is <c>stale</c> though it passed: <c>dirty</c>, the tree had uncommitted changes. A
    /// person may accept it as it stands (<see cref="StalePassAccepted"/>); null for every other gate.</summary>
    public string? StalePass { get; init; }

    /// <summary>Who accepted the gate's stale pass as it stands, while that pass is still its newest; null otherwise.</summary>
    public Plans.AgentApproval? StalePassAccepted { get; init; }

    /// <summary>How far the gate's running Bobcat run has got, live; null unless one is in flight.</summary>
    public Gates.LiveRunProgress? Progress { get; init; }

    /// <summary>What kind of red a failed test-run gate with no steps is, as a step says it (<see cref="Gates.GateStepView.Failure"/>):
    /// <c>build</c>, <c>tests</c>, <c>timeout</c>, <c>mismatch</c> or <c>abandoned</c>. ⚠️ Description only; a gate with steps says it per step.</summary>
    public string? Failure { get; init; }

    /// <summary>How many tests a failed gate with no steps failed, for <c>tests ✕ 12</c>.</summary>
    public int? FailedTests { get; init; }

    /// <summary>Which tests a failed gate with no steps failed, at most five on a card, from the run receiver's memory: never stored.</summary>
    public IReadOnlyList<Gates.FailingTestView>? Failing { get; init; }

    /// <summary>What a supervisor asserted about this node's issue, pull requests or package and the monitor has not confirmed
    /// (critterstack#8): pending, which advances the node, or contradicted by a later sweep, which no longer does and is shown for a
    /// day. Null when there is none.</summary>
    public IReadOnlyList<Supervisor.AssertedObservationView>? Asserted { get; init; }

    /// <summary>An issue or pr node's merge policy, <c>manual-review</c> or <c>merge-on-green</c>;
    /// null on every other kind. A manual-review PR that is open is a person's ready work — the
    /// ready board's "needs a human" strip reads it.</summary>
    public string? Merge { get; init; }

    /// <summary>The node's merge-when-green request (critterstack#39): an agent asked critterstack to merge its PR once green. While it waits,
    /// <see cref="Merging.MergeRequestView.Why"/> says for what; a refused one is a person's need. Null when none was ever asked, or the last one
    /// ended more than a day ago.</summary>
    public Merging.MergeRequestView? MergeRequest { get; init; }
}

/// <summary>One repository's share of a plan: how many of its nodes are done, out of how many, and
/// whether an agent is on one of them right now.</summary>
public record RepositoryPillView(string? Repository, int Done, int Total, bool Live);

public record PlanStatusView(
    string Slug,
    string Title,
    string Color,
    IReadOnlyList<NodeStatusView> Nodes,
    IReadOnlyList<string> Ready)
{
    /// <summary>Nodes owned by OTHER plans that this plan's nodes depend on (a shared JasperFx
    /// publish, say) — with their own plan and colour, so the DAG can draw them as borrowed.</summary>
    public IReadOnlyList<NodeStatusView> Borrowed { get; init; } = [];

    /// <summary>
    /// When the plan last moved: the latest of its last edit, a claim event on one of
    /// its nodes (a release included), and its nodes' own <see cref="NodeStatusView.ObservedAt"/>.
    /// Every one of those is about that node alone — a gate's is its correlated run, a slice's its
    /// own specs' freshest verdict — so a suite run for someone else's tag moves nothing here.
    /// What orders the plans list.
    /// </summary>
    public DateTimeOffset? LastActivityAt { get; init; }

    /// <summary>
    /// The repositories this plan touches, as <c>done/total</c> per repository, attributed
    /// by <see cref="RepositoryAttribution"/> — the same rule the repository lanes count through. The
    /// pill with a null <see cref="RepositoryPillView.Repository"/> is the plan-level one: slices,
    /// gates, and publishes no single repository claims.
    /// </summary>
    public IReadOnlyList<RepositoryPillView> Repositories { get; init; } = [];

    /// <summary>
    /// Someone is working this plan right now: one of its nodes has a live claim that the roster does not see stalled or orphaned
    /// (<see cref="Sessions.ClaimHealth.IsWorking"/>). A claim the probe cannot see (unlinked, a cloud agent) counts by its lease;
    /// a stalled or orphaned one is a claim nobody is working, and spinning for it would say the opposite of the truth.
    /// </summary>
    public bool Live { get; init; }

    /// <summary>The agent session leading the plan's run, whether it is alive (the probe's word, else heard from lately), or null.</summary>
    public Leads.PlanLeadView? Lead { get; init; }

    /// <summary>The machine kept for the exclusive node that holds a claim, in whichever plan it is: the same on every plan,
    /// since it holds them all.</summary>
    public Claims.MachineReservationView? Reservation { get; init; }

    /// <summary>The resources the whole machine shares, each with its capacity and who holds it: the same on every plan, since they hold
    /// across plans. Null when no active plan uses one.</summary>
    public IReadOnlyList<Claims.MachineResourceView>? MachineResources { get; init; }

    /// <summary>What the plan needs from a person, grouped by action, or null when it needs nothing.</summary>
    public Plans.PlanNeedsView? Needs { get; init; }

    /// <summary>Every repository the plan's cards name, upstream first: the order of the plan page's bands.</summary>
    public IReadOnlyList<string> RepositoryOrder { get; init; } = [];

    /// <summary>Why critterstack cannot read GitHub right now: no token, a spent rate limit and when it resets,
    /// or a sweep failing and since when. Only on a plan with issue, pr or consume nodes, whose states are then what
    /// critterstack last saw. Null when the sweep is healthy.</summary>
    public string? GitHubProblem { get; init; }
}

/// <summary>
/// Derives live node status from plans plus observations — a pure function, and deliberately
/// derivation-first (docs/agent-coordination-design.md): anything a poll can observe comes from
/// the poll, so a crashed agent's issue can never render "in progress" forever. Status
/// vocabulary, in decision order per node:
///
///  - <c>unrealized</c> — an issue/pr node not yet bound to a real GitHub number.
///  - <c>unknown</c> — bound, but not observed yet (no sweep, or the source unreachable).
///  - <c>missing</c> — the reference points at nothing: a nonexistent issue, or a feed name
///    nobody configured. A wiring mistake to surface, never a row to skip — and never ready,
///    because the actionable thing is fixing the plan, not dispatching an agent.
///  - <c>done</c> — issue closed / PR merged / declared version or bump observed on the
///    feed / the downstream repo's committed pin caught up to what was published.
///  - <c>abandoned</c> — PR closed without merging. NOT done: it still blocks downstream,
///    which is exactly right.
///  - <c>mismatch</c> — the feed moved but not the way the plan declared (a fix release
///    against a declared minor bump). Reported, never silently reconciled.
///  - <c>running</c> — a test-run-gate's correlated suite is executing right now.
///  - <c>failed</c> — the gate's latest correlated run failed, came back indeterminate, or
///    orphaned. Blocks downstream, and stays ready — re-running the suite is the action.
///  - <c>pr-open</c> — an open PR declares it closes this issue.
///  - <c>claimed</c> — the agent:working label (set via the future claim_issue tool) or a
///    human assignee.
///  - <c>open</c> / <c>waiting</c> — observed, nothing to act on yet (issues wait for
///    someone; publish and consume nodes wait for evidence; gates wait for a run).
///
/// Ready = not done/missing/running, and every dependency done — wherever it lives. A dependency still landing its PR
/// (<see cref="NodeStatusView.Landing"/>) is not done for this.
/// Dependencies cross plans (<see cref="PlanRefs"/>), so the derivation runs over EVERY plan in
/// one global dependency order (<see cref="ForAll"/>); <see cref="For"/> is the single-plan
/// projection of it, in which a cross-plan reference to a plan that is not loaded is simply
/// never done.
/// </summary>
public static class PlanStatus
{
    /// <summary>The label an agent (or human) uses to claim an issue for in-flight work.</summary>
    public const string ClaimedLabel = "agent:working";

    public static PlanStatusView For(RegisteredPlan plan, ObservationStores stores)
    {
        if (plan.Document is null)
            throw new ArgumentException($"plan '{plan.Slug}' has no valid document", nameof(plan));

        return ForAll(new PlanRegistry([plan]), stores)[plan.Slug];
    }

    private sealed record Entry(RegisteredPlan Plan, PlanNode Node, string Key, string[] Deps);

    /// <summary>Every valid plan's status, derived together so cross-plan edges and leverage
    /// are right. Keyed by plan slug.</summary>
    public static IReadOnlyDictionary<string, PlanStatusView> ForAll(PlanRegistry registry, ObservationStores stores)
    {
        // Each node's latest merge-when-green request, by qualified key (critterstack#39).
        var mergeRequests = stores.MergeRequests
            .GroupBy(x => PlanRefs.Qualify(x.Plan, x.Node), StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.OrderByDescending(r => r.RequestedAt).First(), StringComparer.Ordinal);

        var plans = registry.All().Where(x => x.IsValid).ToArray();

        var entries = plans
            .SelectMany(p => p.Document!.Nodes.Select(n => new Entry(
                p, n, PlanRefs.Qualify(p.Slug, n.Id),
                n.DependsOn.Select(d => PlanRefs.Resolve(p.Slug, d)).ToArray())))
            .ToList();
        var byKey = entries.ToDictionary(x => x.Key);

        // Global dependency order. The handler refuses cross-plan cycles, so visiting is only a
        // guard against a stale snapshot; an unresolved reference (a plan not loaded, or a node
        // that was removed) is skipped here and is simply never done below.
        var ordered = new List<Entry>();
        var done = new HashSet<string>();
        var visiting = new HashSet<string>();
        foreach (var entry in entries) visit(entry);

        void visit(Entry entry)
        {
            if (done.Contains(entry.Key) || !visiting.Add(entry.Key)) return;
            foreach (var dep in entry.Deps)
            {
                if (byKey.TryGetValue(dep, out var upstream)) visit(upstream);
            }
            visiting.Remove(entry.Key);
            done.Add(entry.Key);
            ordered.Add(entry);
        }

        // Leverage: transitive dependents per node, across plans.
        var dependents = entries.ToDictionary(x => x.Key, _ => new List<string>());
        foreach (var entry in entries)
        {
            foreach (var dep in entry.Deps)
            {
                if (dependents.TryGetValue(dep, out var list)) list.Add(entry.Key);
            }
        }

        var views = new Dictionary<string, NodeStatusView>();
        var repositoryOf = plans.ToDictionary(x => x.Slug, x => RepositoryAttribution.ForPlan(x.Document!, stores.Repositories));
        var doneKeys = new HashSet<string>();
        // Publish nodes that reached done, with the version that satisfied them — the
        // comparison target for downstream consume nodes, keyed globally.
        var published = new Dictionary<string, (string Package, PackageVersion Version)>();

        // Every real release a plan has shipped, read before the walk: a consume is behind a newer publish of its package in its plan or
        // a plan it borrows from even when that publish is not upstream of it, so dependency order cannot be what decides which ones it has seen.
        var shipped = entries
            .Where(x => x.Node is { Kind: PlanNodeKind.Publish, Rehearses: null })
            .Select(x => (x.Plan.Slug, x.Node.Package, Version: realShipped(x.Plan.Slug, x.Node, stores)))
            .Where(x => x.Version is not null && !LocalPacks.IsLocal(x.Version.Text))
            .ToList();
        // Every brief carrying a base-red marker: a fix node for a red default branch, wherever it is.
        var fixBriefs = entries.Where(x => GitHub.BaseBreaks.Mentions(x.Node.Brief)).Select(x => (x.Key, x.Node.Brief!)).ToList();
        var inScope = plans.ToDictionary(x => x.Slug,
            x => entries.Where(e => e.Plan == x).SelectMany(e => e.Deps).Select(d => byKey.GetValueOrDefault(d)?.Plan.Slug).Append(x.Slug)
                .OfType<string>().ToHashSet(StringComparer.Ordinal));

        foreach (var entry in ordered)
        {
            var plan = entry.Plan;
            var node = entry.Node;
            var newest = node.Kind == PlanNodeKind.Consume
                ? shipped.Where(x => inScope[plan.Slug].Contains(x.Slug) && string.Equals(x.Package, node.Package, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Version!).ToArray()
                : [];
            var view = statusOf(plan.Slug, node, entry.Deps, stores, published, key => byKey.GetValueOrDefault(key)?.Node,
                plan.Document!.AssertionsAllowed.ContainsKey(node.Id), plan.Document.ReverifyRequested.GetValueOrDefault(node.Id),
                plan.Document.PinBranchFor(node), plan.Document, newest);
            view = withBumpPr(node, view, plan.Document, stores);
            view = withLinkedPrs(node, view, plan.Document, stores);
            if (node.Repo is { } brokeRepo && view.Prs is { Count: > 0 } && GitHub.BaseBreaks.Of(view, brokeRepo, fixBriefs) is { } broke)
                view = view with { BrokeBase = broke };
            if (plan.Document.BaseFixes.GetValueOrDefault(node.Id) is { } proposal)
                view = view with { BaseFix = Plans.BaseFixes.View(proposal, stores.CheckCounts.BaseFor(proposal.Repo)) };

            // A person's word that a node of theirs is done. Only a person's node can carry one, and it wins over
            // whatever else the node would say, which is the whole point of marking it.
            if (plan.Document.MarkedDone.GetValueOrDefault(node.Id) is { } marked && Plans.PersonNode.Is(node))
                view = view with { Status = "done", Detail = $"marked done by {marked.By}", ObservedAt = marked.At, MarkedDone = marked };

            // A worker said it left work out. A green PR can close an issue whatever it delivered, and a missing thing breaks no
            // test, so this is what stops a dependent starting on work that isn't there. An accept from before a later report does not count.
            if (node.Kind == PlanNodeKind.Issue && stores.Claims.Latest(plan.Slug, node.Id)?.Scope is { } scope)
            {
                var what = string.Join("; ", scope.LeftOut);
                if (plan.Document.PartialAccepted.GetValueOrDefault(node.Id) is { } accepted && accepted.At >= scope.At)
                    view = view with { Status = "done", Detail = $"accepted as partial by {accepted.By}; left out: {what}", Partial = scope, PartialAccepted = accepted };
                else if (view.Status is "done" or "open" && stores.Claims.Find(plan.Slug, node.Id) is null)
                    view = view with { Status = "partial", Detail = $"{scope.Label} — a person accepts it or sends it back; left out: {what}", Partial = scope };
                else
                    view = view with { Partial = scope };
            }

            // A live monitor claim rides on every node kind; for an OBSERVED-open issue it
            // also upgrades the status, matching what the agent:working label would do. It
            // never upgrades unrealized/unknown/missing — a claim is who's working, not
            // evidence of what exists.
            if (stores.Claims.Find(plan.Slug, node.Id) is { } claim)
            {
                // The session behind the claim, if the poller can see one — same correlation the
                // agent roster uses, deliberately not a second copy of the rule.
                var linked = stores.Sessions.FindFor(claim, node.Repo);
                var (health, reason) = linked is { } correlated
                    ? AgentRoster.Assess(correlated.Session)
                    : (Sessions.ClaimHealth.Unlinked,
                        // A cloud agent is unlinked by construction: no probe here can see it, so its lease is
                        // the only sign of life, and saying so beats an unexplained "unlinked".
                        claim.Where == Claims.ClaimPlacement.Cloud ? $"a cloud agent: nothing on this machine can see it, so its lease (until {claim.ExpiresAt:u}) is its sign of life" : null);

                view = view with
                {
                    ClaimedBy = claim.Agent,
                    Note = claim.Note,
                    ClaimHealth = health,
                    ClaimHealthReason = reason,
                    ClaimSession = linked?.Session.SessionId ?? claim.Session,
                    ClaimWhere = claim.Where,
                    ClaimLink = claim.Link,
                    Question = claim.Questions.LastOrDefault(x => x.Open)
                };
                if (view.Question is { } question)
                {
                    view = view with { QuestionRoute = Leads.QuestionRouting.RouteFor(question, plan.Document.Lead, stores) };
                }
                if (node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && view.Status == "open")
                {
                    view = view with { Status = "claimed" };
                }
            }

            // When the node last moved, for the table's last-activity column: its observation or its latest claim's activity,
            // a released claim included. Read after every rewrite above that moves ObservedAt (a person marking it done).
            view = view with { ActivityAt = activityAt(view.ObservedAt, stores.Claims.Latest(plan.Slug, node.Id)) };

            if (node.Kind == PlanNodeKind.Slice) view = view with { Slice = node.Slice ?? node.Id };

            // A resolved review whose accepted fix nodes are not all done is still fixing. Only its fixes: like
            // any node, its own done does not wait on whatever it started from.
            if (node.Kind == PlanNodeKind.Review && view.Status == "done"
                && stores.Reviews.For(plan.Slug, node.Id)?.FixNodes.Where(x => !doneKeys.Contains(PlanRefs.Qualify(plan.Slug, x))).ToList() is { Count: > 0 } fixing)
            {
                view = view with { Status = "fixing", Detail = $"{view.Detail}; waiting on {string.Join(", ", fixing)}" };
            }

            // A red gate's worker diagnosed it into findings: while one waits on a person the gate reads `findings`, not
            // ready, so nobody runs it into the same red again. An accepted one is a fix node the gate depends on, so the dependency
            // check holds it after that; once every fix is done it is ready again. A run in flight or a pass outranks the findings.
            if (node.Kind == PlanNodeKind.TestRunGate && stores.Reviews.For(plan.Slug, node.Id) is { Submitted: true } gateFindings)
            {
                view = view with { Review = gateFindings };
                var open = gateFindings.OpenFindings;
                if (open > 0 && view.Status is not ("done" or "running"))
                {
                    view = view with
                    {
                        Status = "findings",
                        Detail = $"{open} of {gateFindings.Findings.Count} finding{(gateFindings.Findings.Count == 1 ? "" : "s")} on its red wait for a person to accept or reject"
                    };
                }
                else if (view.Status != "done"
                         && gateFindings.FixNodes.Where(x => !doneKeys.Contains(PlanRefs.Qualify(plan.Slug, x))).ToList() is { Count: > 0 } gateFixes)
                {
                    view = view with { Detail = $"{(view.Detail is { Length: > 0 } detail ? $"{detail}; " : "")}waiting on its fixes: {string.Join(", ", gateFixes)}" };
                }
            }

            // Landing: a done issue whose closing PR is still open is done on its card and not done for its dependents, so none of
            // them starts from a branch without that PR's work. Its own status is untouched.
            view = view with { Landing = Plans.Landing.Of(view) };
            if (Plans.Landing.Done(view)) doneKeys.Add(entry.Key);

            // "missing" is excluded (an agent can't work a reference that points at nothing —
            // fixing the plan is the action) and so is "running" (the suite is already in
            // flight; dispatching another run is not the move).
            // A review with findings waits on a person, and one that is fixing waits on its fix nodes: neither is ready work.
            // An issue or pr node with an open PR waits on that PR, never on an agent taking it (critterstack#61): not ready, so the card,
            // the Table, the Ready page and next_ready_nodes agree.
            var ready = view.Status is not ("done" or "missing" or "running" or "findings" or "fixing" or "partial")
                        && !(node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && view.Prs?.Any(x => x.IsOpen) == true)
                        && entry.Deps.All(doneKeys.Contains);

            var reach = transitiveDependents(entry.Key, dependents);
            var ciOff = node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && repositoryOf[plan.Slug][node.Id] is { } ciRepository
                ? Repositories.CiOffView.Of(stores.Repositories.Find(ciRepository))
                : null;
            // The checks the node's repository lets end cancelled or timed out (critterstack#44) or fail outright (critterstack#88), read before
            // anything asks whether CI fails.
            var checksRecord = repositoryOf[plan.Slug][node.Id] is { } checksRepository ? stores.Repositories.Find(checksRepository) : null;
            var (mayCancelChecks, mayFailChecks) = (checksRecord?.MayCancelChecks, checksRecord?.MayFailChecks);
            IReadOnlyList<GitHub.PullRequestView>? mayCancel(IReadOnlyList<GitHub.PullRequestView>? prs)
                => mayCancelChecks is { Count: > 0 } || mayFailChecks is { Count: > 0 }
                    ? prs?.Select(pr => pr.WithTolerated(mayCancelChecks, mayFailChecks)).ToList()
                    : prs;
            var stamped = view with
            {
                Heavy = node.Uses.Contains(Claims.MachineResources.Heavy),
                Exclusive = node.Exclusive == ExclusiveScope.Machine,
                AssertionsAllowed = plan.Document!.AssertionsAllowed.GetValueOrDefault(node.Id),
                PersonNote = plan.Document!.Notes.LastOrDefault(x => x.NodeId == node.Id),
                Unmet = node.DependsOn.Where(d => !doneKeys.Contains(PlanRefs.Resolve(plan.Slug, d))).ToArray() is { Length: > 0 } unmet ? unmet : null,
                // The effective policy: an issue or pr node with none set is reviewed by a person, and
                // saying null left the default out of everything that asks "is this manual-review?".
                Merge = node.Merge is { } merge ? PlanWire.ToWire(merge)
                    : node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest || view.Prs is { Count: > 0 } ? PlanWire.ToWire(MergePolicy.ManualReview) : null,
                Ready = ready,
                Plan = plan.Slug,
                Color = plan.Document!.Color,
                Repository = repositoryOf[plan.Slug][node.Id],
                CiOff = ciOff,
                // A conflict resolution under CI off waits for the commit gate on its head; with CI on this changes nothing.
                Prs = ciOff is null ? mayCancel(view.Prs)
                    : mayCancel(view.Prs)?.Select(pr => pr.WithResolutionTested(ciOff, head => Gates.LocalGates.PassedOn(ciOff.Gate, stores.Gates.For(plan.Slug, node.Id), head))).ToList(),
                ForPerson = Plans.PersonNode.Is(node),
                Unblocks = reach.Count,
                UnblocksPlans = reach.Select(k => byKey[k].Plan.Slug).Where(s => s != plan.Slug).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray()
            };
            // The node's merge-when-green request as stored (critterstack#39): before the needs, since a refused one is a person's. What it waits
            // for is stamped at the end, once the merge order is known.
            if (mergeRequests.TryGetValue(entry.Key, out var mergeRequest) && Merging.MergeWhenGreen.Shows(mergeRequest, stores.Gates.AsOf))
                stamped = stamped with { MergeRequest = Merging.MergeRequestView.Of(mergeRequest) };
            // A PR whose only failed checks may be cancelled or may fail reads as its CI says now, and so does the node's own verdict
            // (critterstack#44, #88).
            if (stamped.Prs?.Any(x => x.ObservedChecks is not null) == true)
                stamped = stamped with { Checks = stamped.Prs.Where(x => x.IsOpen && x.Checks is not null).OrderBy(x => checksRank(x.Checks!)).FirstOrDefault()?.Checks ?? stamped.Checks };
            // Read last, over everything stamped above: the claim.
            var launched = stamped with { Launch = Plans.NodeLaunches.For(node, stamped) };
            // After the launch, which a need is read from. Here rather than in the plan loop below so a borrowed node carries it too, and that loop's
            // rewrites of a launch (a machine resource, a reservation) only ever touch one that was free to go, so they can never change a need.
            views[entry.Key] = launched with { Needs = Plans.PlanNeeds.Of(launched) };
        }

        foreach (var plan in plans) versionSkew(plan, views, stores);

        var reservation = Claims.MachineReservation.For(plans, views, stores.Gates);
        var machineResources = Claims.MachineResources.For(plans, views, stores.Claims, stores.Gates);

        // Every plan's own nodes with what this loop stamps (local gates, a machine resource, a reservation), before the stances read them.
        var stampedPlans = new List<(RegisteredPlan Plan, NodeStatusView[] Own)>();
        foreach (var plan in plans)
        {
            var document = plan.Document!;

            // Present in document order — dependency order is a computation detail, and the
            // document's order is the author's narrative.
            var own = document.Nodes.Select(n => views[PlanRefs.Qualify(plan.Slug, n.Id)]).ToArray();

            // The repository's own gates on this node's work: against the open PR's head, once per load.
            // A landing node's PR is still open, and merge-on-green may read a stand-in gate on it.
            own = own.Select(x => document.FindNode(x.Id) is { } node && Gates.LocalGates.Applies(node.Kind) && (x.Status != "done" || x.Landing is not null)
                ? x with
                {
                    LocalGates = Gates.LocalGates.For(plan.Slug, node.Id, ownerOf(node, stores.Repositories) is { } owner ? stores.Repositories.Find(owner) : null,
                        stores.Gates.For(plan.Slug, node.Id), x.Prs?.FirstOrDefault(pr => pr.IsOpen)?.HeadSha, stores.Gates.AsOf, stores.Runs, stores.LiveRuns.For)
                }
                : x).ToArray();

            // A resource every plan on the machine shares: held by another plan's or repository's node, a running gate included.
            if (machineResources.Count > 0)
                own = own.Select(x => document.FindNode(x.Id) is { } node && Claims.MachineResources.UsedBy(document, node) is { Count: > 0 } used
                    ? Claims.MachineResources.Stamp(x, Claims.MachineResources.Blocking(machineResources, used, plan.Slug, node.Id), stores.Gates.AsOf)
                    : x).ToArray();

            // Last: an exclusive node holds every plan's ready nodes, whatever else had room for them.
            if (reservation is not null) own = own.Select(x => Claims.MachineReservation.Stamp(x, plan.Slug, reservation)).ToArray();

            // What a supervisor asserted about a node and the monitor has not confirmed: said on the node, pending or contradicted.
            if (stores.Assertions.All.Count > 0)
                own = own.Select(x => document.FindNode(x.Id) is { } node
                    ? Supervisor.AssertedObservations.Stamp(x, node, stores.Assertions, version => PublishTakes(plan.Slug, node, document, version, stores.Baselines))
                    : x).ToArray();

            stampedPlans.Add((plan, own));
        }

        // Last, over everything above: each card's class, what a stopping node holds, and a waiting card's root blockers, across plans.
        var finals = new Dictionary<string, NodeStatusView>(views);
        foreach (var (plan, own) in stampedPlans)
        {
            foreach (var node in own) finals[PlanRefs.Qualify(plan.Slug, node.Id)] = node;
        }

        var depsByKey = entries.ToDictionary(x => x.Key, x => x.Deps);
        finals = Plans.NodeStances.Stamp(finals, depsByKey, dependents, stores.GitHubProblem is not null);

        NodeStatusView[] borrowedOf(PlanDocument document) => document.Nodes
            .SelectMany(n => n.DependsOn)
            .Where(PlanRefs.IsQualified)
            .Distinct()
            .Select(key => finals.GetValueOrDefault(key))
            .Where(v => v is not null)
            .Select(v => v!)
            .ToArray();

        // The order a plan's merges should land in, upstream first, over the stances (it reads Holds) and each plan's repository order.
        var repositoryOrders = stampedPlans.ToDictionary(x => x.Plan.Slug, x => Plans.RepositoryOrder.For(
            x.Own.Select(o => finals[PlanRefs.Qualify(x.Plan.Slug, o.Id)]).ToArray(), borrowedOf(x.Plan.Document!), x.Plan.Slug, stores.Repositories));
        finals = Plans.MergeOrder.Stamp(finals, depsByKey, stampedPlans
            .Select(x => (x.Plan.Slug, (IReadOnlyList<string>)x.Own.Select(o => PlanRefs.Qualify(x.Plan.Slug, o.Id)).ToArray(), repositoryOrders[x.Plan.Slug]))
            .ToList());

        // Last: what each waiting merge-when-green request waits for (critterstack#39), over the merge order's upstream walk, so the card says
        // exactly what the service will act on.
        foreach (var (key, request) in mergeRequests)
        {
            if (!finals.TryGetValue(key, out var view) || view.MergeRequest is null) continue;
            var decision = Merging.MergeWhenGreen.Decide(request, view, MergeUpstreamOf(key, finals, depsByKey), MergeMethodOf(view, stores.Repositories));
            finals[key] = view with { MergeRequest = Merging.MergeWhenGreen.View(request, decision) };
        }

        var result = new Dictionary<string, PlanStatusView>();
        foreach (var (plan, stampedOwn) in stampedPlans)
        {
            var document = plan.Document!;
            var own = stampedOwn.Select(x => finals[PlanRefs.Qualify(plan.Slug, x.Id)]).ToArray();
            var borrowed = borrowedOf(document);

            var repositoryOrder = repositoryOrders[plan.Slug];

            result[plan.Slug] = new PlanStatusView(
                plan.Slug,
                document.Title,
                document.Color,
                own,
                own.Where(x => x.Ready).Select(x => x.Id).ToArray())
            {
                Borrowed = borrowed,
                LastActivityAt = lastActivity(plan, own, stores),
                Repositories = pills(own),
                Live = own.Any(x => x.ClaimedBy is not null && Sessions.ClaimHealth.IsWorking(x.ClaimHealth)),
                Lead = Leads.QuestionRouting.View(document.Lead, stores),
                RepositoryOrder = repositoryOrder,
                Needs = Plans.PlanNeeds.For(own, ids => Plans.NodeStances.HeldBy(ids.Select(id => PlanRefs.Qualify(plan.Slug, id)), dependents, finals)),
                GitHubProblem = document.Nodes.Any(n => n.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest or PlanNodeKind.Consume)
                    ? stores.GitHubProblem
                    : null,
                Reservation = reservation,
                MachineResources = machineResources.Count > 0 ? machineResources : null
            };
        }

        return result;
    }

    /// <summary>The nearest upstream nodes with an open PR, each with its PR: what a merge-when-green request waits on (critterstack#39).</summary>
    public static IReadOnlyList<(string Node, int Pr)> MergeUpstreamOf(string key, IReadOnlyDictionary<string, NodeStatusView> views,
        IReadOnlyDictionary<string, string[]> deps)
        => Plans.MergeOrder.OpenUpstream(key, views, deps)
            .Select(x => (Node: x, Pr: Plans.MergeOrder.OpenPr(views[x])!.Value.Pr))
            .ToList();

    /// <summary>The merge method the node's repository declared, or null for a merge commit.</summary>
    public static string? MergeMethodOf(NodeStatusView view, Repositories.RepositoryRegistry repositories)
        => view.Repository is { } repository ? repositories.Find(repository)?.MergeMethod : null;

    /// <summary>The plan's version diamonds, stamped on the low pins after every node is derived, since a diamond needs every consume's pin.</summary>
    private static void versionSkew(RegisteredPlan plan, Dictionary<string, NodeStatusView> views, ObservationStores stores)
    {
        var document = plan.Document!;
        var consumes = document.Nodes.Where(x => x.Kind == PlanNodeKind.Consume && x.Repo is not null && x.Package is not null)
            .Select(x => new SkewConsume(PlanRefs.Qualify(plan.Slug, x.Id), x.Repo!, x.Package!, views[PlanRefs.Qualify(plan.Slug, x.Id)].Pin?.Pinned))
            .ToList();
        var publishes = document.Nodes.Where(x => x is { Kind: PlanNodeKind.Publish, Rehearses: null } && x.Package is not null)
            .Select(x => ownerOf(x, stores.Repositories) is { } owner
                ? new SkewPublish(x.Id, x.Package!, owner, realShipped(plan.Slug, x, stores)?.Text ?? x.Version)
                : null)
            .OfType<SkewPublish>()
            .ToList();
        if (consumes.Count == 0 || publishes.Count == 0) return;

        foreach (var (key, warnings) in VersionSkew.For(consumes, publishes))
        {
            var view = views[key] with { VersionSkew = warnings };
            views[key] = view with { Needs = Plans.PlanNeeds.Of(view) };
        }
    }

    // Counted from the cards' own Repository, so a card and a pill cannot disagree.
    private static IReadOnlyList<RepositoryPillView> pills(IReadOnlyList<NodeStatusView> own)
    {
        // In the order the plan first mentions each repository, the plan-level pill last.
        return own
            .GroupBy(node => node.Repository)
            .OrderBy(g => g.Key is null ? 1 : 0)
            .Select(g => new RepositoryPillView(
                g.Key,
                g.Count(node => node.Status == "done"),
                g.Count(),
                g.Any(node => node.ClaimedBy is not null && Sessions.ClaimHealth.IsWorking(node.ClaimHealth))))
            .ToArray();
    }

    private static DateTimeOffset? lastActivity(RegisteredPlan plan, IEnumerable<NodeStatusView> nodes, ObservationStores stores)
    {
        // A file-sourced plan's LoadedAt is when it was read, not when it changed.
        DateTimeOffset? latest = plan.Source == PlanSource.Store ? plan.LoadedAt : null;

        foreach (var node in nodes)
        {
            if (node.ObservedAt is { } observed) latest = later(latest, observed);
            if (stores.Claims.Latest(plan.Slug, node.Id) is { } claim) latest = later(latest, claim.ActivityAt());
        }

        return latest;

        static DateTimeOffset later(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x > b ? x : b;
    }

    /// <summary>A node's own last activity: the newer of its observation and its latest claim's, or null when neither says.</summary>
    private static DateTimeOffset? activityAt(DateTimeOffset? observed, NodeClaim? claim)
    {
        var claimed = claim?.ActivityAt();
        if (observed is null) return claimed;
        if (claimed is null) return observed;
        return observed > claimed ? observed : claimed;
    }

    private static HashSet<string> transitiveDependents(string key, Dictionary<string, List<string>> dependents)
    {
        var reach = new HashSet<string>();
        var stack = new Stack<string>(dependents[key]);
        while (stack.Count > 0)
        {
            var next = stack.Pop();
            if (!reach.Add(next)) continue;
            foreach (var further in dependents[next]) stack.Push(further);
        }

        return reach;
    }

    private static string? ownerOf(PlanNode? node, Repositories.RepositoryRegistry repositories)
        => node is null ? null : Repositories.RepositoryAttribution.For(node, repositories) ?? node.Repo;

    private static NodeStatusView statusOf(
        string plan,
        PlanNode node,
        string[] resolvedDeps,
        ObservationStores stores,
        Dictionary<string, (string Package, PackageVersion Version)> published,
        Func<string, PlanNode?> resolveNode,
        bool assertionsAllowed = false,
        Plans.AgentApproval? reverifyAsked = null,
        PinBranch branch = default,
        PlanDocument? document = null,
        IReadOnlyList<PackageVersion>? shipped = null)
    {
        return node.Kind switch
        {
            PlanNodeKind.Issue or PlanNodeKind.PullRequest => gitHubNode(node, stores.GitHub, stores.CheckCounts, stores.GitHubProblem),
            PlanNodeKind.Publish => publishNode(plan, node, stores, published, document),
            PlanNodeKind.Consume => consumeNode(node, resolvedDeps, stores.Pins, published, resolveNode, branch, stores.GitHubProblem, shipped)
                is var consumed && document is not null ? withPin(plan, node, consumed, resolvedDeps, resolveNode, stores, branch, document) : consumed,
            PlanNodeKind.TestRunGate => rearmed(reverifyAsked, document?.StalePassAccepted.GetValueOrDefault(node.Id),
                gateNode(plan, node, stores, assertionsAllowed, reverifyAsked)),
            PlanNodeKind.Slice => sliceNode(plan, node, stores.Specs),
            PlanNodeKind.Person => bare(node, "open", null, "a person does this"),
            PlanNodeKind.Review => reviewNode(plan, node, stores.Reviews.For(plan, node.Id)) with { Review = stores.Reviews.For(plan, node.Id) },
            _ => bare(node, "unknown", null, null)
        };
    }

    private static NodeStatusView gitHubNode(PlanNode node, GitHubStatusCache observations, CheckCountsCache checkCounts, string? gitHubProblem = null)
    {
        var number = node.Kind == PlanNodeKind.Issue ? node.Issue : node.PullRequest;
        if (number is null) return bare(node, "unrealized", null, null);

        var @ref = $"{node.Repo}#{number}";
        var observation = observations.Find(@ref);
        if (observation is null) return bare(node, "unknown", @ref, gitHubProblem);

        var status = classifyObserved(node.Kind, observation);
        var worst = node.Kind == PlanNodeKind.PullRequest ? null : worstChecks(observation.ClosingPrs);

        return new NodeStatusView(
            node.Id,
            PlanWire.ToWire(node.Kind),
            node.Title,
            status,
            Ready: false,
            @ref,
            Detail: null,
            observation.Title,
            observation.Assignees is { Count: > 0 } assignees ? assignees : null,
            observation.ClosingPrs is { Count: > 0 } prs
                ? prs.Where(x => x.State == "open").Select(x => x.Number).ToArray()
                : null,
            observation.ObservedAt,
            node.DependsOn)
        {
            Checks = node.Kind == PlanNodeKind.PullRequest ? observation.Checks : worst?.Checks,
            CheckCounts = node.Kind == PlanNodeKind.PullRequest
                ? checkCounts.For(@ref)
                : worst is null ? null : checkCounts.For($"{node.Repo}#{worst.Number}"),
            Prs = pullRequests(node, number.Value, observation, checkCounts)
        };
    }

    /// <summary>
    /// A consume node's pin-bump PR, observed by the sweep like a pr node's, so the card's PR line, merge-on-green and the
    /// needs read it the way they read an issue's. Only the PR: the pin still decides the node's status.
    /// </summary>
    private static NodeStatusView withBumpPr(PlanNode node, NodeStatusView view, PlanDocument document, ObservationStores stores)
    {
        if (node.Kind != PlanNodeKind.Consume || document.BumpPrs.GetValueOrDefault(node.Id) is not { } bump) return view;

        var @ref = $"{bump.Repo}#{bump.Number}";
        if (stores.GitHub.Find(@ref) is not { State: not "missing" } observation) return view;

        var pr = PullRequestView.From(bump.Repo, bump.Number, observation, stores.CheckCounts.LiveFor(@ref), stores.CheckCounts.BaseFor(bump.Repo));
        return view with
        {
            Prs = [pr],
            OpenPrs = pr.IsOpen ? [bump.Number] : null,
            Checks = pr.IsOpen ? observation.Checks : view.Checks,
            CheckCounts = pr.IsOpen ? stores.CheckCounts.For(@ref) : view.CheckCounts
        };
    }

    /// <summary>
    /// An issue node's linked PRs, observed by the sweep like a pr node's and added to the ones GitHub's closing keywords found, so
    /// the card's PR line, follow-ups and merge-on-green read a "Part of #n" PR exactly as they read a "Fixes #n" one. An open one makes an open
    /// issue <c>pr-open</c>, as a closing PR would. ⚠️ Only the PR: a linked PR merging never closes the node
    /// (<c>a_linked_pr_never_closes_its_node</c>); the issue closing does, or the worker's <c>leftOut</c> holds it as partial.
    /// </summary>
    private static NodeStatusView withLinkedPrs(PlanNode node, NodeStatusView view, PlanDocument document, ObservationStores stores)
    {
        if (node.Kind != PlanNodeKind.Issue || document.LinkedPrs.GetValueOrDefault(node.Id) is not { Count: > 0 } linked) return view;

        var known = (view.Prs ?? []).Select(x => x.Number).ToHashSet();
        var added = linked
            .Where(x => known.Add(x.Number))
            .Select(x => (Link: x, Observation: stores.GitHub.Find($"{x.Repo}#{x.Number}")))
            .Where(x => x.Observation is { State: not "missing" })
            .Select(x => PullRequestView.From(x.Link.Repo, x.Link.Number, x.Observation!, stores.CheckCounts.LiveFor($"{x.Link.Repo}#{x.Link.Number}"),
                stores.CheckCounts.BaseFor(x.Link.Repo)))
            .ToList();
        if (added.Count == 0) return view;

        var open = added.Where(x => x.IsOpen).ToList();
        var first = open.FirstOrDefault();
        return view with
        {
            Prs = [.. view.Prs ?? [], .. added],
            OpenPrs = open.Count == 0 ? view.OpenPrs : [.. view.OpenPrs ?? [], .. open.Select(x => x.Number)],
            Status = open.Count > 0 && view.Status is "open" or "claimed" ? "pr-open" : view.Status,
            Checks = view.Checks ?? first?.Checks,
            CheckCounts = view.CheckCounts ?? (first is null ? null : stores.CheckCounts.For($"{node.Repo}#{first.Number}"))
        };
    }

    /// <summary>The node's pull requests as one shape. A missing reference has none.</summary>
    private static IReadOnlyList<PullRequestView>? pullRequests(PlanNode node, int number, GitHubObservation observation, CheckCountsCache live)
    {
        if (node.Repo is not { } repo || observation.State == "missing") return null;

        var defaultBranch = live.BaseFor(repo);
        if (node.Kind == PlanNodeKind.PullRequest)
            return [PullRequestView.From(repo, number, observation, live.LiveFor($"{repo}#{number}"), defaultBranch)];

        return observation.ClosingPrs is { Count: > 0 } closing
            ? closing.Select(x => PullRequestView.From(repo, x, live.LiveFor($"{repo}#{x.Number}"), defaultBranch)).ToList()
            : null;
    }

    /// <summary>The open closing PR with the worst CI verdict: failure/error beat pending/expected
    /// beat success. Null when no open PR carries checks.</summary>
    private static ClosingPr? worstChecks(IReadOnlyList<ClosingPr> closingPrs)
        => closingPrs
            .Where(x => x.State == "open" && x.Checks is not null)
            .OrderBy(x => checksRank(x.Checks!))
            .FirstOrDefault();

    private static int checksRank(string checks) => checks switch
    {
        "failure" or "error" => 0,
        "pending" or "expected" => 1,
        _ => 2
    };

    private static string classifyObserved(PlanNodeKind kind, GitHubObservation observation)
    {
        if (observation.State == "missing") return "missing";

        if (kind == PlanNodeKind.PullRequest)
        {
            return observation.State switch
            {
                "merged" => "done",
                "closed" => "abandoned",
                _ => "open"
            };
        }

        if (observation.State == "closed") return "done";
        if (observation.ClosingPrs.Any(x => x.State == "open")) return "pr-open";
        if (observation.Labels.Contains(ClaimedLabel) || observation.Assignees.Count > 0) return "claimed";
        return "open";
    }

    private static NodeStatusView publishNode(
        string plan,
        PlanNode node,
        ObservationStores stores,
        Dictionary<string, (string Package, PackageVersion Version)> published,
        PlanDocument? document = null)
    {
        var @ref = $"{node.Feed}/{node.Package}";
        var rehearsedBy = document?.Nodes.FirstOrDefault(x => x.Rehearses == node.Id)?.Id;
        var real = node.Rehearses is { } target ? document?.FindNode(target) : null;
        var observation = stores.NuGet.Find(node.Feed!, node.Package!);

        if (observation is null) return bare(node, "unknown", @ref, null) with { RehearsedBy = rehearsedBy, Pack = packView(plan, node, real, stores, []) };
        if (observation.Error is not null) return bare(node, "missing", @ref, observation.Error, observation.ObservedAt) with { RehearsedBy = rehearsedBy };

        var versions = observation.Versions
            .Select(PackageVersion.TryParse)
            .Where(x => x is not null)
            .Select(x => x!)
            .ToArray();
        var latest = versions.Length > 0 ? versions.Max() : null;

        var (status, detail, doneVersion) = node.Rehearses is not null
            ? classifyRehearsal(plan, node, real, versions, stores.Baselines)
            : classifyPublish(plan, node, versions, latest, stores.Baselines);

        if (doneVersion is not null) published[PlanRefs.Qualify(plan, node.Id)] = (node.Package!, doneVersion);

        return bare(node, status, @ref, detail, observation.ObservedAt) with
        {
            RehearsedBy = rehearsedBy,
            Pack = packView(plan, node, real, stores, versions)
        };
    }

    /// <summary>
    /// A rehearsal is done when the folder feed has a pack of the release its real publish is for: any <c>-local.N</c> of it,
    /// the newest deciding, so a later pack moves every consumer on. Its own baseline means nothing: a local feed holds whatever was
    /// packed into it, which is exactly what made <c>major bump above 9.4.0-pt209.6</c> the train's reading.
    /// </summary>
    private static (string Status, string Detail, PackageVersion? DoneVersion) classifyRehearsal(
        string plan, PlanNode node, PlanNode? real, PackageVersion[] versions, PublishBaselines baselines)
    {
        if (real is null) return ("unknown", $"rehearses '{node.Rehearses}', which is not in this plan", null);
        if (LocalPacks.BaseOf(real, baselines.TryGet(plan, real.Id)) is not { } release)
            return ("unknown", $"'{real.Id}' names no release yet (its baseline on {real.Feed} is not observed)", null);

        var packs = versions.Where(x => LocalPacks.SameRelease(x, release)).ToArray();
        return packs.Length > 0
            ? ("done", $"rehearsed {release} as {packs.Max()}", packs.Max())
            : ("waiting", $"waiting for a local pack of {release} (rehearses '{real.Id}')", null);
    }

    /// <summary>What to pack for a publish node on a folder feed, or null for a real feed.</summary>
    private static LocalPackView? packView(string plan, PlanNode node, PlanNode? real, ObservationStores stores, PackageVersion[] versions)
    {
        if (node.Feed is null || !stores.FolderFeeds.TryGetValue(node.Feed, out var folder)) return null;

        var repository = RepositoryAttribution.For(node, stores.Repositories);
        var recipe = repository is null ? null : stores.Repositories.Find(repository)?.Pack;
        var release = real is not null
            ? LocalPacks.BaseOf(real, stores.Baselines.TryGet(plan, real.Id))
            : LocalPacks.BaseOf(node, stores.Baselines.TryGet(plan, node.Id));

        string? why = release is not null ? null
            : real is not null ? $"'{real.Id}' names no release yet"
            : node.Bump is not null ? "a bump names no release until the feed has a baseline: declare 'version:' or 'rehearses:'"
            : "no release to pack";

        return new LocalPackView(node.Feed, folder, release?.ToString(), release is null ? null : LocalPacks.Next(release, versions), why,
            repository, recipe?.Command, recipe?.Cwd, recipe?.Timeout);
    }

    private static (string Status, string Detail, PackageVersion? DoneVersion) classifyPublish(
        string plan, PlanNode node, PackageVersion[] versions, PackageVersion? latest, PublishBaselines baselines)
    {
        // An exact declared version outranks bump derivation: the author said the target.
        if (node.Version is not null)
        {
            var declared = versions.FirstOrDefault(x => x.Text == node.Version);
            return declared is not null
                ? ("done", $"observed {node.Version}", declared)
                : ("waiting", $"waiting for {node.Version}" + (latest is null ? "" : $" — latest is {latest}"), null);
        }

        var baseline = baselines.TryGet(plan, node.Id);
        if (baseline is null) return ("unknown", "baseline pending first feed observation", null);

        if (baseline.Length == 0)
        {
            // The package did not exist when watching began: any version is the first publish.
            return latest is null
                ? ("waiting", "waiting for the first publish", null)
                : ("done", $"first publish observed: {latest}", latest);
        }

        var baselineVersion = PackageVersion.TryParse(baseline)!;
        var newer = versions.Where(x => x.CompareTo(baselineVersion) > 0).ToArray();
        var satisfying = newer.Where(x => x.SatisfiesBumpFrom(baselineVersion, node.Bump!.Value)).ToArray();

        if (satisfying.Length > 0)
        {
            var best = satisfying.Max()!;
            return ("done", $"observed {best} ({PlanWire.ToWire(node.Bump!.Value)} above {baseline})", best);
        }

        if (newer.Length > 0)
        {
            return ("mismatch",
                $"declared a {PlanWire.ToWire(node.Bump!.Value)} bump from {baseline} but observed only "
                + string.Join(", ", newer.Select(x => x.Text)),
                null);
        }

        return ("waiting", $"waiting for a {PlanWire.ToWire(node.Bump!.Value)} bump above {baseline}", null);
    }

    /// <summary>
    /// Done = the downstream repo's committed pin caught up to what an upstream publish node
    /// actually shipped — two observations agreeing, no assertion anywhere. Without a done
    /// upstream publish for the same package there is no target yet, so the node waits
    /// (blocked by its dependencies as usual); with no publish dependency at all the plan
    /// gives the watcher nothing to compare against, and that surfaces as its own detail. The
    /// upstream publish may live in another plan — that is the whole point of cross-plan edges.
    /// </summary>
    /// <param name="branch">The branch the node's pin is read from, null for the remote's default, and
    /// whether it is the plan's integration branch by implication. The detail says where the pin came from, so a stale
    /// read of main and a stale read of the integration branch never look like one fact.</param>
    private static NodeStatusView consumeNode(
        PlanNode node,
        string[] resolvedDeps,
        PackagePinCache pins,
        Dictionary<string, (string Package, PackageVersion Version)> published,
        Func<string, PlanNode?> resolveNode,
        PinBranch branch = default,
        string? gitHubProblem = null,
        IReadOnlyList<PackageVersion>? shipped = null)
    {
        var @ref = $"{node.Repo}:{node.Package}";
        var pin = pins.Find(node.Repo!, node.Package!, branch.Name);
        if (pin is null) return bare(node, "unknown", @ref, gitHubProblem);

        // Only an implied integration branch falls back to the default branch while the repository lacks it; a branch
        // the node or its repository named reads as having nothing (decided 2026-10-22).
        if (!branch.Implied) pin = pin.AsNamed();

        // A named manifest the repository does not have is a wiring fault, the way an unconfigured
        // feed is on a publish node — not "pinned nothing", which would wait for ever
        // on a file nobody will ever commit to. Source is the manifest whenever the file was read.
        if (node.Manifest is not null && pin.Source is null)
        {
            var at = pin.Worktree is not null ? $"in {pin.Worktree} on {pin.Branch}"
                : pin.FellBackTo is not null ? $"on {pin.FellBackTo} of {node.Repo} (integration branch {pin.Branch} not created there yet)"
                : pin.Branch is not null ? $"on {pin.Branch} of {node.Repo}"
                : $"at HEAD of {node.Repo}";
            return bare(node, "missing", @ref, $"{node.Manifest} not found {at}", pin.ObservedAt);
        }

        var pinned = PackageVersion.TryParse(pin.Version);
        var pinnedText = (pin.Version ?? "nothing") + pin.Where;

        var targets = resolvedDeps
            .Select(published.GetValueOrDefault)
            .Where(x => string.Equals(x.Package, node.Package, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Version)
            .ToArray();

        if (targets.Length == 0)
        {
            var hasPublishDependency = resolvedDeps
                .Select(resolveNode)
                .Any(x => x is { Kind: PlanNodeKind.Publish }
                          && string.Equals(x.Package, node.Package, StringComparison.OrdinalIgnoreCase));

            return bare(node,
                hasPublishDependency ? "waiting" : "unknown",
                @ref,
                hasPublishDependency
                    ? $"pinned {pinnedText}; upstream publish not observed done yet"
                    : $"no upstream publish node for {node.Package} — nothing to compare the pin against",
                pin.ObservedAt);
        }

        // The newest real release of the package in the plan wins over the one this node is linked to: Polecat took JasperFx 2.100.1
        // mid-train and a Wolverine card linked to the 2.100.0 publish read done. Within the linked release's major only, so a 2.x consumer is never
        // told to take the 3.0 train, and never for a node a rehearsal feeds: its local pack is the replay's to move.
        var linked = targets.Max()!;
        var target = targets.Any(x => LocalPacks.IsLocal(x.Text))
            ? linked
            : (shipped ?? []).Where(x => x.Major == linked.Major && x.CompareTo(linked) > 0).Append(linked).Max()!;

        return pinned is not null && pinned.CompareTo(target) >= 0
            ? bare(node, "done", @ref, $"pinned {pinned}{pin.Where} (published {target})", pin.ObservedAt)
            // Said as the action it is: nothing will happen by itself, and "waiting for 2.97.0" read as a healthy wait for a thing that had shipped.
            : bare(node, "waiting", @ref, $"{target} has shipped: bump this pin (pinned {pinnedText})", pin.ObservedAt) with { BumpDue = target.ToString() };
    }

    /// <summary>
    /// A gate is evidence, and its evidence is a run that announced itself with
    /// BOBCAT_RUN_TAG={plan}/{nodeId}. The LATEST correlated run is the verdict — gates
    /// re-run, and the plan cares about the current state of the evidence, not the history
    /// (which stays on the run cards). Exit code 2 / indeterminate outcomes render as failed
    /// with the honest detail, and an orphaned run is a failed gate too: a suite whose
    /// publisher died proved nothing.
    /// </summary>
    /// <summary>
    /// A slice node is an Event Modeling slice as a work item, and its done-evidence is its
    /// bound specifications — identity <c>{Feature}/{Scenario}</c> — each observed green.
    /// Nothing here asserts: an agent saying "the slice is built" moves no status — only green
    /// specs do.
    /// </summary>
    /// <remarks>
    /// Evidence still accumulates across runs, but a node reads only the runs entitled to speak
    /// for it (issue #29): its own agent's, tagged <c>{plan}/{nodeId}</c>, then any untagged run.
    /// A run tagged for a DIFFERENT node came from a worktree that by construction does not hold
    /// this slice's work, and letting it answer here is what made a finished slice un-finish
    /// whenever a neighbour's agent completed a run.
    /// </remarks>
    private static NodeStatusView sliceNode(string plan, PlanNode node, SpecEvidenceCache specs)
    {
        var @ref = node.Slice;

        // No bound specs means nothing can ever prove the slice, and an unprovable slice must
        // never quietly count as done — the completeness rule ("a slice is not done while any
        // declared scenario lacks a bound, passing spec") starts by refusing the empty case.
        if (node.Specs.Count == 0)
        {
            return bare(node, "unrealized", @ref,
                "no specifications bound — bind {Feature}/{Scenario} identities so evidence can prove the slice");
        }

        // Same unknown-vs-waiting discipline as a test-run-gate: "we have not looked" and
        // "the specs have not run" are different facts. Unknown still derives as ready — the
        // action on a slice is BUILDING it, and an unreachable evidence source should not
        // stop an agent from starting.
        if (!specs.Observed)
        {
            return bare(node, "unknown", @ref, "Bobcat not polled yet");
        }

        if (specs.Error is { } error)
        {
            return bare(node, "unknown", @ref, $"Bobcat unreachable — {error}");
        }

        var verdicts = node.Specs
            .Select(x => (Identity: x, Verdict: specs.VerdictFor(x, plan, node.Id)))
            .ToList();

        var failed = verdicts
            .Where(x => x.Verdict is { Green: false, AcceptanceFailing: false })
            .Select(x => x.Identity)
            .ToList();
        if (failed.Count > 0)
        {
            return bare(node, "failed", @ref,
                $"{failed.Count} of {node.Specs.Count} specs failing: {string.Join(", ", failed)}");
        }

        // An Acceptance spec not yet passing (bobcat#545) is not a failure, and it does not
        // prove the slice either: the slice is still being built. So it waits, named apart from a spec
        // that never ran, because "the spec says it is not done" and "nothing has said" are different.
        var unproven = verdicts.Where(x => x.Verdict is null).Select(x => x.Identity).ToList();
        var accepting = verdicts.Where(x => x.Verdict is { AcceptanceFailing: true }).Select(x => x.Identity).ToList();
        if (unproven.Count > 0 || accepting.Count > 0)
        {
            var parts = new List<string>();
            if (accepting.Count > 0)
                parts.Add($"{accepting.Count} of {node.Specs.Count} specs acceptance: failing (not yet passing): {string.Join(", ", accepting)}");
            if (unproven.Count > 0)
                parts.Add($"{unproven.Count} of {node.Specs.Count} specs unproven: {string.Join(", ", unproven)}");
            return bare(node, "waiting", @ref, string.Join("; ", parts));
        }

        // All green. A pass on retry satisfies the gate — the behaviour is proven — but it is
        // named, never collapsed into a clean pass: flakiness stays visible on the plan.
        var retried = verdicts.Count(x => x.Verdict!.Outcome == "PassOnRetry");
        var freshest = verdicts.Max(x => x.Verdict!.FinishedAt);
        return bare(node, "done", @ref,
            $"all {node.Specs.Count} specs green" + (retried > 0 ? $" ({retried} on retry)" : ""),
            freshest);
    }

    /// <summary>
    /// A gate's status from the strongest evidence that speaks for it: a Bobcat run under
    /// its tag, then <c>critterstack gate exec</c>, then an agent's assertion where a person allowed one.
    /// The newest answer at the strongest level wins, and a weaker level is heard only when no
    /// stronger one has spoken — a green exec run never outvotes a red Bobcat run.
    /// </summary>
    /// <summary>
    /// A done gate made <c>stale</c>, and so ready again, when its pass no longer stands for what a done gate says: a person asked for it
    /// to be verified again after its last pass, or it passed on a tree with uncommitted changes. The evidence
    /// stands; only its reach ends.
    /// </summary>
    /// <param name="accepted">A person's acceptance of a stale pass as it stands: it counts for a pass from before it.</param>
    private static NodeStatusView rearmed(Plans.AgentApproval? asked, Plans.AgentApproval? accepted, NodeStatusView gate)
    {
        if (gate.Status != "done") return gate;

        if (asked is not null && (gate.ObservedAt is not { } passed || passed <= asked.At))
            return gate with { Status = "stale", Detail = $"stale — {asked.By} asked for it to be verified again; its last pass is from before that" };

        // A pass on a dirty tree proves less than a ✓ says: stale, and ready again, unless a person accepted that very pass
        // as it stands.
        if (gate.Proof is { Dirty: true } proved)
        {
            if (accepted is not null && gate.ObservedAt is { } passedAt && passedAt <= accepted.At)
            {
                return gate with
                {
                    Detail = $"{gate.Detail}; {proved.Describe()}, accepted as it stands by {accepted.By}",
                    StalePassAccepted = accepted
                };
            }

            return gate with
            {
                Status = "stale",
                StalePass = "dirty",
                Detail = $"stale — {proved.Describe()}: it passed with uncommitted changes in the tree, which no commit carries; a person may accept it as it stands",
                // The steps it passed prove what the gate does not, so none of them reads passed to whoever runs it next.
                Steps = gate.Steps?.Select(x => x.State == "passed" ? x with { State = "stale" } : x).ToList()
            };
        }

        return gate;
    }

    /// <summary>
    /// A review node: waiting until its agent submits findings, then waiting on a PERSON for each one, then on
    /// the fix nodes the accepted ones became. ⚠️ Never done on the review's own word: a review that found nothing is done
    /// only once a person signs it off. Whether the fixes are done is the dependency check (the review depends on each
    /// fix node), so this says "done" for a resolved review and the caller holds it at <c>fixing</c> until they are.
    /// </summary>
    private static NodeStatusView reviewNode(string plan, PlanNode node, Reviews.ReviewRecord? review)
    {
        var key = $"{plan}/{node.Id}";
        if (review is not { Submitted: true })
            return bare(node, "waiting", key, "no review submitted yet — the review agent records its findings with submit_review");

        var open = review.Findings.Count(x => x.Open);
        if (open > 0)
            return bare(node, "findings", key, $"{open} of {review.Findings.Count} finding{(review.Findings.Count == 1 ? "" : "s")} wait for a person to accept or reject", review.SubmittedAt);
        if (!review.Resolved)
            return bare(node, "findings", key, "the review found nothing — a person signs it off before it counts", review.SubmittedAt);

        var accepted = review.FixNodes.Count();
        return bare(node, "done", key,
            review.Findings.Count == 0 ? $"found nothing; signed off by {review.SignedOffBy}"
                : $"{accepted} finding{(accepted == 1 ? "" : "s")} accepted and fixed, {review.Findings.Count - accepted} rejected", review.SubmittedAt);
    }

    // Unset, Bobcat publishes to 5525, critterstack's own address: only a BOBCAT_MONITOR_URL naming somewhere else keeps a run away.
    private const string MonitorHint = "BOBCAT_MONITOR_URL unset or naming critterstack (5525 by default)";

    private static NodeStatusView gateNode(string plan, PlanNode node, ObservationStores stores, bool assertionsAllowed,
        Plans.AgentApproval? reverifyAsked = null)
    {
        var correlation = $"{plan}/{node.Id}";
        var runs = stores.Runs;

        var everything = stores.Gates.For(plan, node.Id);
        // After a re-verify request a step is decided only by runs that started after it: every step reads pending until
        // it is run again, and the older runs stay in the stream, the zoom's runs and the Activity as history. A gate with no steps
        // is held by the request in rearmed, as before.
        var since = node.Steps.Count > 0 ? reverifyAsked?.At : null;
        var evidence = since is { } at && everything is not null ? everything.Since(at) : everything;

        // A step's own Bobcat run (tagged {plan}/{node}/{step}) is step evidence beside its exec run;
        // the newer of the two decides the step (GateEvidence.resolve). A step that runs a Bobcat Gate
        // publishes one run per unit under {plan}/{node}/{step}/{project}.{framework}.
        var stepRuns = node.Steps.Count == 0 || runs is not { Observed: true, Error: null }
            ? null
            : node.Steps
                .Select(x => (x.Id, Runs: since is { } after
                    ? runs.LatestUnder(RunTag.ForStep(plan, node.Id, x.Id)).Where(r => r.Run.StartedAt >= after).ToList()
                    : runs.LatestUnder(RunTag.ForStep(plan, node.Id, x.Id))))
                .Where(x => x.Runs.Count > 0)
                .ToDictionary(x => x.Id, x => x.Runs);
        // Each step carries its re-run command, and a step whose Bobcat run is in flight carries that run's live
        // count: the zoom view's bar, from the same memory the whole-gate bar reads.
        var steps = node.Steps.Count == 0
            ? null
            : (evidence ?? new Gates.GateEvidence()).StepsAgainst(node.Steps, stores.Gates.AsOf, stepRuns, correlation, stores.FailingTests)
                .Select(step => step is { State: "running", Evidence: "run", RunId: { } stepRunId } && stores.LiveRuns.For(stepRunId) is { } stepLive
                    ? step with { Progress = stepLive }
                    : step)
                .Select(step => step.Units is { } units
                    ? step with { Units = units.Select(x => x is { State: "running" } && stores.LiveRuns.For(x.RunId) is { } unitLive ? x with { Progress = unitLive } : x).ToList() }
                    : step)
                .ToList();

        var run = runs is { Observed: true, Error: null } ? runs.LatestFor(correlation) : null;
        if (run is not null && node.Steps.Count == 0)
        {
            var live = run is { Finished: false, Orphaned: false } ? stores.LiveRuns.For(run.RunId) : null;
            // A run-backed pass still says the commit it ran on where the exec run that launched it recorded one (net11 gotcha 26).
            var (wrappedAt, wrappedProof) = run is { Finished: true, ExitCode: 0 } && !Bobcat.RunVerdicts.RanNothing(run) && evidence is not null
                ? evidence.WrappingProof(run) : (null, null);
            var gate = bobcatGate(node, correlation, run, live) with
            {
                RunId = run.RunId, Evidence = "run", Steps = steps, Progress = live, ProvenAt = wrappedAt, Proof = wrappedProof
            };
            // What kind of red it is, read after the status and never into it.
            return gate.Status == "failed" ? withFailure(gate, (evidence ?? new Gates.GateEvidence()).FailureOf(run, stores.FailingTests)) : gate;
        }

        // No run under the exact tag, and the suite may be a Bobcat Gate, which tags each unit {plan}/{node}/{unit}.
        if (run is null && node.Steps.Count == 0 && runs is { Observed: true, Error: null }
            && (evidence ?? new Gates.GateEvidence()).ObservedUnits(runs.LatestUnder(correlation), stores.Gates.AsOf, stores.FailingTests) is { Units: { } gateUnits } byUnits)
        {
            var units = gateUnits
                .Select(x => x is { State: "running" } && stores.LiveRuns.For(x.RunId) is { } unitLive ? x with { Progress = unitLive } : x)
                .ToList();
            return withFailure(bare(node, byUnits.Status, correlation, byUnits.Detail, byUnits.ObservedAt) with
            {
                Evidence = "run", Units = units, ProvenAt = byUnits.ProvenAt, Proof = byUnits.Proof, Progress = units.FirstOrDefault(x => x.Progress is not null)?.Progress
            }, byUnits.Failure);
        }

        // With steps declared, the steps are the verdict. A run under the gate's own tag names no
        // step, so it is said on the detail, where a person can see it and re-tag the next one, and decides
        // nothing: one stray un-suffixed run used to turn a gate of red or unrun steps green.
        var unassigned = run is not null ? $"; {unassignedRun(correlation, run)}" : "";

        // critterstack gate exec is a second, independent observation: it answers even when Bobcat cannot,
        // because it never needed Bobcat to see the run.
        if (node.Steps.Count > 0)
        {
            var bySteps = (evidence ?? new Gates.GateEvidence()).ObservedSteps(node.Steps, stores.Gates.AsOf, stepRuns, out var source);

            // Re-verified: a gate that passed before the request and has not passed again since is stale, its steps
            // pending, until each is run again. It keeps what it proved before.
            if (reverifyAsked is { } asked && bySteps is null or { Status: "waiting" }
                && everythingSteps(plan, node, stores, everything) is { Status: "done" } before)
            {
                var unproven = steps!.Where(x => x.State != "passed").Select(x => x.Id).ToList();
                return bare(node, "stale", correlation,
                        $"stale — {asked.By} asked for it to be verified again; not run since: {string.Join(", ", unproven)}", before.ObservedAt)
                    with { Evidence = source, Steps = steps, ProvenAt = before.ProvenAt, Proof = before.Proof };
            }

            if (bySteps is not null)
                return bare(node, bySteps.Status, correlation, bySteps.Detail + unassigned, bySteps.ObservedAt) with { Evidence = source, Steps = steps, ProvenAt = bySteps.ProvenAt, Proof = bySteps.Proof };
        }
        else if (evidence?.Observed(stores.Gates.AsOf, failing: stores.FailingTests) is { } observed)
        {
            return withFailure(bare(node, observed.Status, correlation, observed.Detail, observed.ObservedAt) with { Evidence = "exec", Steps = steps, ProvenAt = observed.ProvenAt, Proof = observed.Proof },
                observed.Failure);
        }

        if (evidence?.AssertedVerdict() is { } asserted)
        {
            if (assertionsAllowed)
            {
                return bare(node, asserted.Status, correlation, asserted.Detail + unassigned, asserted.ObservedAt) with { Evidence = "asserted", Steps = steps };
            }
        }

        // An assertion nobody allowed is said, so the agent's claim is visible, and moves nothing.
        var unheard = evidence?.Asserted is { } said
            ? $"; {said.By} asserted it {(said.Passed ? "passing" : "failing")}, which does not count until a person allows asserted results on this gate"
            : "";

        // Never looked, or looked and couldn't see. Either way the honest answer is "unknown",
        // not "waiting" — "no run yet" and "we cannot tell whether there was a run" are
        // different facts, and only one of them means the gate is genuinely outstanding.
        if (!runs.Observed)
        {
            return bare(node, "unknown", correlation, $"Bobcat not polled yet{unheard}") with { Steps = steps };
        }

        if (runs.Error is { } error)
        {
            return bare(node, "unknown", correlation, $"Bobcat unreachable — {error}{unheard}") with { Steps = steps };
        }

        // A gate with steps is proven per step, so its tag is each step's: the bare one would make a run that counts for nothing.
        var how = node.Steps.Count > 0
            ? $"no step run observed — run each of its {node.Steps.Count} steps through `critterstack gate exec {correlation} --step <id> -- <command>`, which sets the tag, or launch each step's suite with BOBCAT_RUN_TAG={correlation}/<step> and {MonitorHint}"
            : $"no run observed — run it through `critterstack gate exec {correlation} -- <command>`, which sets the tag, or launch the suite with BOBCAT_RUN_TAG={correlation} and {MonitorHint}";
        return bare(node, "waiting", correlation, $"{how}{unassigned}{unheard}") with { Steps = steps };
    }

    /// <summary>A failed gate with no steps says what kind of red it is: laid on a status already decided, never read back.</summary>
    private static NodeStatusView withFailure(NodeStatusView gate, Gates.GateFailure? failure)
        => gate.Status == "failed" && failure is not null
            ? gate with { Failure = failure.Kind, FailedTests = failure.FailedTests, Failing = failure.Failing }
            : gate;

    /// <summary>What a gate's steps said before a re-verify request: every run, the request ignored.</summary>
    private static Gates.GateVerdict? everythingSteps(string plan, PlanNode node, ObservationStores stores, Gates.GateEvidence? everything)
    {
        var runs = stores.Runs;
        var stepRuns = runs is not { Observed: true, Error: null }
            ? null
            : node.Steps
                .Select(x => (x.Id, Runs: runs.LatestUnder(RunTag.ForStep(plan, node.Id, x.Id))))
                .Where(x => x.Runs.Count > 0)
                .ToDictionary(x => x.Id, x => x.Runs);
        return (everything ?? new Gates.GateEvidence()).ObservedSteps(node.Steps, stores.Gates.AsOf, stepRuns, out _);
    }

    /// <summary>A Bobcat run under the gate's own tag on a gate that declares steps: named, so a person
    /// can see it, and never counted, since it says nothing about any one step.</summary>
    private static string unassignedRun(string correlation, Bobcat.BobcatRun run)
    {
        var outcome = run switch
        {
            { Orphaned: true } => "orphaned",
            { Finished: false } => "running",
            { ExitCode: 0 } when Bobcat.RunVerdicts.RanNothing(run) => Bobcat.RunVerdicts.NothingRan,
            { ExitCode: 0 } => "passed",
            _ => "failed"
        };
        return $"a Bobcat run under {correlation} ({run.Suite}, {outcome}) names no step and decides nothing — a step's run is tagged {correlation}/<step>";
    }

    private static NodeStatusView bobcatGate(PlanNode node, string correlation, Bobcat.BobcatRun run, Gates.LiveRunProgress? live = null)
        => run switch
        {
            { Orphaned: true } => bare(node, "failed", correlation,
                $"run of {run.Suite} orphaned — its publisher stopped without finishing", run.StartedAt),

            // The store keeps no count while a run is in flight; the live one comes from the
            // run console's memory when there is one in this process.
            { Finished: false } when live is not null => bare(node, "running", correlation,
                $"{run.Suite} running — {live.Done} of {(live.Total ?? run.TotalScenarios)?.ToString() ?? "?"} finished"
                + (live.Stalled > 0 ? $", {live.Stalled} stalled" : "")
                + (live.Longest is { Length: > 0 } longest ? $"; longest now: {longest}" : ""),
                run.StartedAt),

            { Finished: false } => bare(node, "running", correlation,
                $"{run.Suite} running"
                + (run.TotalScenarios is { } total ? $" — {total} scenarios" : ""),
                run.StartedAt),

            // A run that ran no tests proves nothing (critterstack#59): the gate waits, ready to run again, and says so.
            { ExitCode: 0 } when Bobcat.RunVerdicts.RanNothing(run) => bare(node, "waiting", correlation,
                $"{run.Suite}: {Bobcat.RunVerdicts.NothingRan} — a run that ran no tests never passes a gate", run.StartedAt),

            // Exit 0 is green, and that includes a run whose only non-passing scenarios are Acceptance specs
            // not yet passing (bobcat#545): that is the whole point of Acceptance. They are named,
            // never folded into the clean count or turned into a failure.
            { ExitCode: 0 } => bare(node, "done", correlation,
                $"{run.Suite} passed ({run.Passed} clean"
                + (run.PassedOnRetry > 0 ? $", {run.PassedOnRetry} on retry" : "")
                + acceptanceFailing(run) + ")",
                run.StartedAt),

            _ => bare(node, "failed", correlation,
                $"{run.Suite} failed ({run.Failed} failed"
                + (run.Indeterminate > 0 ? $", {run.Indeterminate} indeterminate" : "")
                + acceptanceFailing(run)
                + $", exit {run.ExitCode})",
                run.StartedAt)
        };

    private static string acceptanceFailing(Bobcat.BobcatRun run)
        => run.AcceptanceFailing > 0 ? $"; acceptance: failing {run.AcceptanceFailing}" : "";

    /// <summary>
    /// A consume node's pin, and where a rehearsed pin stands in the replay: <c>local</c>
    /// while the real release has not shipped, <c>due</c> once it has and the pin is still a local pack, <c>replayed</c> once the pin reaches it.
    /// </summary>
    private static NodeStatusView withPin(string plan, PlanNode node, NodeStatusView view, string[] resolvedDeps, Func<string, PlanNode?> resolveNode,
        ObservationStores stores, PinBranch branch, PlanDocument document)
    {
        var rehearsal = resolvedDeps.Select(resolveNode)
            .FirstOrDefault(x => x is { Kind: PlanNodeKind.Publish, Rehearses: not null }
                                 && string.Equals(x.Package, node.Package, StringComparison.OrdinalIgnoreCase));
        var pin = stores.Pins.Find(node.Repo!, node.Package!, branch.Name);

        string? replay = null;
        string? realVersion = null;
        if (rehearsal is not null)
        {
            var ownerPlan = resolvedDeps.FirstOrDefault(x => resolveNode(x) == rehearsal) is { } key && PlanRefs.IsQualified(key) ? key[..key.IndexOf('/')] : plan;
            var real = rehearsal.Rehearses is { } target ? resolveNode(PlanRefs.Qualify(ownerPlan, target)) : null;
            var shipped = real is null ? null : realShipped(ownerPlan, real, stores);
            realVersion = shipped?.ToString();
            var pinned = PackageVersion.TryParse(pin?.Version);
            replay = shipped is null ? "local"
                : pinned is not null && pinned.CompareTo(shipped) >= 0 ? "replayed"
                : "due";
        }

        // The real release shipped: the pin that took its rehearsal is due to move to it.
        var detail = replay == "due" && view.Status != "done"
            ? $"{realVersion} is published: move this pin to it (pinned {pin?.Version ?? "nothing"}{pin?.Where})"
            // Another node moves it: say which, so the card reads as a wait on that node, not a bump nobody owns.
            : view.BumpDue is { } due && node.BumpedBy is { } by
                ? $"{due} has shipped: '{by}' moves this pin (pinned {pin?.Version ?? "nothing"}{pin?.Where})"
                : view.Detail;

        return view with
        {
            Detail = detail,
            Pin = new ConsumePinView(node.Package!, node.Manifest, branch.Name, pin?.Version, rehearsal?.Id, replay, realVersion, pin?.Worktree,
                node.BumpedBy)
        };
    }

    /// <summary>
    /// Whether this one version, were its feed to list it, would make the publish node done: the rule the sweep's observation is
    /// read by (an exact <c>version:</c>, else a <c>bump</c> above the node's baseline, else a rehearsal's local pack). An asserted
    /// <c>package-published</c> belongs to the nodes it would finish and no others (critterstack#24).
    /// </summary>
    public static bool PublishTakes(string plan, PlanNode node, PlanDocument? document, string version, PublishBaselines baselines)
    {
        if (node.Kind != PlanNodeKind.Publish || PackageVersion.TryParse(version) is not { } asserted) return false;
        PackageVersion[] versions = [asserted];

        return node.Rehearses is { } target
            ? classifyRehearsal(plan, node, document?.FindNode(target), versions, baselines).DoneVersion is not null
            : classifyPublish(plan, node, versions, asserted, baselines).DoneVersion is not null;
    }

    /// <summary>What a real publish has shipped, read straight off the feed, so a consume node needs no edge to it.</summary>
    private static PackageVersion? realShipped(string plan, PlanNode real, ObservationStores stores)
    {
        if (stores.NuGet.Find(real.Feed!, real.Package!) is not { Error: null } observation) return null;
        var versions = observation.Versions.Select(PackageVersion.TryParse).Where(x => x is not null).Select(x => x!).ToArray();
        return classifyPublish(plan, real, versions, versions.Length > 0 ? versions.Max() : null, stores.Baselines).DoneVersion;
    }

    private static NodeStatusView bare(
        PlanNode node, string status, string? @ref, string? detail, DateTimeOffset? observedAt = null)
        => new(
            node.Id, PlanWire.ToWire(node.Kind), node.Title, status, Ready: false,
            @ref, detail, null, null, null, observedAt, node.DependsOn);
}
