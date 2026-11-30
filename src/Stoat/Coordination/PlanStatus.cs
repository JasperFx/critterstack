using Stoat.Coordination.Repositories;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Sessions;

namespace Stoat.Coordination;

/// <summary>Everything the status derivation reads — one aggregate so the read side has one
/// dependency instead of five. A SNAPSHOT: loaded per request from the coordination store's
/// inline projections by <see cref="Observations.IObservationReader"/>, so <see cref="PlanStatus.ForAll"/>
/// stays a pure synchronous function and the store stays the system of record. Runs is the
/// Bobcat observation: Bobcat is a separate MIT tool that Stoat watches over HTTP, so a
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
    /// <summary>
    /// What agents declared about themselves (stoat#53). <see cref="Sessions"/> already has them
    /// merged in — this is the asserted detail the roster shows beside each one.
    /// </summary>
    public AgentDeclarationCache Declarations { get; init; } = new();

    /// <summary>
    /// The active repositories (stoat#70) — what a publish node needs to be attributed to the one
    /// repository whose <c>publishes</c> names its package. Asserted, like the declarations above;
    /// here so a plan's per-repository pills ride the same derivation and the same pushes as its
    /// status.
    /// </summary>
    public RepositoryRegistry Repositories { get; init; } = new([]);

    /// <summary>Test-run gates' own evidence (stoat#98): <c>stoat gate exec</c> runs, observed, and
    /// asserted results, which decide a gate only where a person allowed them.</summary>
    public Gates.GateEvidenceCache Gates { get; init; } = new();

    /// <summary>In-flight Bobcat runs' live progress (stoat#99), from the run console's memory at load.
    /// Never stored; empty with no console in this process.</summary>
    public Gates.LiveRunCache LiveRuns { get; init; } = new();

    /// <summary>Which tests a red gate's Bobcat runs failed (stoat#269), from the run receiver's memory at load, read only for the runs a
    /// red gate names. Never stored; empty with no console in this process.</summary>
    public Gates.FailingTestCache FailingTests { get; init; } = new();

    /// <summary>Open PRs' CI counts from the GitHub sweep's memory. Never stored; empty until the first
    /// sweep, or with no GitHub token.</summary>
    public CheckCountsCache CheckCounts { get; init; } = new();

    /// <summary>When each session last did anything, from the session sweep's memory (stoat#272). Never stored; empty until the first
    /// sweep, and then the roster's <c>ActiveAt</c> is the stored last transition.</summary>
    public Sessions.SessionActivityCache SessionActivity { get; init; } = new();

    /// <summary>Re-verifying gates the branch has moved past, from the connected plan runners (stoat#124). Never
    /// stored; empty with no runner.</summary>
    public Gates.StaleGateCache StaleGates { get; init; } = new();

    /// <summary>How far done gates' proofs are behind their release branches (stoat#228), from connected runners: memory only.</summary>
    public Gates.GateProofCache GateProofs { get; init; } = new();

    /// <summary>Ready nodes the connected runners hold back for a full resource (stoat#101). Never stored.</summary>
    public Gates.ResourceWaitCache ResourceWaits { get; init; } = new();

    /// <summary>Review nodes' findings and the decisions on them (stoat#125).</summary>
    public Reviews.ReviewCache Reviews { get; init; } = new();

    /// <summary>Each plan's runner (stoat#176): attached or not, paused by whom, its slots. Never stored; every plan reads as
    /// having none without a registry.</summary>
    public PlanRunners.PlanRunnerStateCache PlanRunners { get; init; } = new();

    /// <summary>The session limits in force (stoat#197).</summary>
    public Claims.SessionLimitCache SessionLimits { get; init; } = new();

    /// <summary>The configured folder feeds by name (stoat#217): where a local pack is written and read. Configuration, not an
    /// observation; empty when none is configured, and then no publish node is a local pack.</summary>
    public IReadOnlyDictionary<string, string> FolderFeeds { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why the GitHub sweep cannot see GitHub (stoat#168): no token, or a spent rate limit; null when it can.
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

    /// <summary>The repository this node belongs to (stoat#210), spelled as its <see cref="PlanStatusView.Repositories"/> pill is, because the pills are
    /// counted from this. Null is the plan-level pill: slices, gates, and publishes no single repository claims. Never worked out from <see cref="Ref"/>.</summary>
    public string? Repository { get; init; }

    /// <summary>What a person owes on this node (stoat#210), from <see cref="Plans.NodeNeeds"/>: the same answer as <see cref="PlanStatusView.Needs"/>, with
    /// nothing cut off. What a filter reads. <c>merge</c> is an open PR under <c>manual-review</c>, never the policy.</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>How many nodes, across every plan, transitively wait on this one — its LEVERAGE.
    /// The ready board sorts by it; "blocked on" is the not-done nodes with the most of it.</summary>
    public int Unblocks { get; init; }

    /// <summary>Which of five classes the card is in (stoat#233): <c>you</c> / <c>broken</c> / <c>held</c> / <c>moving</c> / <c>waiting</c>
    /// (<see cref="Plans.Stances"/>). Null when done, unless still <see cref="Landing"/> (stoat#261). <c>you</c> is exactly <see cref="Needs"/> being non-empty.</summary>
    public string? Stance { get; init; }

    /// <summary>The stance in a few words: "your go-ahead", "CI failing", "runner paused".</summary>
    public string? StanceWhy { get; init; }

    /// <summary>For a waiting card that is not ready, what it is ultimately waiting on (stoat#233), most urgent first, at most
    /// <see cref="Plans.NodeStances.MaxBlockers"/>: the frontier upstream, across plans.</summary>
    public IReadOnlyList<Plans.NodeBlocker>? BlockedBy { get; init; }

    /// <summary>How many root blockers there were before <see cref="BlockedBy"/> was cut.</summary>
    public int? BlockedByTotal { get; init; }

    /// <summary>On a card that needs a person, is broken or is held: how many not-done nodes, across every plan, wait on it (stoat#233).</summary>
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
    /// Every pull request on an issue or pr node, one each (stoat#130): an issue's closing PRs, open, merged and closed,
    /// in GitHub's order, or a pr node's own. Number, state, CI with the failing checks named, review decision and
    /// mergeability. The card's PR line, the "needs a human" strip and the plan runner's follow-up (stoat#129, #132) all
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
    /// because a session looked idle for a moment would be Stoat deciding something it observed.
    /// Marking is the whole intervention.
    /// </para>
    /// </summary>
    public string? ClaimHealth { get; init; }

    /// <summary>Why the claim is not healthy, in words — the tooltip on the badge.</summary>
    public string? ClaimHealthReason { get; init; }

    /// <summary>The Claude Code session behind the claim, when one was correlated. The key a
    /// launcher deep-links on.</summary>
    public string? ClaimSession { get; init; }

    /// <summary>What the holder asked a person and is waiting on (stoat#114), or null. Shown, and read by nothing that
    /// decides a status.</summary>
    public Claims.ClaimQuestion? Question { get; init; }

    /// <summary>Where <see cref="Question"/> is waiting (stoat#120): <c>lead</c>, with the plan's live lead, or
    /// <c>person</c>. A person can answer either.</summary>
    public string? QuestionRoute { get; init; }

    /// <summary>Where <see cref="Question"/> came from (stoat#230): <c>claim</c>, an agent parked in <c>ask_person</c>, or <c>runner</c>,
    /// the words an exited agent's attempt ended on, kept on the plan.</summary>
    public string? QuestionSource { get; init; }

    /// <summary>A runner question asked in the agreed form (stoat#115); false for an agent's closing words. Null for a claim's.</summary>
    public bool? QuestionAsked { get; init; }

    /// <summary>The node's question from an agent's final message while it is open or its answer not yet delivered (stoat#230):
    /// what a runner reads to resume the agent with the answer, or to carry it into the next attempt's prompt.</summary>
    public Plans.NodeQuestion? AgentQuestion { get; init; }

    /// <summary>Who made the node's latest claim, released or not, and the session it named (stoat#230): what a restarted runner
    /// rebuilds an agent's resume line from.</summary>
    public string? LastClaimAgent { get; init; }

    public string? LastClaimSession { get; init; }

    /// <summary>When the node's latest claim was taken (stoat#262): what a restarted runner dates the work of a PR its agent opened from.</summary>
    public DateTimeOffset? LastClaimAt { get; init; }

    /// <summary>The node's fix budgets (stoat#262): how many times the runner resumed its agent on its own PR, for its own fixes and for rebases
    /// another PR's merge caused, against what. The card's PR line says <c>rebase 1/5</c> or <c>fix 2/2</c>, and a restarted runner starts from it.
    /// Null for a node no agent was resumed on.</summary>
    public Claims.FixBudgetView? FixBudget { get; init; }

    /// <summary>A slice node's Event Modeling slice name (the id unless it says otherwise): what the Event Model tools'
    /// warnings (stoat#91) and the canvas join on. Null for every other kind.</summary>
    public string? Slice { get; init; }

    /// <summary>The resources a runner is holding this ready node back for (stoat#101): "waiting on postgres". Presentation
    /// over the runner's report; the derived status and readiness are unchanged.</summary>
    public IReadOnlyList<string>? WaitingOn { get; init; }

    /// <summary>This node's own merge turned its repository's default branch red (stoat#259): the merged PR whose merge commit is exactly
    /// where the sweep saw the branch turn, what fails there and since when (<see cref="GitHub.BaseBreaks"/>). The card's amber line, and
    /// the <c>fix-base</c> need while no fix node exists. Null once the branch is green, and for a red no node's merge began.</summary>
    public GitHub.BrokeBaseView? BrokeBase { get; init; }

    /// <summary>This node is a proposed fix for a red default branch (stoat#260, <see cref="Plans.BaseFixes"/>): which red, who proposed it,
    /// whether anyone else has touched it since, and whether the red is over. What a runner reads to withdraw only its own untouched one.</summary>
    public Plans.BaseFixView? BaseFix { get; init; }

    /// <summary>The dependencies that are not done, spelled as the plan spells them (stoat#227), or null when every one is. What a merge-on-green
    /// PR waits on: a node can have its PR open before an edge is added under it, and readiness says nothing about a node already past it.</summary>
    public IReadOnlyList<string>? Unmet { get; init; }

    /// <summary>Why a ready node the plan runner would launch is not being launched, or that it will be on the next poll
    /// (stoat#176): the runner is paused (by whom, when), every slot is in use, no runner is attached. Null for a node that
    /// is not ready, is claimed, or is of a kind the runner never launches. Presentation over the runner's state; the derived
    /// status and readiness are unchanged.</summary>
    public PlanRunners.NodeLaunch? Launch { get; init; }

    /// <summary>What every reported agent attempt on this node has cost (stoat#178), across claims and runs; null when none
    /// reported one. Asserted by the runner from the launcher's own result, and a floor: a killed attempt reports nothing.</summary>
    public double? SpentUsd { get; init; }

    /// <summary>The version a consume node's upstream has shipped and its pin has not caught up to (stoat#196). Null while it is still waiting on the publish.</summary>
    public string? BumpDue { get; init; }

    /// <summary>A version diamond on a consume node's pin (stoat#231): an upstream release in the plan needs this package at a higher version than this
    /// repository pins, so NuGet lifts it under the projects that take that release. A warning a person acts on, never a status change.</summary>
    public IReadOnlyList<string>? VersionSkew { get; init; }

    /// <summary>A publish node on a folder feed (stoat#217): the version the runner packs next, the feed, and the repository's way of
    /// packing. Null for a publish to a real feed.</summary>
    public NuGet.LocalPackView? Pack { get; init; }

    /// <summary>A real publish that a local pack rehearses (stoat#220): the rehearsal's id. A person publishes it, and then the replay moves
    /// the pins.</summary>
    public string? RehearsedBy { get; init; }

    /// <summary>A consume node's pin as the runner edits it (stoat#218): the package, the manifest, the branch, and where a rehearsed pin
    /// stands in the replay (stoat#220).</summary>
    public NuGet.ConsumePinView? Pin { get; init; }

    /// <summary>What the node's worker reported leaving out (stoat#200), or null.</summary>
    public Claims.ScopeReport? Partial { get; init; }

    /// <summary>An issue node that reads done while a PR closing it is still open (stoat#261): its status stays done, and its dependents read it
    /// as not done (readiness, <see cref="Unmet"/>, <see cref="BlockedBy"/>) until the PR merges or a person closes it. Null otherwise.</summary>
    public Plans.NodeLanding? Landing { get; init; }

    /// <summary>On a node a person owes a merge (stoat#267): its place in the plan's merge order, upstream first, and the upstream PRs still open that it
    /// should follow (<c>after #790 (weasel-tfm): this depends on it</c>). Null on every other node.</summary>
    public Plans.MergeOrderView? MergeOrder { get; init; }

    /// <summary>The person who accepted the node's partial work (stoat#200), while that acceptance stands; a person can send it back (stoat#229).</summary>
    public Plans.AgentApproval? PartialAccepted { get; init; }

    /// <summary>A person does this node (stoat#199): no agent is offered it or may claim it, and it is an action for them when ready.</summary>
    public bool ForPerson { get; init; }

    /// <summary>The person who marked this node of theirs done (stoat#199), and when.</summary>
    public Plans.AgentApproval? MarkedDone { get; init; }

    /// <summary>The skills this node's work uses (stoat#185), resolved from the node, its plan and its kind: what a session that takes
    /// the node is told to load. Null for none.</summary>
    public IReadOnlyList<string>? Skills { get; init; }

    /// <summary>What the node's latest attempt carried into its first call, in tokens (stoat#187): how <c>--lean</c> and the worker profile are measured.</summary>
    public int? FirstCallTokens { get; init; }

    /// <summary>What the node's attempts used, per model (stoat#183). Null until one reports it.</summary>
    public IReadOnlyList<Claims.ModelTokens>? Usage { get; init; }

    /// <summary>A review node's findings and the decisions on them (stoat#125): what the plan page shows a person to decide.</summary>
    public Reviews.ReviewRecord? Review { get; init; }

    /// <summary>A person's go-ahead for the agent loop to claim this node (stoat#68), or null.
    /// Only issue nodes take one, and the loop launches against none that lacks it.</summary>
    public Plans.AgentApproval? ApprovedForAgents { get; init; }

    /// <summary>A person could give this node its go-ahead now (stoat#127): an issue, bound, not done, not yet approved
    /// (<see cref="Plans.GoAhead.WhyNot"/>). What the plan page's "approve all" in a column picks.</summary>
    public bool Approvable { get; init; }

    /// <summary>A person asked for this node to run next (stoat#131): who and when, or null. The plan runner launches
    /// an expedited node ahead of every other. Null once the node is done.</summary>
    public Plans.AgentApproval? Expedited { get; init; }

    /// <summary>A person could expedite this node (stoat#131): a kind the plan runner launches, not done.</summary>
    public bool Expeditable { get; init; }

    /// <summary>The node uses <see cref="Claims.MachineResources.Heavy"/> (stoat#191): one heavy node at a time on the machine. The card's toggle (stoat#236).</summary>
    public bool Heavy { get; init; }

    /// <summary>The node keeps the machine to itself while it runs (stoat#221, <c>exclusive: machine</c>). The card's toggle (stoat#236).</summary>
    public bool Exclusive { get; init; }

    /// <summary>The node is kept for a cloud agent (stoat#140): a person's mark, or the plan's own <c>agent: cloud</c>.
    /// The plan runner never takes a local slot for it. Null once the node is done.</summary>
    public Plans.CloudMark? Cloud { get; init; }

    /// <summary>A person could mark this node for a cloud agent (stoat#140): a kind the plan runner launches, not done.</summary>
    public bool CloudMarkable { get; init; }

    /// <summary><c>cloud</c> when the claim's holder is a cloud agent (stoat#140), which no probe here can see: its
    /// health is its lease. Null for a local holder or no claim.</summary>
    public string? ClaimWhere { get; init; }

    /// <summary>Where a person watches the claim's holder: a cloud session's page (stoat#140), or null.</summary>
    public string? ClaimLink { get; init; }

    /// <summary>A person allowed this test-run gate to be decided by an agent's asserted result
    /// (stoat#98), or null. Without it an assertion is recorded and never moves the gate.</summary>
    public Plans.AgentApproval? AssertionsAllowed { get; init; }

    /// <summary>The latest note a person left on this node (stoat#119): their word, shown, and read by nothing that
    /// decides a status.</summary>
    public Plans.PlanNote? PersonNote { get; init; }

    /// <summary>What decided a test-run gate's status: <c>run</c> (a Bobcat run under its tag),
    /// <c>exec</c> (<c>stoat gate exec</c>), or <c>asserted</c> (an agent's word, allowed by a
    /// person). Null for every other kind, and for a gate nothing has spoken for yet.</summary>
    public string? Evidence { get; init; }

    /// <summary>A test-run gate's declared steps and where each stands (stoat#99); null when it declares none.</summary>
    public IReadOnlyList<Gates.GateStepView>? Steps { get; init; }

    /// <summary>The repository's own gates on this work (stoat#189), for an issue or pr node in a repository that declares any with a role.</summary>
    public IReadOnlyList<Gates.LocalGateView>? LocalGates { get; init; }

    /// <summary>Set on an issue or pr node whose repository has CI off on purpose (stoat#224): nothing waits for checks, and the runner merges
    /// an agent's PR as soon as it is mergeable.</summary>
    public Repositories.CiOffView? CiOff { get; init; }

    /// <summary>The Bobcat runs that decided a gate with no steps when its suite was a Bobcat <c>Gate</c> (stoat#182): one per
    /// unit, the same cards a step's units get.</summary>
    public IReadOnlyList<Gates.GateUnitView>? Units { get; init; }

    /// <summary>The one clean commit a done test-run gate's <c>stoat gate exec</c> evidence passed on
    /// (<see cref="Gates.GateVerdict.ProvenAt"/>, stoat#111); null otherwise, and always null for a gate a
    /// Bobcat run decided. The runner compares it with the node branch's tip.</summary>
    public string? ProvenAt { get; init; }

    /// <summary>What a done test-run gate proved (stoat#228): the commit its runs passed on, whether the tree was dirty, and how far
    /// its release branch has moved past it, as a connected runner measured. Null for a gate whose runs name no single commit.</summary>
    public Gates.GateProofView? Proof { get; init; }

    /// <summary>Why a test-run gate's pass is <c>stale</c> though it passed (stoat#256): <c>dirty</c> (the tree had uncommitted changes),
    /// <c>behind</c> (its release branch has moved past the commit while a dependent still waits on it), or both, comma-joined. A person
    /// may accept it as it stands (<see cref="StalePassAccepted"/>); null for every other gate.</summary>
    public string? StalePass { get; init; }

    /// <summary>Who accepted the gate's stale pass as it stands (stoat#256), while that pass is still its newest; null otherwise.</summary>
    public Plans.AgentApproval? StalePassAccepted { get; init; }

    /// <summary>How far the gate's running Bobcat run has got (stoat#99), live; null unless one is in flight.</summary>
    public Gates.LiveRunProgress? Progress { get; init; }

    /// <summary>What kind of red a failed test-run gate with no steps is (stoat#269), as a step says it (<see cref="Gates.GateStepView.Failure"/>):
    /// <c>build</c>, <c>tests</c>, <c>timeout</c>, <c>mismatch</c> or <c>abandoned</c>. ⚠️ Description only; a gate with steps says it per step.</summary>
    public string? Failure { get; init; }

    /// <summary>How many tests a failed gate with no steps failed, for <c>tests ✕ 12</c> (stoat#269).</summary>
    public int? FailedTests { get; init; }

    /// <summary>Which tests a failed gate with no steps failed (stoat#269), at most five on a card, from the run receiver's memory: never stored.</summary>
    public IReadOnlyList<Gates.FailingTestView>? Failing { get; init; }

    /// <summary>An issue or pr node's merge policy, <c>manual-review</c> or <c>merge-on-green</c>;
    /// null on every other kind. A manual-review PR that is open is a person's ready work — the
    /// ready board's "needs a human" strip (stoat#66) reads it.</summary>
    public string? Merge { get; init; }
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
    /// When the plan last moved (stoat#71): the latest of its last edit, a claim event on one of
    /// its nodes (a release included), and its nodes' own <see cref="NodeStatusView.ObservedAt"/>.
    /// Every one of those is about that node alone — a gate's is its correlated run, a slice's its
    /// own specs' freshest verdict — so a suite run for someone else's tag moves nothing here.
    /// What orders the plans list.
    /// </summary>
    public DateTimeOffset? LastActivityAt { get; init; }

    /// <summary>
    /// The repositories this plan touches, as <c>done/total</c> per repository (stoat#70), attributed
    /// by <see cref="RepositoryAttribution"/> — the same rule the repository lanes count through. The
    /// pill with a null <see cref="RepositoryPillView.Repository"/> is the plan-level one: slices,
    /// gates, and publishes no single repository claims.
    /// </summary>
    public IReadOnlyList<RepositoryPillView> Repositories { get; init; } = [];

    /// <summary>
    /// An agent is actually working this plan right now: one of its nodes is claimed by a session
    /// the roster sees running (<see cref="Sessions.ClaimHealth.Held"/>). A stalled or orphaned
    /// claim is NOT live — it is a claim nobody is working, and spinning for it would say the
    /// opposite of the truth.
    /// </summary>
    public bool Live { get; init; }

    /// <summary>The agent session leading the plan's run, and whether the probe sees it alive (stoat#120), or null.</summary>
    public Leads.PlanLeadView? Lead { get; init; }

    /// <summary>The plan's runner (stoat#176): <c>none</c> registered, or its state, who paused it and when, its parallelism
    /// and the slots in use. What a supervising agent reads before it waits on a launch.</summary>
    public PlanRunners.PlanRunnerSummary Runner { get; init; } = PlanRunners.PlanRunnerSummary.None;

    /// <summary>The session limits that apply to this plan (stoat#197): the machine's, and each of its repositories'.</summary>
    public IReadOnlyList<Claims.SessionLimitView> Limits { get; init; } = [];

    /// <summary>The machine kept for an exclusive node (stoat#221), in whichever plan it is: the same on every plan, since it holds them all.</summary>
    public Claims.MachineReservationView? Reservation { get; init; }

    /// <summary>The resources the whole machine shares (stoat#191), each with its capacity and who holds it: the same on every plan, since they hold
    /// across plans. Null when no active plan uses one.</summary>
    public IReadOnlyList<Claims.MachineResourceView>? MachineResources { get; init; }

    /// <summary>A person lets this plan's runners create the issue for an approved unbound node (stoat#193).</summary>
    public bool RealizeIssues { get; init; }

    /// <summary>What the plan needs from a person, grouped by action (stoat#196), or null when it needs nothing.</summary>
    public Plans.PlanNeedsView? Needs { get; init; }

    /// <summary>One row per repository the plan touches, with or without a runner (stoat#198): what <see cref="Runner"/> cannot say on a plan
    /// that has several.</summary>
    public IReadOnlyList<PlanRunners.PlanRunnerRow> Runners { get; init; } = [];

    /// <summary>Every repository the plan's cards name, upstream first (stoat#240): the order of <see cref="Runners"/> and of the plan page's bands.</summary>
    public IReadOnlyList<string> RepositoryOrder { get; init; } = [];

    /// <summary>Why Stoat cannot read GitHub right now (stoat#151, #168): no token, a spent rate limit and when it resets,
    /// or a sweep failing and since when. Only on a plan with issue, pr or consume nodes, whose states are then what
    /// Stoat last saw. Null when the sweep is healthy.</summary>
    public string? GitHubProblem { get; init; }

    /// <summary>What the plan's agents have cost so far (stoat#178): the sum of its nodes' <see cref="NodeStatusView.SpentUsd"/>.
    /// Null when no attempt reported a cost.</summary>
    public double? SpentUsd { get; init; }

    /// <summary>The plan's agent cap and what is using it (stoat#181), or null for none.</summary>
    public Plans.AgentCapView? AgentCap { get; init; }

    /// <summary>What the plan's attempts used, per model (stoat#183): the sum of its nodes' <see cref="NodeStatusView.Usage"/>.</summary>
    public IReadOnlyList<Claims.ModelTokens>? Usage { get; init; }

    /// <summary>How many attempts that total is over (stoat#178).</summary>
    public int CostedAttempts { get; init; }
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
/// (<see cref="NodeStatusView.Landing"/>, stoat#261) is not done for this.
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

        // Gates their release branch has moved past that nothing waits on any more (stoat#256): read before the walk, since a gate is
        // derived before its dependents.
        var settled = settledGates(ordered, dependents, stores);

        var views = new Dictionary<string, NodeStatusView>();
        var repositoryOf = plans.ToDictionary(x => x.Slug, x => RepositoryAttribution.ForPlan(x.Document!, stores.Repositories));
        var doneKeys = new HashSet<string>();
        // Publish nodes that reached done, with the version that satisfied them — the
        // comparison target for downstream consume nodes, keyed globally.
        var published = new Dictionary<string, (string Package, PackageVersion Version)>();

        // Every real release a plan has shipped, read before the walk (stoat#231): a consume is behind a newer publish of its package in its plan or
        // a plan it borrows from even when that publish is not upstream of it, so dependency order cannot be what decides which ones it has seen.
        var shipped = entries
            .Where(x => x.Node is { Kind: PlanNodeKind.Publish, Rehearses: null })
            .Select(x => (x.Plan.Slug, x.Node.Package, Version: realShipped(x.Plan.Slug, x.Node, stores)))
            .Where(x => x.Version is not null && !LocalPacks.IsLocal(x.Version.Text))
            .ToList();
        // Every brief carrying a base-red marker (stoat#259): a fix node for a red default branch, wherever it is.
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
                plan.Document.PinBranchFor(node), plan.Document, newest, settled);
            view = withBumpPr(node, view, plan.Document, stores);
            view = withLinkedPrs(node, view, plan.Document, stores);
            if (node.Repo is { } brokeRepo && view.Prs is { Count: > 0 } && GitHub.BaseBreaks.Of(view, brokeRepo, fixBriefs) is { } broke)
                view = view with { BrokeBase = broke };
            if (plan.Document.BaseFixes.GetValueOrDefault(node.Id) is { } proposal)
                view = view with { BaseFix = Plans.BaseFixes.View(proposal, stores.CheckCounts.BaseFor(proposal.Repo)) };

            // A person's word that a node of theirs is done (stoat#199). Only a person's node can carry one, and it wins over
            // whatever else the node would say, which is the whole point of marking it.
            if (plan.Document.MarkedDone.GetValueOrDefault(node.Id) is { } marked && Plans.PersonNode.Is(node))
                view = view with { Status = "done", Detail = $"marked done by {marked.By}", ObservedAt = marked.At, MarkedDone = marked };

            // A worker said it left work out (stoat#200). A green PR can close an issue whatever it delivered, and a missing thing breaks no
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
                        // A cloud agent (stoat#140) is unlinked by construction: no probe here can see it, so its lease is
                        // the only sign of life, and saying so beats an unexplained "unlinked".
                        claim.Where == AgentPlacement.Cloud ? $"a cloud agent: nothing on this machine can see it, so its lease (until {claim.ExpiresAt:u}) is its sign of life" : null);

                view = view with
                {
                    ClaimedBy = claim.Agent,
                    Note = claim.Note,
                    ClaimHealth = health,
                    ClaimHealthReason = reason,
                    ClaimSession = linked?.Session.SessionId,
                    ClaimWhere = claim.Where,
                    ClaimLink = claim.Link,
                    Question = claim.Questions.LastOrDefault(x => x.Open)
                };
                if (view.Question is { } question)
                {
                    view = view with { QuestionRoute = Leads.QuestionRouting.RouteFor(question, plan.Document.Lead, stores.Sessions) };
                }
                if (node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && view.Status == "open")
                {
                    view = view with { Status = "claimed" };
                }
            }

            if (view.Question is not null) view = view with { QuestionSource = "claim" };

            // An exited agent's words for a person (stoat#230), kept on the plan so a runner restart loses nothing. A question an
            // agent is parked on in ask_person is the live one and comes first.
            var latestClaim = stores.Claims.Latest(plan.Slug, node.Id);
            var agentQuestion = plan.Document.Questions.GetValueOrDefault(node.Id);
            if (view.Question is null && Plans.NodeQuestions.Showing(agentQuestion, latestClaim) is { } showing)
            {
                var question = showing.ToClaimQuestion();
                view = view with
                {
                    Question = question, QuestionSource = "runner", QuestionAsked = showing.Asked,
                    QuestionRoute = Leads.QuestionRouting.RouteFor(question, plan.Document.Lead, stores.Sessions)
                };
            }
            view = view with
            {
                AgentQuestion = agentQuestion is { Closed: false } ? agentQuestion : null,
                LastClaimAgent = latestClaim?.Agent,
                LastClaimSession = latestClaim?.Session,
                LastClaimAt = latestClaim?.ClaimedAt,
                FixBudget = Claims.FixBudgetView.Of(latestClaim?.FixAttempts)
            };

            if (node.Kind == PlanNodeKind.Slice) view = view with { Slice = node.Slice ?? node.Id };

            // A resolved review whose accepted fix nodes are not all done is still fixing (stoat#125). Only its fixes: like
            // any node, its own done does not wait on whatever it started from.
            if (node.Kind == PlanNodeKind.Review && view.Status == "done"
                && stores.Reviews.For(plan.Slug, node.Id)?.FixNodes.Where(x => !doneKeys.Contains(PlanRefs.Qualify(plan.Slug, x))).ToList() is { Count: > 0 } fixing)
            {
                view = view with { Status = "fixing", Detail = $"{view.Detail}; waiting on {string.Join(", ", fixing)}" };
            }

            // A red gate's worker diagnosed it into findings (stoat#270): while one waits on a person the gate reads `findings`, not
            // ready, so no runner relaunches it into the same red. An accepted one is a fix node the gate depends on, so the dependency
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

            // Landing (stoat#261): a done issue whose closing PR is still open is done on its card and not done for its dependents, so none of
            // them starts from a branch without that PR's work. Its own status is untouched.
            view = view with { Landing = Plans.Landing.Of(view) };
            if (Plans.Landing.Done(view)) doneKeys.Add(entry.Key);

            // "missing" is excluded (an agent can't work a reference that points at nothing —
            // fixing the plan is the action) and so is "running" (the suite is already in
            // flight; dispatching another run is not the move).
            // A review with findings waits on a person, and one that is fixing waits on its fix nodes: neither is ready work.
            // An asked question holds the node until it is answered or dismissed (stoat#230), like partial work: not ready, not done.
            var ready = view.Status is not ("done" or "missing" or "running" or "findings" or "fixing" or "partial")
                        && entry.Deps.All(doneKeys.Contains)
                        && !Plans.NodeQuestions.Holds(agentQuestion);

            var reach = transitiveDependents(entry.Key, dependents);
            // The go-ahead and the expedite are stamped HERE and nowhere else (stoat#127): every read of a node —
            // plan_status, next_ready_nodes, /api/plans/ready, the runner, the page — reads these fields.
            view = view with
            {
                ApprovedForAgents = Plans.GoAhead.Of(plan.Document!, node.Id),
                Expedited = Plans.Expedite.Of(plan.Document!, node.Id, view.Status),
                Cloud = Plans.CloudAgent.Of(plan.Document!, node, view.Status),
            };
            var ciOff = node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && repositoryOf[plan.Slug][node.Id] is { } ciRepository
                ? Repositories.CiOffView.Of(stores.Repositories.Find(ciRepository))
                : null;
            var stamped = view with
            {
                Approvable = Plans.GoAhead.WhyNot(node, view, plan.Document!.RealizeIssues) is null,
                Expeditable = Plans.Expedite.Takes(node.Kind) && view.Status != "done",
                Heavy = node.Uses.Contains(Claims.MachineResources.Heavy),
                Exclusive = node.Exclusive == ExclusiveScope.Machine,
                CloudMarkable = Plans.CloudAgent.Takes(node.Kind) && view.Status != "done",
                AssertionsAllowed = plan.Document!.AssertionsAllowed.GetValueOrDefault(node.Id),
                PersonNote = plan.Document!.Notes.LastOrDefault(x => x.NodeId == node.Id),
                WaitingOn = ready ? stores.ResourceWaits.For(plan.Slug, node.Id) : null,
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
                // A conflict resolution under CI off waits for the commit gate on its head (stoat#268); with CI on this changes nothing.
                Prs = ciOff is null ? view.Prs
                    : view.Prs?.Select(pr => pr.WithResolutionTested(ciOff, head => Gates.LocalGates.PassedOn(ciOff.Gate, stores.Gates.For(plan.Slug, node.Id), head))).ToList(),
                Skills = Runner.WorkerSkills.For(node, plan.Document!.Skills) is { Count: > 0 } skills ? skills : null,
                ForPerson = Plans.PersonNode.Is(node),
                Unblocks = reach.Count,
                UnblocksPlans = reach.Select(k => byKey[k].Plan.Slug).Where(s => s != plan.Slug).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray()
            };
            // Read last, over everything stamped above: the claim, the go-ahead, the cloud mark and the resource waits (stoat#176).
            var attempts = stores.Claims.Latest(plan.Slug, node.Id);
            var spent = attempts is { CostedAttempts: > 0 } costed ? costed.SpentUsd : (double?)null;
            var launched = stamped with
            {
                Launch = PlanRunners.RunnerLaunch.For(plan.Slug, node, stamped, stores.PlanRunners.For(plan.Slug, node.Repo)),
                SpentUsd = spent,
                Usage = attempts?.Usage is { Count: > 0 } usage ? usage : null,
                FirstCallTokens = attempts?.FirstCallTokens
            };
            // After the launch, which a go-ahead is read from. Here rather than in the plan loop below so a borrowed node carries it too, and that loop's
            // rewrites of a launch (the cap, a session limit) only ever touch one that was free to go, so they can never change a need (stoat#210).
            views[entry.Key] = launched with { Needs = Plans.PlanNeeds.Of(launched, plan.Document!.RealizeIssues) };
        }

        foreach (var plan in plans) versionSkew(plan, views, stores);

        var limits = limitViews(plans, views, stores);
        var reservation = Claims.MachineReservation.For(plans, views, stores.Gates);
        var machineResources = Claims.MachineResources.For(plans, views, stores.Claims, stores.Gates);

        // Every plan's own nodes with what this loop stamps (the cap, local gates, a session limit, a reservation), before the stances read them.
        var stampedPlans = new List<(RegisteredPlan Plan, NodeStatusView[] Own, Plans.AgentCapView? AgentCap)>();
        foreach (var plan in plans)
        {
            var document = plan.Document!;

            // Present in document order — dependency order is a computation detail, and the
            // document's order is the author's narrative.
            var own = document.Nodes.Select(n => views[PlanRefs.Qualify(plan.Slug, n.Id)]).ToArray();

            // Stamped here because it needs every node's claim. It outranks a free runner slot, and says who is in the way (stoat#181).
            var agentCap = Plans.AgentCap.Of(document.AgentCap, own);
            if (agentCap is { Full: true })
            {
                var refusal = new Claims.ClaimCapRefusal(agentCap.Cap, agentCap.Holders);
                own = own.Select(x => x.Launch is { Reason: PlanRunners.LaunchReasons.Next or PlanRunners.LaunchReasons.Slot }
                    ? x with { Launch = new PlanRunners.NodeLaunch(PlanRunners.LaunchReasons.AgentCap, $"ready, and {refusal.Reason}") }
                    : x).ToArray();
            }

            // The repository's own gates on this node's work (stoat#189): against the open PR's head, once per load.
            // A landing node's PR is still open (stoat#261), and merge-on-green may read a stand-in gate on it.
            own = own.Select(x => document.FindNode(x.Id) is { } node && Gates.LocalGates.Applies(node.Kind) && (x.Status != "done" || x.Landing is not null)
                ? x with
                {
                    LocalGates = Gates.LocalGates.For(plan.Slug, node.Id, ownerOf(node, stores.Repositories) is { } owner ? stores.Repositories.Find(owner) : null,
                        stores.Gates.For(plan.Slug, node.Id), x.Prs?.FirstOrDefault(pr => pr.IsOpen)?.HeadSha, stores.Gates.AsOf, stores.Runs, stores.LiveRuns.For)
                }
                : x).ToArray();

            // Stamped like the cap, needing every plan's claims. It outranks a free runner slot, and says who set it (stoat#197).
            own = own.Select(x => x.Launch is { Reason: PlanRunners.LaunchReasons.Next or PlanRunners.LaunchReasons.Slot or PlanRunners.LaunchReasons.AgentCap }
                    && limits.FirstOrDefault(l => l.Full && LimitApplies(l, ownerOf(document.FindNode(x.Id), stores.Repositories))) is { } full
                ? x with { Launch = new PlanRunners.NodeLaunch(PlanRunners.LaunchReasons.SessionLimit, full.Sentence) }
                : x).ToArray();

            // A resource every plan on the machine shares (stoat#191): held by another plan's or repository's node, a running gate included.
            if (machineResources.Count > 0)
                own = own.Select(x => document.FindNode(x.Id) is { } node && Claims.MachineResources.UsedBy(document, node) is { Count: > 0 } used
                    ? Claims.MachineResources.Stamp(x, Claims.MachineResources.Blocking(machineResources, used, plan.Slug, node.Id), stores.Gates.AsOf)
                    : x).ToArray();

            // Last: an exclusive node holds every plan's launches, whatever else had room for them (stoat#221).
            if (reservation is not null) own = own.Select(x => Claims.MachineReservation.Stamp(x, plan.Slug, reservation)).ToArray();

            stampedPlans.Add((plan, own, agentCap));
        }

        // Last, over everything above (stoat#233): each card's class, what a stopping node holds, and a waiting card's root blockers, across plans.
        var finals = new Dictionary<string, NodeStatusView>(views);
        foreach (var (plan, own, _) in stampedPlans)
        {
            foreach (var node in own) finals[PlanRefs.Qualify(plan.Slug, node.Id)] = node;
        }

        var calloutsByKey = plans
            .SelectMany(plan => stores.PlanRunners.All(plan.Slug).Where(r => r.Connected).SelectMany(r => r.Callouts)
                .Where(c => c.Node is not null)
                .Select(c => (Key: PlanRefs.Qualify(plan.Slug, c.Node!), c.Kind)))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(x => x.Kind).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var depsByKey = entries.ToDictionary(x => x.Key, x => x.Deps);
        finals = Plans.NodeStances.Stamp(finals, depsByKey, dependents, calloutsByKey, stores.GitHubProblem is not null);

        NodeStatusView[] borrowedOf(PlanDocument document) => document.Nodes
            .SelectMany(n => n.DependsOn)
            .Where(PlanRefs.IsQualified)
            .Distinct()
            .Select(key => finals.GetValueOrDefault(key))
            .Where(v => v is not null)
            .Select(v => v!)
            .ToArray();

        // The order a plan's merges should land in (stoat#267), upstream first, over the stances (it reads Holds) and each plan's repository order.
        var repositoryOrders = stampedPlans.ToDictionary(x => x.Plan.Slug, x => PlanRunners.PlanRunnerRows.Order(
            x.Own.Select(o => finals[PlanRefs.Qualify(x.Plan.Slug, o.Id)]).ToArray(), borrowedOf(x.Plan.Document!), x.Plan.Slug, stores.Repositories));
        finals = Plans.MergeOrder.Stamp(finals, depsByKey, stampedPlans
            .Select(x => (x.Plan.Slug, (IReadOnlyList<string>)x.Own.Select(o => PlanRefs.Qualify(x.Plan.Slug, o.Id)).ToArray(), repositoryOrders[x.Plan.Slug]))
            .ToList());

        var result = new Dictionary<string, PlanStatusView>();
        foreach (var (plan, stampedOwn, agentCap) in stampedPlans)
        {
            var document = plan.Document!;
            var own = stampedOwn.Select(x => finals[PlanRefs.Qualify(plan.Slug, x.Id)]).ToArray();
            var borrowed = borrowedOf(document);

            var repositoryOrder = repositoryOrders[plan.Slug];
            var runnerRows = PlanRunners.PlanRunnerRows.For(document, own, stores.PlanRunners.All(plan.Slug), stores.Repositories, repositoryOrder);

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
                Live = own.Any(x => x.ClaimHealth == Sessions.ClaimHealth.Held),
                Lead = Leads.QuestionRouting.View(document.Lead, stores.Sessions),
                Runner = stores.PlanRunners.For(plan.Slug),
                Runners = runnerRows,
                RepositoryOrder = repositoryOrder,
                Needs = Plans.PlanNeeds.For(plan.Slug, own, runnerRows, document.RealizeIssues),
                RealizeIssues = document.RealizeIssues,
                Limits = limits.Where(x => x.Scope == Claims.SessionLimit.Machine || runnerRows.Any(r => string.Equals(r.Repository, x.Scope, StringComparison.OrdinalIgnoreCase))).ToList(),
                GitHubProblem = document.Nodes.Any(n => n.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest or PlanNodeKind.Consume)
                    ? stores.GitHubProblem
                    : null,
                SpentUsd = own.Any(x => x.SpentUsd is not null) ? Math.Round(own.Sum(x => x.SpentUsd ?? 0), 2) : null,
                Usage = own.Any(x => x.Usage is not null) ? Claims.ModelTokens.Sum(own.SelectMany(x => x.Usage ?? [])) : null,
                AgentCap = agentCap,
                Reservation = reservation,
                MachineResources = machineResources.Count > 0 ? machineResources : null,
                CostedAttempts = document.Nodes.Sum(n => stores.Claims.Latest(plan.Slug, n.Id)?.CostedAttempts ?? 0)
            };
        }

        return result;
    }

    /// <summary>The plan's version diamonds (stoat#231), stamped on the low pins after every node is derived, since a diamond needs every consume's pin.</summary>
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
            views[key] = view with { Needs = Plans.PlanNeeds.Of(view, document.RealizeIssues) };
        }
    }

    // Counted from the cards' own Repository, so a card and a pill cannot disagree (stoat#210).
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
                g.Any(node => node.ClaimHealth == Sessions.ClaimHealth.Held)))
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

    /// <summary>
    /// The gates whose pass a runner measured behind its release branch and that nothing waits on (stoat#256): no dependent, or every
    /// direct dependent done. Such a pass is said ("22 behind main") and never re-arms the gate, or every merge to main would verify every
    /// finished gate again for good. Only those gates' dependents are derived, ahead of the walk and on their own observations, which is
    /// all a done status needs; one that cannot be told done here (a consume reading a release the walk has not reached) keeps the
    /// gate stale, the refusing side. Empty, and nothing derived, while no gate is measured behind.
    /// </summary>
    private static HashSet<string> settledGates(IReadOnlyList<Entry> ordered, Dictionary<string, List<string>> dependents, ObservationStores stores)
    {
        var settled = new HashSet<string>(StringComparer.Ordinal);
        var behind = ordered
            .Where(x => x.Node.Kind == PlanNodeKind.TestRunGate && stores.GateProofs.For(x.Plan.Slug, x.Node.Id) is { Behind: > 0 })
            .ToList();
        if (behind.Count == 0) return settled;

        var byKey = ordered.ToDictionary(x => x.Key);
        var scratch = new Dictionary<string, (string Package, PackageVersion Version)>();
        foreach (var gate in behind)
        {
            if (dependents[gate.Key].All(key => byKey.TryGetValue(key, out var dependent) && doneWithout(dependent)))
                settled.Add(gate.Key);
        }

        return settled;

        bool doneWithout(Entry entry)
        {
            var document = entry.Plan.Document!;
            if (document.MarkedDone.ContainsKey(entry.Node.Id) && Plans.PersonNode.Is(entry.Node)) return true;
            if (entry.Node.Kind == PlanNodeKind.Issue && stores.Claims.Latest(entry.Plan.Slug, entry.Node.Id)?.Scope is { } scope)
                return document.PartialAccepted.GetValueOrDefault(entry.Node.Id) is { } accepted && accepted.At >= scope.At;

            return statusOf(entry.Plan.Slug, entry.Node, entry.Deps, stores, scratch, key => byKey.GetValueOrDefault(key)?.Node,
                document.AssertionsAllowed.ContainsKey(entry.Node.Id), document.ReverifyRequested.GetValueOrDefault(entry.Node.Id),
                document.PinBranchFor(entry.Node), document).Status == "done";
        }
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

    /// <summary>Does this session limit bind work in this repository? The machine's binds everything.</summary>
    public static bool LimitApplies(Claims.SessionLimitView limit, string? repository)
        => limit.Scope == Claims.SessionLimit.Machine || string.Equals(limit.Scope, repository, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Each limit with what is using it (stoat#197): live claims across every plan, an orphaned one not counting, the same rule as the agent cap. A node naming no
    /// repository counts against the checkout its claim was made from.
    /// </summary>
    private static IReadOnlyList<Claims.SessionLimitView> limitViews(IEnumerable<RegisteredPlan> plans, IReadOnlyDictionary<string, NodeStatusView> views, ObservationStores stores)
    {
        if (!stores.SessionLimits.Any) return [];

        var holding = plans
            .SelectMany(plan => plan.Document!.Nodes.Select(node => (Plan: plan.Slug, Node: node, View: views[PlanRefs.Qualify(plan.Slug, node.Id)])))
            .Where(x => x.View.ClaimedBy is not null && x.View.ClaimHealth != Sessions.ClaimHealth.Orphaned)
            .Select(x => ownerOf(x.Node, stores.Repositories) ?? stores.Claims.Find(x.Plan, x.Node.Id)?.Repository)
            .ToList();

        return stores.SessionLimits.All.Select(x => new Claims.SessionLimitView(x.Scope, x.Limit!.Value,
                x.Scope == Claims.SessionLimit.Machine ? holding.Count : holding.Count(h => string.Equals(h, x.Scope, StringComparison.OrdinalIgnoreCase)),
                x.Reason, x.By, x.At, x.Previous))
            .OrderBy(x => x.Scope != Claims.SessionLimit.Machine).ThenBy(x => x.Scope, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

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
        IReadOnlyList<PackageVersion>? shipped = null,
        IReadOnlySet<string>? settledGates = null)
    {
        return node.Kind switch
        {
            PlanNodeKind.Issue or PlanNodeKind.PullRequest => gitHubNode(node, stores.GitHub, stores.CheckCounts, stores.GitHubProblem),
            PlanNodeKind.Publish => publishNode(plan, node, stores, published, document),
            PlanNodeKind.Consume => consumeNode(node, resolvedDeps, stores.Pins, published, resolveNode, branch, stores.GitHubProblem, shipped)
                is var consumed && document is not null ? withPin(plan, node, consumed, resolvedDeps, resolveNode, stores, branch, document) : consumed,
            PlanNodeKind.TestRunGate => rearmed(plan, node, stores, reverifyAsked, document?.StalePassAccepted.GetValueOrDefault(node.Id),
                settledGates?.Contains(PlanRefs.Qualify(plan, node.Id)) == true,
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
    /// A consume node's pin-bump PR (stoat#226), observed by the sweep like a pr node's, so the card's PR line, merge-on-green and the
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
    /// An issue node's linked PRs (stoat#265), observed by the sweep like a pr node's and added to the ones GitHub's closing keywords found, so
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

    /// <summary>The node's pull requests as one shape (stoat#130). A missing reference has none.</summary>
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
    {
        static int rank(string checks) => checks switch
        {
            "failure" or "error" => 0,
            "pending" or "expected" => 1,
            _ => 2
        };

        return closingPrs
            .Where(x => x.State == "open" && x.Checks is not null)
            .OrderBy(x => rank(x.Checks!))
            .FirstOrDefault();
    }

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
    /// A rehearsal is done when the folder feed has a pack of the release its real publish is for (stoat#220): any <c>-local.N</c> of it,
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

    /// <summary>What the runner packs for a publish node on a folder feed (stoat#217), or null for a real feed.</summary>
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
    /// <param name="branch">The branch the node's pin is read from (stoat#156), null for the remote's default, and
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
        // feed is on a publish node (stoat#12) — not "pinned nothing", which would wait for ever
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

        // The newest real release of the package in the plan wins over the one this node is linked to (stoat#231): Polecat took JasperFx 2.100.1
        // mid-train and a Wolverine card linked to the 2.100.0 publish read done. Within the linked release's major only, so a 2.x consumer is never
        // told to take the 3.0 train, and never for a node a rehearsal feeds: its local pack is the replay's to move (stoat#220).
        var linked = targets.Max()!;
        var target = targets.Any(x => LocalPacks.IsLocal(x.Text))
            ? linked
            : (shipped ?? []).Where(x => x.Major == linked.Major && x.CompareTo(linked) > 0).Append(linked).Max()!;

        return pinned is not null && pinned.CompareTo(target) >= 0
            ? bare(node, "done", @ref, $"pinned {pinned}{pin.Where} (published {target})", pin.ObservedAt)
            // Said as the action it is (stoat#196): nothing will happen by itself, and "waiting for 2.97.0" read as a healthy wait for a thing that had shipped.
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

        // An Acceptance spec not yet passing (bobcat#545, stoat#133) is not a failure, and it does not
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
    /// A gate's status from the strongest evidence that speaks for it (stoat#98): a Bobcat run under
    /// its tag, then <c>stoat gate exec</c>, then an agent's assertion where a person allowed one.
    /// The newest answer at the strongest level wins, and a weaker level is heard only when no
    /// stronger one has spoken — a green exec run never outvotes a red Bobcat run.
    /// </summary>
    /// <summary>
    /// A done gate made <c>stale</c>, and so ready again, when what it verified is no longer what there is (stoat#124):
    /// a person asked for it to be verified again after its last pass, or it re-verifies on branch change and its
    /// runner sees the integration branch's tree is not the one it passed on. The evidence stands; only its reach ends.
    /// </summary>
    /// <param name="accepted">A person's acceptance of a stale pass as it stands (stoat#256): it counts for a pass from before it.</param>
    /// <param name="settled">Nothing waits on the gate any more (every dependent is done, or it has none), so its release branch moving
    /// past it is said and never re-arms it: a pass behind main would otherwise go stale, and be verified again, on every merge for good.</param>
    private static NodeStatusView rearmed(string plan, PlanNode node, ObservationStores stores, Plans.AgentApproval? asked,
        Plans.AgentApproval? accepted, bool settled, NodeStatusView gate)
    {
        if (gate.Status != "done") return gate;

        // How far the release branch has moved past what it proved (stoat#228): said, so a stale proof is never a bare ✓.
        if (gate.Proof is { } proof && stores.GateProofs.For(plan, node.Id) is { } measured
            && string.Equals(measured.Commit, proof.Commit, StringComparison.OrdinalIgnoreCase))
        {
            gate = gate with
            {
                Proof = proof with { Branch = measured.Branch, Behind = measured.Behind },
                Detail = measured.Behind > 0
                    ? $"{gate.Detail} — {measured.Branch} has moved {measured.Behind} commit{(measured.Behind == 1 ? "" : "s")} past it"
                    : gate.Detail
            };
        }

        if (asked is not null && (gate.ObservedAt is not { } passed || passed <= asked.At))
            return gate with { Status = "stale", Detail = $"stale — {asked.By} asked for it to be verified again; its last pass is from before that" };

        if (node.Reverify == ReverifyPolicy.OnBranchChange && gate.ProvenAt is { } proven
            && stores.StaleGates.For(plan, node.Id) is { } stale && string.Equals(stale.ProvenAt, proven, StringComparison.OrdinalIgnoreCase))
        {
            return gate with { Status = "stale", Detail = $"stale — verified at {shortSha(proven)}, the branch is now at {shortSha(stale.Head)}" };
        }

        // A pass on a dirty tree, or behind the branch it releases from while something still waits on it, proves less than a ✓ says
        // (stoat#256, net11 gotcha 16): stale, and ready again, unless a person accepted that very pass as it stands.
        if (gate.Proof is { } proved && staleReasons(proved, settled) is { } why)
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
                StalePass = why,
                Detail = $"stale — {proved.Describe()}: {staleSentence(proved, settled)}; a person may accept it as it stands",
                // The steps it passed prove what the gate does not, so none of them reads passed to the worker the runner relaunches.
                Steps = gate.Steps?.Select(x => x.State == "passed" ? x with { State = "stale" } : x).ToList()
            };
        }

        return gate;
    }

    private static string? staleReasons(Gates.GateProofView proof, bool settled)
    {
        var reasons = new List<string>();
        if (proof.Dirty) reasons.Add("dirty");
        if (proof.Behind > 0 && !settled) reasons.Add("behind");
        return reasons.Count > 0 ? string.Join(",", reasons) : null;
    }

    private static string staleSentence(Gates.GateProofView proof, bool settled)
        => string.Join(", and ", new[]
        {
            proof.Dirty ? "it passed with uncommitted changes in the tree, which no commit carries" : null,
            proof.Behind > 0 && !settled ? $"{proof.Branch} has moved {proof.Behind} commit{(proof.Behind == 1 ? "" : "s")} past it" : null
        }.OfType<string>());

    private static string shortSha(string sha) => sha[..Math.Min(7, sha.Length)];

    /// <summary>
    /// A review node (stoat#125): waiting until its agent submits findings, then waiting on a PERSON for each one, then on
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

    // Unset, Bobcat publishes only to 5525, which is bobcat ui's: a tagged run started by hand never reaches Stoat (stoat#182).
    private const string MonitorHint = "BOBCAT_MONITOR_URL at this Stoat's receiver (5527 by default)";

    private static NodeStatusView gateNode(string plan, PlanNode node, ObservationStores stores, bool assertionsAllowed,
        Plans.AgentApproval? reverifyAsked = null)
    {
        var correlation = $"{plan}/{node.Id}";
        var runs = stores.Runs;

        var everything = stores.Gates.For(plan, node.Id);
        // After a re-verify request a step is decided only by runs that started after it (stoat#257): every step reads pending until
        // it is run again, and the older runs stay in the stream, the zoom's runs and the Activity as history. A gate with no steps
        // is held by the request in rearmed, as before.
        var since = node.Steps.Count > 0 ? reverifyAsked?.At : null;
        var evidence = since is { } at && everything is not null ? everything.Since(at) : everything;

        // A step's own Bobcat run (stoat#99, tagged {plan}/{node}/{step}) is step evidence beside its exec run;
        // the newer of the two decides the step (stoat#153, GateEvidence.resolve). A step that runs a Bobcat Gate
        // publishes one run per unit under {plan}/{node}/{step}/{project}.{framework} (stoat#167).
        var stepRuns = node.Steps.Count == 0 || runs is not { Observed: true, Error: null }
            ? null
            : node.Steps
                .Select(x => (x.Id, Runs: since is { } after
                    ? runs.LatestUnder(RunTag.ForStep(plan, node.Id, x.Id)).Where(r => r.Run.StartedAt >= after).ToList()
                    : runs.LatestUnder(RunTag.ForStep(plan, node.Id, x.Id))))
                .Where(x => x.Runs.Count > 0)
                .ToDictionary(x => x.Id, x => x.Runs);
        // Each step carries its re-run command, and a step whose Bobcat run is in flight carries that run's live
        // count (stoat#157): the zoom view's bar, from the same memory the whole-gate bar reads.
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
            var (wrappedAt, wrappedProof) = run is { Finished: true, ExitCode: 0 } && evidence is not null ? evidence.WrappingProof(run) : (null, null);
            var gate = bobcatGate(node, correlation, run, live) with
            {
                RunId = run.RunId, Evidence = "run", Steps = steps, Progress = live, ProvenAt = wrappedAt, Proof = wrappedProof
            };
            // What kind of red it is (stoat#269), read after the status and never into it.
            return gate.Status == "failed" ? withFailure(gate, (evidence ?? new Gates.GateEvidence()).FailureOf(run, stores.FailingTests)) : gate;
        }

        // No run under the exact tag, and the suite may be a Bobcat Gate, which tags each unit {plan}/{node}/{unit} (stoat#182).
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

        // With steps declared, the steps are the verdict (stoat#153). A run under the gate's own tag names no
        // step, so it is said on the detail, where a person can see it and re-tag the next one, and decides
        // nothing: one stray un-suffixed run used to turn a gate of red or unrun steps green.
        var unassigned = run is not null ? $"; {unassignedRun(correlation, run)}" : "";

        // stoat gate exec is a second, independent observation: it answers even when Bobcat cannot,
        // because it never needed Bobcat to see the run.
        if (node.Steps.Count > 0)
        {
            var bySteps = (evidence ?? new Gates.GateEvidence()).ObservedSteps(node.Steps, stores.Gates.AsOf, stepRuns, out var source);

            // Re-verified (stoat#257): a gate that passed before the request and has not passed again since is stale, its steps
            // pending, until each is run again. It keeps what it proved before, which is what the runner re-arms it from.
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
            ? $"no step run observed — run each of its {node.Steps.Count} steps through `stoat gate exec {correlation} --step <id> -- <command>`, which sets the tag and the monitor, or launch each step's suite with BOBCAT_RUN_TAG={correlation}/<step> and {MonitorHint}"
            : $"no run observed — run it through `stoat gate exec {correlation} -- <command>`, which sets the tag and the monitor, or launch the suite with BOBCAT_RUN_TAG={correlation} and {MonitorHint}";
        return bare(node, "waiting", correlation, $"{how}{unassigned}{unheard}") with { Steps = steps };
    }

    /// <summary>A failed gate with no steps says what kind of red it is (stoat#269): laid on a status already decided, never read back.</summary>
    private static NodeStatusView withFailure(NodeStatusView gate, Gates.GateFailure? failure)
        => gate.Status == "failed" && failure is not null
            ? gate with { Failure = failure.Kind, FailedTests = failure.FailedTests, Failing = failure.Failing }
            : gate;

    /// <summary>What a gate's steps said before a re-verify request (stoat#257): every run, the request ignored.</summary>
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

    /// <summary>A Bobcat run under the gate's own tag on a gate that declares steps (stoat#153): named, so a person
    /// can see it, and never counted, since it says nothing about any one step.</summary>
    private static string unassignedRun(string correlation, Bobcat.BobcatRun run)
    {
        var outcome = run switch
        {
            { Orphaned: true } => "orphaned",
            { Finished: false } => "running",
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

            // The store keeps no count while a run is in flight (stoat#93); the live one comes from the
            // run console's memory when there is one in this process (stoat#99).
            { Finished: false } when live is not null => bare(node, "running", correlation,
                $"{run.Suite} running — {live.Done} of {(live.Total ?? run.TotalScenarios)?.ToString() ?? "?"} finished"
                + (live.Stalled > 0 ? $", {live.Stalled} stalled" : "")
                + (live.Longest is { Length: > 0 } longest ? $"; longest now: {longest}" : ""),
                run.StartedAt),

            { Finished: false } => bare(node, "running", correlation,
                $"{run.Suite} running"
                + (run.TotalScenarios is { } total ? $" — {total} scenarios" : ""),
                run.StartedAt),

            // Exit 0 is green, and that includes a run whose only non-passing scenarios are Acceptance specs
            // not yet passing (bobcat#545, stoat#133): that is the whole point of Acceptance. They are named,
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
    /// A consume node's pin as the runner edits it (stoat#218), and where a rehearsed pin stands in the replay (stoat#220): <c>local</c>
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

        // The replay is the runner's to do (stoat#220), so a due pin says so rather than asking a person to bump it.
        var detail = replay == "due" && view.Status != "done"
            ? $"{realVersion} is published: the runner moves this pin to it and pushes (pinned {pin?.Version ?? "nothing"}{pin?.Where})"
            // Another node moves it (stoat#226): say which, so the card reads as a wait on that node, not a bump nobody owns.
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
