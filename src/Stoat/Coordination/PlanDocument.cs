namespace Stoat.Coordination;

/// <summary>
/// A parsed plan document — the source of truth for one coordination DAG
/// (docs/agent-coordination-design.md). The YAML file is the wire contract; these records are
/// the monitor's read of it. GitHub remains the system of record for the artifacts the nodes
/// point at — a plan declares intent and dependency structure, never live status.
/// </summary>
public record PlanDocument
{
    /// <summary>Schema version. Only 1 exists.</summary>
    public required int Schema { get; init; }

    /// <summary>The plan's slug — its identity everywhere (streams, MCP tools, UI routes).</summary>
    public required string Plan { get; init; }

    public required string Title { get; init; }

    /// <summary>
    /// The anchoring GitHub issue ("org/repo#n") — the plan's human face for discussion and
    /// closure. Optional until the planning repo exists.
    /// </summary>
    public string? Anchor { get; init; }

    /// <summary>Repo aliases (alias → "org/name") so node bodies stay terse.</summary>
    public required IReadOnlyDictionary<string, string> Repos { get; init; }

    /// <summary>
    /// The branch a repository's pins are read from (stoat#156), by resolved "org/name": a release train
    /// moves its pins on a per-repo integration branch for weeks before main changes, and a consume node
    /// reading main would sit at "not yet" the whole time. Absent, the remote's default branch, as before.
    /// </summary>
    public IReadOnlyDictionary<string, string> RepoBranches { get; init; } = new Dictionary<string, string>();

    /// <summary>The branch a consume node's pin is read from; see <see cref="PinBranchFor"/>.</summary>
    public string? BranchFor(PlanNode node) => PinBranchFor(node).Name;

    /// <summary>
    /// Where a consume node's pin is read from (stoat#156), first that applies: the node's own
    /// <see cref="PlanNode.Branch"/>, its repository's branch in <c>repos:</c>, the plan's integration
    /// <see cref="Branch"/>, or null for the remote's default branch. The integration branch applies in every
    /// repository of the plan (decided 2026-10-22): one train uses the same branch name in each. It is
    /// <see cref="PinBranch.Implied"/>, so a repository where run-plan has not cut it yet reads its default
    /// branch and says so, where a branch somebody NAMED and that does not exist reads as not there.
    /// </summary>
    public PinBranch PinBranchFor(PlanNode node)
    {
        if (node.Branch is { } own) return new PinBranch(own, false);
        if (node.Repo is { } repo && RepoBranches.TryGetValue(repo, out var declared)) return new PinBranch(declared, false);
        return Branch is { } integration ? new PinBranch(integration, true) : new PinBranch(null, false);
    }

    /// <summary>The plan's colour on the board and the DAG (#rrggbb) — server-assigned, a plan
    /// property (see <see cref="PlanColors"/>).</summary>
    public string Color { get; init; } = "#64748b";

    /// <summary>The colour the AUTHOR wrote in the document, when they wrote one — null when
    /// <see cref="Color"/> is only the parser's fallback pick. Import honours this (stoat#20):
    /// a declared colour is the author's choice and is never silently remapped.</summary>
    public string? DeclaredColor { get; init; }

    /// <summary>The integration branch run-plan lands finished nodes on (stoat#100), or null for the
    /// plain shape: one worktree per agent and a merge command printed for a person.</summary>
    public string? Branch { get; init; }

    /// <summary>
    /// The infrastructure the plan's nodes share, by name, with how many nodes may hold each at once (stoat#101): a
    /// database two parallel agents would both reset. The runner leases a node's <see cref="PlanNode.Uses"/> all or
    /// nothing before launching it. Empty: nothing contends.
    /// </summary>
    public IReadOnlyDictionary<string, int> Resources { get; init; } = new Dictionary<string, int>();

    /// <summary>The declared <see cref="Resources"/> every plan on the machine shares (stoat#191, <c>scope: machine</c>): the server enforces them
    /// across plans, runners and repositories, a running gate included.</summary>
    public IReadOnlySet<string> MachineResources { get; init; } = new HashSet<string>();

    /// <summary>The model <c>run-plan</c> asks for on this plan's workers (stoat#178), over Stoat's documented default and under
    /// <c>--model</c> and a node's own <see cref="PlanNode.Model"/>. Null: the run's or the launcher's default.</summary>
    public string? Model { get; init; }

    /// <summary>The user skills a lean worker gets (stoat#178, <c>run-plan --lean</c>), by name under <c>~/.claude/skills</c>. Empty:
    /// only the skill the runner's own prompt names. Ignored without <c>--lean</c>, where every skill loads anyway.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>How many agents may hold claims at once (stoat#181), or null. A person's control: never part of an export.</summary>
    public int? AgentCap { get; init; }

    /// <summary>Nodes in document order. Every Repo value is already alias-resolved.</summary>
    public required IReadOnlyList<PlanNode> Nodes { get; init; }

    /// <summary>
    /// Nodes in dependency order (a node always follows everything it depends on). Computed
    /// during parsing — a document with a dependency cycle never parses.
    /// </summary>
    public required IReadOnlyList<PlanNode> InDependencyOrder { get; init; }

    /// <summary>
    /// The nodes a person has approved for the agent loop (stoat#68), by id. Not part of the
    /// document's YAML — neither the parser nor the exporter knows it — because it is a decision
    /// about the work rather than its structure. Empty for a document that was only parsed.
    /// </summary>
    /// <summary>People's notes on the plan and its nodes, oldest first (stoat#119). A person's word, never part of an
    /// export and never read by the status derivation except to show it.</summary>
    public IReadOnlyList<Plans.PlanNote> Notes { get; init; } = [];

    /// <summary>Each node's latest question from an agent's final message (stoat#230). Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.NodeQuestion> Questions { get; init; } = new Dictionary<string, Plans.NodeQuestion>();

    /// <summary>The agent session leading the plan's run (stoat#120), or null. Never part of an export.</summary>
    public Plans.PlanLead? Lead { get; init; }

    /// <summary>Gates a person asked to be verified again (stoat#124): a pass from before the request no longer
    /// counts. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> ReverifyRequested { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>Stale gate passes a person accepted as they stand (stoat#256): a pass on a dirty tree, or behind its release branch,
    /// counts as done while it is the gate's newest. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> StalePassAccepted { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>Gates a person allowed asserted results on (stoat#98). Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> AssertionsAllowed { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    public IReadOnlyDictionary<string, Plans.AgentApproval> AgentApprovals { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>Partial work a person accepted as enough (stoat#200), by node id. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> PartialAccepted { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>The pin-bump PR each consume node rides (stoat#226), by node id. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.BumpPr> BumpPrs { get; init; } = new Dictionary<string, Plans.BumpPr>();

    /// <summary>The PRs linked to each issue node (stoat#265), by node id: observed like a pr node's, never closing the node. Never part of an export.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Plans.LinkedPr>> LinkedPrs { get; init; } = new Dictionary<string, IReadOnlyList<Plans.LinkedPr>>();
    /// <summary>The fix nodes proposed for a red default branch (stoat#260), by node id. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.BaseFixProposal> BaseFixes { get; init; } = new Dictionary<string, Plans.BaseFixProposal>();

    /// <summary>A person lets the plan's runners create the issue for an approved unbound node (stoat#193). Never part of an export.</summary>
    public bool RealizeIssues { get; init; }

    /// <summary>A person's nodes they marked done (stoat#199), by node id. Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> MarkedDone { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>Nodes a person asked to run next (stoat#131). Never part of an export.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> Expedited { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    /// <summary>Nodes a person marked for a cloud agent (stoat#140). Never part of an export: the YAML says it with
    /// <see cref="PlanNode.Agent"/> instead.</summary>
    public IReadOnlyDictionary<string, Plans.AgentApproval> CloudMarks { get; init; } =
        new Dictionary<string, Plans.AgentApproval>();

    public PlanNode? FindNode(string id) => Nodes.FirstOrDefault(x => x.Id == id);
}

/// <summary>
/// Wire kinds: issue, pr, publish, consume, test-run-gate, slice. Publish/consume/upgrade steps are
/// first-class nodes precisely because they have no GitHub identity — the cross-repo release
/// train is the gap none of the surveyed prior art models.
/// </summary>
public enum PlanNodeKind
{
    Issue,
    PullRequest,
    Publish,
    Consume,
    TestRunGate,
    Slice,

    /// <summary>Work only a person does, with no repository or issue (stoat#199). Done when a person marks it done.</summary>
    Person,

    /// <summary>A review of the integration branch whose findings become fix nodes a person accepts (stoat#125).</summary>
    Review
}

/// <summary>Wire values: command, view, automation, translation, query — the four canonical Event
/// Modeling patterns plus the Critter Stack's Query (jasperfx#1003, JasperFx 2.85.0), matching
/// JasperFx's SlicePattern by name so a slice node and the Event Model descriptor it mirrors never
/// disagree on vocabulary.</summary>
/// <remarks>Members are appended, never reordered: a stored plan may carry the ordinal.</remarks>
public enum SlicePatternKind
{
    Command,
    View,
    Automation,
    Translation,

    /// <summary>A read with no state change — trigger, read of a read model, response. Wolverine
    /// derives every read-only GET chain as one, naming what it reads in ReadsFrom.</summary>
    Query
}

/// <summary>Wire values: fix, minor, major. Declared on publish nodes, consumed by whatever
/// executes the publish; the monitor reports declared bump vs. observed version as a fault
/// when they disagree, never silently reconciled.</summary>
public enum BumpKind
{
    Fix,
    Minor,
    Major
}

/// <summary>
/// Wire values: manual-review, merge-on-green. Merge-on-green is the plan runner's to act on: it
/// merges the PR once Stoat observes its CI green (<c>MergeOnGreen.Decide</c>). The server itself
/// never merges anything.
/// </summary>
public enum MergePolicy
{
    ManualReview,
    MergeOnGreen
}

public record PlanNode
{
    public required string Id { get; init; }
    public required PlanNodeKind Kind { get; init; }

    /// <summary>Defaults to the Id when the document gives none.</summary>
    public required string Title { get; init; }

    /// <summary>Resolved "org/name". Required for issue/pr/consume nodes, absent otherwise —
    /// a publish node's identity is package + feed, and a test-run-gate correlates by
    /// BOBCAT_RUN_TAG rather than by repository.</summary>
    public string? Repo { get; init; }

    /// <summary>
    /// Issue number, when the node is already bound to a real GitHub issue. A planned issue
    /// may be unbound — an agent materializes it later and reports the linkage. Status stays
    /// "unrealized" until then.
    /// </summary>
    public int? Issue { get; init; }

    /// <summary>PR number for pr nodes; like Issue, optional until the PR exists.</summary>
    public int? PullRequest { get; init; }

    /// <summary>Merge policy for issue/pr nodes. Defaults to manual review — an agent's work
    /// merging without a human in the loop is opt-in per node, never ambient.</summary>
    public MergePolicy? Merge { get; init; }

    /// <summary>Package id for publish/consume nodes.</summary>
    public string? Package { get; init; }

    /// <summary>
    /// Feed NAME for publish nodes, defaulting to "nuget.org". Names resolve to URLs and
    /// credentials in monitor configuration — a plan document never carries a secret.
    /// </summary>
    public string? Feed { get; init; }

    public BumpKind? Bump { get; init; }

    /// <summary>
    /// Optional exact version for publish nodes — when the author knows the target, say it,
    /// and the watcher looks for exactly that instead of deriving expectation from Bump plus
    /// the observed baseline.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>
    /// For a publish node on a local folder feed: the id of the publish node it rehearses (stoat#220), the same package on a
    /// real feed. That is the opt-in to the replay: the rehearsal packs <c>{base}-local.N</c> of the real publish's version, and
    /// once that version is on the real feed the runner moves every pin that took a rehearsal to it and pushes. Null: a local
    /// pack that stays local.
    /// </summary>
    public string? Rehearses { get; init; }

    /// <summary>
    /// For consume nodes: the branch this node's pin is read from (stoat#156), over the one its repository
    /// declares in the plan's <c>repos:</c>. Null defers to the repository's, then to the remote's default
    /// branch; <see cref="PlanDocument.BranchFor"/> resolves it.
    /// </summary>
    public string? Branch { get; init; }

    /// <summary>
    /// For consume nodes: the node of this plan that moves this pin (stoat#226), e.g. the release PR that bumps every pin. The runner then
    /// opens no pin-bump PR for it and the card names that node; nothing else changes, and the pin is still observed.
    /// </summary>
    public string? BumpedBy { get; init; }

    /// <summary>
    /// For consume nodes: the repo-relative file the downstream pin is read from (stoat#12). A
    /// <c>package.json</c> is read as npm dependencies; any other file as MSBuild XML (a csproj,
    /// a props file). Absent, the pin comes from Central Package Management's conventional
    /// <c>Directory.Packages.props</c> locations, exactly as before.
    /// </summary>
    public string? Manifest { get; init; }

    /// <summary>
    /// Event Modeling slice name for slice nodes — the descriptor merge key, by convention the
    /// command's short name. This is the identity the whole pipeline folds on: the declared
    /// model file, the Bobcat generator's slices, and this plan node all meet here.
    /// </summary>
    public string? Slice { get; init; }

    /// <summary>The slice's canonical Event Modeling pattern, for slice nodes.</summary>
    public SlicePatternKind? Pattern { get; init; }

    /// <summary>Domain / bounded context grouping for slice nodes, mirroring the model's.</summary>
    public string? Domain { get; init; }

    /// <summary>
    /// The specification identities bound to a slice node, each <c>{Feature}/{Scenario}</c> —
    /// exactly the string a Bobcat scenario's Uid carries and a SpecificationDescriptor's
    /// Identity holds. The node's gate: it is done when every one of these has been observed
    /// green, whatever run produced the evidence. Empty means nothing can ever prove the slice —
    /// the node derives as unrealized until specs are bound.
    /// </summary>
    public IReadOnlyList<string> Specs { get; init; } = [];

    /// <summary>
    /// A test-run gate's declared steps (stoat#99): what Stoat knows the gate consists of before
    /// anyone claims it. With steps declared, <c>stoat gate exec</c> evidence proves the gate only when
    /// EVERY step has a passing run (<c>--step id</c>); without, one run speaks for the gate as before.
    /// Empty for every other kind.
    /// </summary>
    public IReadOnlyList<GateStep> Steps { get; init; } = [];

    /// <summary>
    /// The plan author's instructions for this node, markdown, on any kind (stoat#123): carried into the
    /// runner's prompt under the node's title. A gate or a slice had no place for them, so authors filed
    /// GitHub issues only to hold a brief. It never changes derived status, and changing it is a
    /// <c>NodeChanged</c> like any other field: it clears the go-ahead, because a new brief is new work.
    /// </summary>
    public string? Brief { get; init; }

    /// <summary>
    /// A test-run gate that verifies the whole branch says so (stoat#124): <see cref="ReverifyPolicy.OnBranchChange"/>
    /// makes a done gate <c>stale</c>, and ready again, once the integration branch's tree is no longer the one it
    /// passed on. Null for everything else, and then nothing about the gate changes.
    /// </summary>
    public string? Reverify { get; init; }

    /// <summary>The plan's declared resources this node holds while an agent works it (stoat#101), sorted.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>
    /// Where the node's agent runs, when the author knows up front (stoat#140): <see cref="AgentPlacement.Cloud"/> for work
    /// that suits a cloud agent (long-running, self-contained, in another repository, or heavy enough to hog a local slot).
    /// Null: wherever the runner runs. A person can mark a node for the cloud too, without editing it
    /// (<see cref="PlanDocument.CloudMarks"/>).
    /// </summary>
    public string? Agent { get; init; }

    /// <summary>The model this node's worker asks for (stoat#178), over the run's <c>--model</c>, the plan's <c>model:</c> and
    /// Stoat's default: a hard node can ask for a bigger one. Only on the kinds the runner launches.</summary>
    public string? Model { get; init; }

    /// <summary><c>person</c> keeps a node for a person (stoat#199): no agent claims it, and it needs no go-ahead. See <see cref="Plans.PersonNode"/>.</summary>
    public string? Assignee { get; init; }

    /// <summary><see cref="ExclusiveScope.Machine"/> when the node must be the only work on the machine while it runs (stoat#221): once a
    /// runner would launch it, no other claim is taken anywhere, and it starts when every other claim and gate run has finished.
    /// See <see cref="Claims.MachineReservation"/>.</summary>
    public string? Exclusive { get; init; }

    /// <summary>The skills this node's work uses (stoat#185), over the plan's: <see cref="Runner.WorkerSkills"/> resolves them, and
    /// every session that takes the node hears them.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>Ids of the nodes this one depends on — bare for nodes in the same plan,
    /// <c>plan/node</c> for a node another plan owns (see <see cref="PlanRefs"/>).</summary>
    public required IReadOnlyList<string> DependsOn { get; init; }
}

/// <summary>The branch a consume node's pin is read from (stoat#156), null for the remote's default. <see cref="Implied"/>
/// when it is the plan's integration branch rather than one the node or its repository names: only then does a branch
/// the repository does not have yet fall back to the default branch.</summary>
public readonly record struct PinBranch(string? Name, bool Implied);

/// <summary>One step of a test-run gate (stoat#99). <see cref="Run"/> is the command that runs it,
/// which the runner's prompt wraps in <c>stoat gate exec --step {Id}</c>; null when the step is a
/// description only. <see cref="Title"/> is null unless the author gave one.</summary>
/// <param name="Cwd">Where the command runs (stoat#154), relative to the repository root; null for the root.</param>
/// <param name="Env">Environment the command gets on top of the agent's own (stoat#154), sorted by name; null for none.
/// Never <c>BOBCAT_RUN_TAG</c>: Stoat stamps that itself as <c>{plan}/{node}/{step}</c>, and the parser refuses it.</param>
/// <param name="Timeout">How long the command may run before <c>stoat gate exec</c> kills it and records a run that
/// timed out (stoat#154); null for no limit.</param>
public record GateStep(string Id, string? Title, string? Run, string? Cwd = null, IReadOnlyDictionary<string, string>? Env = null, TimeSpan? Timeout = null)
{
    // A record compares a dictionary by reference, which would make every node with an env "changed" on
    // every save (SameNode) and every export a diff. Value equality over the pairs instead.
    public virtual bool Equals(GateStep? other)
        => other is not null && Id == other.Id && Title == other.Title && Run == other.Run && Cwd == other.Cwd
           && Timeout == other.Timeout && SameEnv(Env, other.Env);

    public override int GetHashCode() => HashCode.Combine(Id, Title, Run, Cwd, Timeout, Env?.Count ?? 0);

    /// <summary>The same variables with the same values, in any order; none and empty are the same.</summary>
    public static bool SameEnv(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b)
    {
        var left = a ?? new Dictionary<string, string>();
        var right = b ?? new Dictionary<string, string>();
        return left.Count == right.Count
               && left.All(pair => right.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.Ordinal));
    }
}

/// <summary>Where a node's agent runs (stoat#140).</summary>
public static class AgentPlacement
{
    /// <summary>A cloud agent (Claude Code's remote agents), never a local <c>--parallel</c> slot.</summary>
    public const string Cloud = "cloud";
}

/// <summary>What an exclusive node keeps to itself while it runs (stoat#221).</summary>
public static class ExclusiveScope
{
    /// <summary>The whole machine: every plan, runner and repository.</summary>
    public const string Machine = "machine";
}

/// <summary>When a done test-run gate is checked again (stoat#124).</summary>
public static class ReverifyPolicy
{
    /// <summary>Whenever the plan's integration branch carries something the gate did not pass on.</summary>
    public const string OnBranchChange = "on-branch-change";
}
