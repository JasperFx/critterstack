namespace Stoat.Coordination.Runner;

/// <summary>One node as the runner sees it — projected from the plan's status view.</summary>
/// <param name="Repo">The repository the node names (issue nodes), canonical owner/name.</param>
/// <param name="Approved">A person has given the agent loop its go-ahead on this node (stoat#68).</param>
/// <param name="OpenPrs">Open PRs that will close the issue — an agent's finished attempt, awaiting review.</param>
/// <param name="ClaimedBy">Who holds a live claim on it, if anyone.</param>
/// <param name="Ref">What it is bound to — <c>owner/name#n</c> for an issue.</param>
/// <param name="Title">The node's title: for a test-run gate, the only statement of the work (stoat#97).</param>
/// <param name="Steps">A test-run gate's declared steps and where each stands (stoat#99).</param>
/// <param name="DependsOn">What the node depends on, as the plan says it: what an integration branch
/// must already carry before the node's worktree is cut from it (stoat#100).</param>
/// <param name="ExpeditedBy">The person who asked for this node to run next (stoat#131), or null. It goes ahead of every
/// other launchable node, whatever its leverage; it never skips the go-ahead, a resource or a dependency.</param>
/// <param name="Prs">Its pull requests as the plan's status reports them (stoat#130): state, CI with the failing checks,
/// review, mergeability and head commit. What merge-on-green and the follow-up (stoat#129, #132) decide from.</param>
/// <param name="Cloud">Kept for a cloud agent (stoat#140): a person's mark or the plan's <c>agent: cloud</c>. Never a local slot.</param>
/// <param name="Unmet">The dependencies that are not done, as the plan spells them (stoat#227): what a merge-on-green PR waits on.</param>
/// <param name="AgentQuestion">The node's question from an agent's final message while it is open or its answer undelivered (stoat#230),
/// kept on the plan: what holds the node, and what the runner resumes the agent with once it is answered.</param>
/// <param name="LastClaimAgent">Who made the node's latest claim, released or not, and the session it named (stoat#230).</param>
/// <param name="QuestionRoute">Where the question the node shows is waiting, <c>lead</c> or <c>person</c> (stoat#120), and
/// <paramref name="QuestionSource"/> which question that is: <c>claim</c> or <c>runner</c> (stoat#230). What an attempt that ended on a
/// question is judged by (stoat#264).</param>
/// <param name="FixBudget">The node's fix budgets as the store keeps them (stoat#262): what a restarted runner starts from, with <paramref name="LastClaimAt"/>,
/// when its latest claim was taken.</param>
public record RunnerNode(string Id, string Kind, string Status, bool Ready, string? Slice,
    string? Detail = null, string? Repo = null, bool Approved = false, int OpenPrs = 0, string? ClaimedBy = null,
    string? Ref = null, string? Title = null, IReadOnlyList<RunnerStep>? Steps = null, IReadOnlyList<string>? DependsOn = null,
    string? Merge = null, string? Checks = null, IReadOnlyList<int>? OpenPrNumbers = null, int Unblocks = 0,
    string? ProvenAt = null, string? ExpeditedBy = null,
    IReadOnlyList<Stoat.Coordination.GitHub.PullRequestView>? Prs = null, bool Cloud = false,
    IReadOnlyList<string>? Skills = null, bool ForPerson = false, IReadOnlyList<Gates.LocalGateView>? LocalGates = null,
    string? Package = null, NuGet.LocalPackView? Pack = null, NuGet.ConsumePinView? Pin = null, string? BumpDue = null,
    string? Reserved = null, Repositories.CiOffView? CiOff = null, IReadOnlyList<string>? Unmet = null, string? ProofCommit = null,
    Plans.NodeQuestion? AgentQuestion = null, string? LastClaimAgent = null, string? LastClaimSession = null,
    string? QuestionRoute = null, string? QuestionSource = null, Claims.FixBudgetView? FixBudget = null, DateTimeOffset? LastClaimAt = null,
    Stoat.Coordination.GitHub.BrokeBaseView? BrokeBase = null, Plans.BaseFixView? BaseFix = null,
    DateTimeOffset? ObservedAt = null, IReadOnlyList<string>? FixNodes = null);

/// <summary>
/// stoat#108: an issue node's work lands on the DEFAULT branch, through a person's merge, never on the
/// plan's integration branch. So before a node downstream of a done issue is launched, the integration
/// branch must carry that issue's merge. These are the done issue nodes, in this checkout's repository,
/// that some not-done node of the plan still depends on: the ones whose merge the runner must make sure
/// of. Pure; the git and GitHub half is the runner's.
/// </summary>
public static class UpstreamIssues
{
    public static IReadOnlyList<RunnerNode> ToIntegrate(IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        if (config.ProjectRepository is null) return [];

        var waiting = nodes.Where(x => x.Status != "done").SelectMany(x => x.DependsOn ?? []).ToHashSet(StringComparer.Ordinal);
        // A landing issue (stoat#261) has no merge to carry yet: asking for one now would find none and remember "nothing to carry", so it
        // waits here until its PR merges. Its dependents are not ready meanwhile, so nothing is cut from a branch without it.
        return nodes
            .Where(x => x.Kind == "issue" && x.Status == "done" && !IsLanding(x) && waiting.Contains(x.Id)
                        && string.Equals(x.Repo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>An issue node done while a PR closing it is still open (stoat#261): done on its card, not for its dependents.</summary>
    public static bool IsLanding(RunnerNode node) => node is { Kind: "issue", Status: "done", OpenPrs: > 0 };
}

/// <summary>What the runner does about one merge-on-green node's pull request this poll.</summary>
public enum MergeAction
{
    /// <summary>CI is green: merge it.</summary>
    Merge,

    /// <summary>CI is still running: nothing to do or say yet.</summary>
    Wait,

    /// <summary>It cannot merge on its own; a person is needed, and the callout says why.</summary>
    Hold
}

/// <param name="PullRequest">"owner/repo#n".</param>
/// <param name="HeadSha">The PR's head commit when it was decided: a merge is tried once per head, so a new push re-arms it
/// (stoat#132). Null when the head is not known, and then a refusal holds until a restart, as it always did.</param>
/// <param name="Blocked"><c>conflicts</c> or <c>behind</c> when the hold is GitHub being unable to merge the branch as it
/// stands: the agent's to rebase (stoat#132), not a person's to merge.</param>
public record MergeStep(string NodeId, MergeAction Action, string? PullRequest, string Why, string? HeadSha = null, string? Blocked = null);

/// <summary>
/// Merge-on-green, decided (pure, like the rest of <see cref="ChapterRun"/>). A node whose plan says
/// <c>merge: merge-on-green</c> has its pull request merged by the runner once Stoat observes its CI
/// green; <c>manual-review</c>, the default, is left to a person. Decided from the observed verdict and merged through
/// the API by the runner itself (<c>gh pr merge</c>, never <c>--auto</c>), NOT GitHub's native auto-merge: it means the
/// same thing whether or not the repository requires checks, and works where auto-merge is disabled (JasperFx/bobcat has
/// <c>allow_auto_merge: false</c>).
/// </summary>
public static class MergeOnGreen
{
    public const string Policy = "merge-on-green";

    /// <summary>The open pin-bump PR a consume node rides (stoat#226), as <c>owner/name#n</c>, or null.</summary>
    public static string? BumpPrOf(RunnerNode node)
        => node is { Kind: "consume", Repo: { } repo } && node.Prs?.FirstOrDefault(x => x.IsOpen) is { } pr ? $"{repo}#{pr.Number}" : null;

    /// <summary>Null when the node is not this runner's to merge: another policy, or no open PR. A consume's PR is the pin-bump PR it
    /// rides (stoat#226), which other consume nodes may ride too: given the <paramref name="plan"/>'s nodes, it merges only when every node
    /// riding it is merge-on-green, and through the first of them only.</summary>
    public static MergeStep? Decide(RunnerNode node, IReadOnlyList<RunnerNode>? plan = null)
    {
        if (node.Merge != Policy) return null;

        string? pullRequest;
        if (node.Kind == "pr")
        {
            if (node.Status != "open") return null;
            pullRequest = node.Ref;
        }
        // A landing node's PR too (stoat#261, gotcha 11): its issue closed some other way or a person accepted it as partial, and its PR is
        // still what its dependents wait for. Done never makes it nobody's.
        else if (node.Kind == "issue" && (node.Status == "pr-open" || UpstreamIssues.IsLanding(node)))
        {
            var open = node.OpenPrNumbers ?? [];
            if (open.Count == 0) return null;
            if (open.Count > 1)
                return new MergeStep(node.Id, MergeAction.Hold, null,
                    $"{open.Count} open PRs close {node.Ref ?? node.Id} (#{string.Join(", #", open)}) — a person picks which one lands");
            pullRequest = node.Repo is { } repo ? $"{repo}#{open[0]}" : null;
        }
        else if (BumpPrOf(node) is { } bump)
        {
            pullRequest = bump;
            var riders = (plan ?? [node]).Where(x => BumpPrOf(x) == bump).ToList();
            if (riders.FirstOrDefault(x => x.Merge != Policy) is { } manual)
                return new MergeStep(node.Id, MergeAction.Hold, bump,
                    $"{bump} also carries '{manual.Id}', which is under {manual.Merge ?? "manual-review"}: a person merges it", node.Prs?.FirstOrDefault(x => x.IsOpen)?.HeadSha);

            // One merge per PR: the first node riding it speaks for the rest.
            if (riders.Count > 0 && riders[0].Id != node.Id) return null;
        }
        else
        {
            return null;
        }

        if (pullRequest is null) return null;

        // What GitHub says about the branch itself (stoat#132), read BEFORE the checks: a conflicting PR is not a merge
        // to attempt and watch fail, and a green CI on it says nothing about the merge.
        var number = int.TryParse(pullRequest[(pullRequest.LastIndexOf('#') + 1)..], out var n) ? n : 0;
        var pr = node.Prs?.FirstOrDefault(x => x.Number == number);
        var head = pr?.HeadSha;
        MergeStep step(MergeAction action, string why, string? blocked = null) => new(node.Id, action, pullRequest, why, head, blocked);

        // A person delegating a merge means "when green AND when everything this node depends on is done" (stoat#227). An edge added
        // under a PR already open holds it by the same rule: nothing about it is special.
        if (node.Unmet is { Count: > 0 } unmet)
            return step(MergeAction.Hold, $"{pullRequest} waits on {string.Join(", ", unmet)}: merge-on-green merges only once everything '{node.Id}' depends on is done");

        if (pr is { Conflicts: true }) return step(MergeAction.Hold, $"{pullRequest} conflicts with {pr.Base ?? "its base"}", "conflicts");
        if (pr is { Behind: true }) return step(MergeAction.Hold, $"{pullRequest} is behind {pr.Base ?? "its base"}, which it must be up to date with to merge", "behind");
        if (pr?.Review == "changes_requested") return step(MergeAction.Hold, $"a reviewer requested changes on {pullRequest} — a person decides");
        if (pr?.Review == "review_required") return step(MergeAction.Hold, $"{pullRequest} needs an approving review before GitHub will merge it — a person reviews it");

        // CI off on purpose (stoat#224): no check will ever run, so a card a person put on merge-on-green merges as it stands. Only that card:
        // a manual-review one is a person's review, CI or no CI, and never reaches here.
        if (node.CiOff is { } off)
        {
            // Except a conflict resolution (stoat#268, amending #224 for this one case): weasel#802's web-editor merge dropped a line and only
            // the gate caught it. It waits for the commit gate, a scoped run allowed, to pass on the head.
            if (pr is { ResolvedUntested: true, Untested: { } untested })
            {
                var gate = off.Gate is { } name ? node.LocalGates?.FirstOrDefault(x => x.Name == name) : null;
                if (gate is { State: Gates.LocalGateStates.Running }) return step(MergeAction.Wait, $"{pullRequest} was {untested}: {gate.Sentence}");
                return step(MergeAction.Hold, off.Gate is { } commitGate
                    ? $"{pullRequest} was {untested}: with CI off, merge-on-green waits for {commitGate} to pass on that head (a scoped run counts) — {gate?.Rerun ?? $"stoat gate run <plan>/{node.Id} --step {commitGate}"}"
                    : $"{pullRequest} was {untested}, and with CI off and no commit gate declared nothing can test it — a person merges it");
            }

            return step(MergeAction.Merge, $"{off.Sentence}, so it merges without waiting for checks");
        }

        // A gate a person trusts stands in for CI (stoat#189): CritterWatch's CI is parked, so its PRs had no green to merge on.
        if (node.LocalGates?.Where(x => x.StandsIn).ToList() is { Count: > 0 } gates)
        {
            if (head is null) return step(MergeAction.Wait, "its head commit is not observed yet");
            if (gates.FirstOrDefault(x => x.State is Gates.LocalGateStates.Failed or Gates.LocalGateStates.Mismatch) is { } red)
                return step(MergeAction.Hold, $"{red.Sentence} — merge-on-green waits for it to pass on {pullRequest}'s head");
            if (gates.FirstOrDefault(x => x.State == Gates.LocalGateStates.Running) is { } running) return step(MergeAction.Wait, running.Sentence);
            if (gates.FirstOrDefault(x => x.State != Gates.LocalGateStates.Passed) is { } unproven)
                return step(MergeAction.Hold, $"{unproven.Sentence} — it must pass on {pullRequest}'s head: {unproven.Rerun}");

            return step(MergeAction.Merge, $"{string.Join(", ", gates.Select(x => x.Sentence))}, standing in for CI");
        }

        return node.Checks switch
        {
            "success" => step(MergeAction.Merge, "its CI is green"),
            "failure" or "error" => step(MergeAction.Hold, $"{pullRequest}'s CI is failing — merge-on-green waits for green"),
            "pending" or "expected" => step(MergeAction.Wait, "CI is still running"),
            _ => step(MergeAction.Hold, $"{pullRequest} reports no CI, so there is no green to merge on — a person merges it")
        };
    }

    /// <summary>
    /// Does GitHub's refusal of a merge come back on its own once the branch moves (stoat#132)? A conflict or a stale
    /// branch does: the agent rebases, the head changes, and the merge is tried again with no restart. Anything else (a
    /// required review, a protection rule, a permission) holds for a person until the node is restarted.
    /// </summary>
    public static bool RefusalClearsOnPush(string? refusal)
        => refusal is not null
           && new[] { "conflict", "not mergeable", "out of date", "up to date", "behind", "head branch was modified", "base branch was modified" }
               .Any(x => refusal.Contains(x, StringComparison.OrdinalIgnoreCase));
}

/// <summary>How a green merge-on-green PR is merged (stoat#143).</summary>
public enum MergeRoute
{
    /// <summary>Its head already contains the base's tip, so what CI tested is what merges.</summary>
    Direct,

    /// <summary>The base has a merge queue: GitHub tests the merge itself, so the PR joins it.</summary>
    Queue,

    /// <summary>The base moved since the head was cut: what merges was never tested. Rebase first, let CI re-run.</summary>
    Behind,

    /// <summary>The runner could not tell; it asks again next poll rather than merge blind.</summary>
    Unknown
}

/// <summary>
/// Merge races (stoat#143): two PRs each green on its own, merged minutes apart, can make main red, because the second was
/// never tested against the first. Merge-on-green merges only a head that already contains its base's tip, or hands it to the
/// base's merge queue, which tests the merge result itself. Pure; the GitHub half is the runner's.
/// </summary>
public static class MergeRace
{
    /// <param name="queue">The base has a merge queue: true, false, or null when GitHub could not be asked.</param>
    /// <param name="behindBy">Commits on the base the head does not contain; null when GitHub could not be asked.</param>
    /// <param name="baseKnown">The PR's base is known; a status from before #132 has none, and then it merges as it always did.</param>
    public static MergeRoute Decide(bool? queue, int? behindBy, bool baseKnown = true)
        => !baseKnown ? MergeRoute.Direct
            : queue == true ? MergeRoute.Queue
            : behindBy is null ? MergeRoute.Unknown
            : behindBy > 0 ? MergeRoute.Behind
            : MergeRoute.Direct;
}

/// <summary>One declared gate step as the runner reads it from the plan's status. <paramref name="Cwd"/>, <paramref name="Env"/>
/// and <paramref name="Timeout"/> are the step's own (stoat#154), which the prompt puts on its <c>stoat gate exec</c> line.</summary>
public record RunnerStep(string Id, string? Title, string? Run, string State,
    string? Cwd = null, IReadOnlyDictionary<string, string>? Env = null, TimeSpan? Timeout = null);

/// <param name="ProjectRepository">The canonical owner/name of the checkout the runner works in. An
/// issue node is only launchable in its own repository — a worktree of THIS checkout cannot fix an
/// issue somewhere else. Null when the checkout names no remote, which makes no issue launchable.</param>
/// <param name="Agent">The runner's own claim identity: a node claimed by anyone else is theirs.</param>
/// <param name="Only">When set, the only nodes this run may launch (<c>--node</c>, stoat#88). Every
/// other node takes part through readiness alone, exactly like a kind the runner cannot launch.</param>
/// <param name="Skip">Nodes this run never launches (<c>--skip</c>) — a slice known to be unpassable
/// that would otherwise burn every attempt it is allowed.</param>
/// <param name="IgnoreDependencies">Launch the <see cref="Only"/> nodes even while an upstream is not
/// done (<c>--ignore-dependencies</c>). Only ever for named nodes: the operator vouching for one
/// node's upstream is a decision about that node, not a way to run a whole plan out of order.</param>
/// <param name="Unintegrated">With an integration branch (stoat#100): nodes whose evidence says done but
/// whose work is not on the branch yet. A node depending on one is not launched, because its worktree
/// would be cut from a branch without that work, however done the plan says it is.</param>
/// <param name="AwaitingAnswer">Nodes whose last agent asked a person something (stoat#115). Not launched
/// again until a person restarts the node or dismisses the question: a retry would only answer it with a
/// fresh agent that never saw it.</param>
/// <param name="Resources">The plan's shared resources and their capacities (stoat#101).</param>
/// <param name="Uses">What each node holds while it runs (stoat#101): a node is launched only when every one has room,
/// all or nothing, so two nodes can never each hold half of what the other needs.</param>
/// <param name="CloudLauncher">The run has a <c>--cloud-launcher</c> (stoat#140): a cloud-marked issue node is handed to a
/// cloud agent. Without one, a cloud-marked node waits for a person or the lead to launch one.</param>
/// <param name="InCloud">Nodes this run handed to a cloud agent whose claim is still held: out there, like a running agent,
/// but taking no local slot.</param>
public record RunnerConfig(int Parallel, int MaxAttempts, string? ProjectRepository = null, string? Agent = null,
    IReadOnlySet<string>? Only = null, IReadOnlySet<string>? Skip = null, bool IgnoreDependencies = false,
    IReadOnlySet<string>? Unintegrated = null, IReadOnlySet<string>? AwaitingAnswer = null,
    IReadOnlyDictionary<string, int>? Resources = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Uses = null,
    bool ExpediteSlot = false, bool CloudLauncher = false, IReadOnlySet<string>? InCloud = null, int? PlanSlots = null, bool RealizeIssues = false)
{
    // PlanSlots (stoat#181): what the plan's agent cap has free across every runner, or null with no cap. Stoat refuses a claim
    // past it anyway; this is what stops a runner asking.

    // ExpediteSlot (stoat#131, --expedite-slot): an expedited node may take ONE slot past Parallel instead of waiting
    // for a running agent to exit. Off by default, because --parallel is the cap for the machine.

    /// <summary>Is this node one the run may launch at all?</summary>
    public bool InScope(string nodeId)
        => (Only is null || Only.Contains(nodeId)) && (Skip is null || !Skip.Contains(nodeId));
}

/// <summary>Spawn an agent against this node (the runner claims it first).</summary>
public record SpawnAgent(string NodeId, int Attempt);

/// <summary>Stop retrying this node and say so loudly.</summary>
public record GiveUp(string NodeId, int Attempts, string LastStatus);

/// <summary>A node this runner cannot work, and why. Carries the node id rather than a
/// pre-formatted line so the caller can ledger it — see <see cref="RunnerDecision"/>.</summary>
public record SkippedNode(string NodeId, string Reason)
{
    public override string ToString() => $"{NodeId}: {Reason}";
}

/// <summary>
/// What to do this poll. <see cref="GiveUps"/> and <see cref="Skipped"/> are ANNOUNCEMENTS,
/// not states: each is emitted once, on the poll the node first reaches that answer, and the
/// caller must feed the ids back as <c>announced</c> on the next call or hear them forever
/// (#27 — 348 give-ups for 9 slices).
/// </summary>
/// <param name="Waiting">Ready nodes held back because a resource they use is at capacity (stoat#101), with those resources.
/// A state, not an announcement: the board shows "waiting on postgres" for as long as it lasts.</param>
/// <param name="Cloud">Nodes to hand to a cloud agent through the <c>--cloud-launcher</c> (stoat#140): never a local slot,
/// never a shared resource on this machine.</param>
public record RunnerDecision(
    IReadOnlyList<SpawnAgent> Spawn,
    IReadOnlyList<GiveUp> GiveUps,
    IReadOnlyList<SkippedNode> Skipped,
    bool Finished,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Waiting = null,
    IReadOnlyList<SpawnAgent>? Cloud = null,
    IReadOnlyList<string>? Realize = null);

/// <summary>
/// The chapter runner's decisions, as a pure function over the plan's derived status — the
/// orchestration half (processes, worktrees, HTTP) stays in the command, exactly the
/// watch-event-model split. Every rule here is one the K9DatingApp orchestrator learned
/// operationally; the difference is that DONE comes from evidence the runner does not own, so an
/// agent's exit code never decides anything.
/// </summary>
/// <remarks>
/// Three kinds are launchable (stoat#68, stoat#97):
/// <list type="bullet">
/// <item><b>slice</b> — done is its bound specs going green (#23).</item>
/// <item><b>test-run-gate</b> — done is a run carrying the node's <c>BOBCAT_RUN_TAG</c> finishing green.
/// The agent does the work the gate's title names and runs the suite under that tag. Like a slice it
/// needs no go-ahead: what proves it is fixed by the plan, not by an issue's text, and a gate is
/// judged on its committed branch exactly as a slice is (#87).</item>
/// <item><b>issue</b> — the agent opens a PR that closes the issue and stops. Done is GitHub
/// observing the issue closed, which only a person merging can cause, so the merge is a checkpoint
/// no flag can skip. And the loop starts on none without a person's go-ahead
/// (<see cref="RunnerNode.Approved"/>), because an issue's scope is whatever its text says.</item>
/// </list>
/// Everything else participates only through readiness.
/// </remarks>
public static class ChapterRun
{
    /// <summary>What a node is waiting on when it is not the runner's to start. Announced once each.</summary>
    public const string Unrealized = "unrealized — bind spec identities before it can be run";
    public const string Unbound = "not bound to an issue — bind it first, so there is something to fix and something to close";
    public const string AwaitingGoAhead = "awaiting a person's go-ahead — approve it on the plan page before the loop may claim it";
    public const string AwaitingAnswer = "its agent asked a person something — resume the agent to answer, then restart the node or dismiss the question";
    public const string MarkedForCloud = "marked for a cloud agent — this run takes no local slot for it and has no --cloud-launcher; launch one, and it claims the node itself (where: cloud)";
    public const string CloudIssuesOnly = "marked for a cloud agent — the --cloud-launcher hands issue nodes only; launch one by hand for this node, or take the mark back to run it here";

    /// <summary>Why a node naming another repository is not this checkout's to run: the run-plan skip line, and what
    /// <c>stoat gate run</c> refuses with (stoat#155). One wording, so the two never drift apart.</summary>
    public static string NotThisCheckout(string? repository, string? checkout)
        => $"in {repository ?? "no repository"}, not this checkout ({checkout ?? "no remote"}) — run the loop from that repository";

    /// <summary>The kinds the runner starts agents on. Everything else takes part through readiness alone.</summary>
    public static bool IsLaunchable(string kind) => kind is "slice" or "issue" or "test-run-gate" or "review";

    /// <summary>The kinds whose done is a test run's evidence, and so whose branch the runner judges (#87).</summary>
    public static bool IsProvedByRuns(string kind) => kind is "slice" or "test-run-gate";

    public static RunnerDecision Decide(
        IReadOnlyList<RunnerNode> nodes,
        IReadOnlySet<string> running,
        IReadOnlyDictionary<string, int> attempts,
        IReadOnlySet<string> announced,
        RunnerConfig config,
        IReadOnlySet<string>? settling = null)
    {
        settling ??= new HashSet<string>();
        // A node a person expedited first (stoat#131), then highest leverage (stoat#110): with fewer slots than ready
        // nodes, the one a person said must go next goes next, and after it the one most of the plan waits on. Stable
        // sorts, so ties keep the plan's own order and a run stays predictable.
        var launchable = nodes.Where(x => IsLaunchable(x.Kind) && !x.ForPerson && config.InScope(x.Id))
            .OrderByDescending(x => x.ExpeditedBy is not null)
            .ThenByDescending(x => x.Unblocks)
            .ToList();
        var spawn = new List<SpawnAgent>();
        var cloud = new List<SpawnAgent>();
        var inCloud = config.InCloud ?? new HashSet<string>();
        var giveUps = new List<GiveUp>();
        var skipped = new List<SkippedNode>();
        var parked = new HashSet<string>();
        var realize = new List<string>();

        var slots = config.Parallel - running.Count;
        // The one reserved slot an expedited node may take past --parallel (stoat#131), when the run allows it: never a
        // second while one is already over the cap.
        var reserved = config.ExpediteSlot && running.Count <= config.Parallel ? 1 : 0;
        if (config.PlanSlots is { } free)
        {
            slots = Math.Min(slots, free);
            reserved = Math.Min(reserved, Math.Max(0, free - slots));
        }

        // What the running nodes hold (stoat#101). Leases are this run's alone in v1: an agent working over MCP takes none.
        var uses = config.Uses ?? new Dictionary<string, IReadOnlyList<string>>();
        var capacity = config.Resources ?? new Dictionary<string, int>();
        var held = running.SelectMany(x => uses.GetValueOrDefault(x) ?? []).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        var waiting = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        void skip(RunnerNode node, string reason)
        {
            parked.Add(node.Id);
            if (!announced.Contains(node.Id)) skipped.Add(new SkippedNode(node.Id, reason));
        }

        foreach (var node in launchable)
        {
            if (running.Contains(node.Id) || inCloud.Contains(node.Id) || node.Status == "done") continue;

            // Its last attempt has exited, and what it did is not observable yet (a PR GitHub has
            // not been swept for, a run not yet ingested). Judging it now would retry finished work.
            if (settling.Contains(node.Id)) continue;

            // Its agent asked a person something (stoat#115). Retrying would hand the question to an agent
            // that never saw it, and burn an attempt doing so. Kept on the plan since stoat#230, so a restart holds it too.
            if (config.AwaitingAnswer?.Contains(node.Id) == true || Plans.NodeQuestions.Holds(node.AgentQuestion))
            {
                skip(node, AwaitingAnswer);
                continue;
            }

            // The machine is kept for an exclusive node (stoat#221): this one waits for it, or it is that node and waits for the machine to drain.
            // Stoat would refuse the claim anyway; skipping says why, once, instead of a refused claim every poll.
            if (node.Reserved is { } reservedFor)
            {
                skip(node, reservedFor);
                continue;
            }

            // An unrealized slice has no bound specs: nothing could ever prove the work, so
            // spawning an agent would burn a budget proving nothing. Say so instead.
            if (node.Kind == "slice" && node.Status == "unrealized")
            {
                skip(node, Unrealized);
                continue;
            }

            // Kept for a cloud agent (stoat#140): never a local slot. Only an issue goes through the cloud launcher: a slice's
            // or a gate's evidence is a run this machine has to observe.
            if (node.Cloud && (!config.CloudLauncher || node.Kind != "issue"))
            {
                skip(node, config.CloudLauncher ? CloudIssuesOnly : MarkedForCloud);
                continue;
            }

            // A gate that names its repository (stoat#154) belongs to the run-plan of that checkout: its steps run
            // in that tree, and this one's worktree is of another. A gate naming none runs anywhere, as before.
            if (node.Kind == "test-run-gate" && node.Repo is { } gateRepo && !node.Cloud
                && !string.Equals(gateRepo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase))
            {
                skip(node, NotThisCheckout(gateRepo, config.ProjectRepository));
                continue;
            }

            if (node.Kind == "issue")
            {
                if (node.Status == "unrealized")
                {
                    // A person approved it and lets this plan's runners create issues (stoat#193). In this checkout's own repository only,
                    // and it takes no slot: it launches on a later poll, once bound, with the go-ahead kept.
                    if (config.RealizeIssues && node.Approved && string.Equals(node.Repo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase))
                        realize.Add(node.Id);
                    else
                        skip(node, Unbound);
                    continue;
                }

                // A cloud agent clones its own repository, so this checkout's does not bound it.
                if (!node.Cloud && (config.ProjectRepository is null
                    || !string.Equals(node.Repo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase)))
                {
                    skip(node, NotThisCheckout(node.Repo, config.ProjectRepository));
                    continue;
                }

                // The agent's work is done when its PR is open; finishing is the reviewer's.
                if (node.OpenPrs > 0)
                {
                    skip(node, "a PR that closes it is open — it is done when a person merges it");
                    continue;
                }

                if (!node.Approved)
                {
                    skip(node, AwaitingGoAhead);
                    continue;
                }
            }

            if (!ReadyFor(node, config)) continue;

            // Someone else holds it: their claim is the mechanism, and the loop does not contest it.
            if (node.ClaimedBy is not null && node.ClaimedBy != config.Agent) continue;

            var attempted = attempts.GetValueOrDefault(node.Id);
            if (attempted >= config.MaxAttempts)
            {
                // Give up exactly once, loudly. The node stays whatever the evidence says it
                // is — a give-up asserts nothing (#23: nothing can clobber a gate).
                //
                // ⚠️ Once-ness is the CALLER's ledger, not a property of the attempt count
                // (#27). The count stops at MaxAttempts — nothing increments it past the spawn
                // that reached the boundary — so "announce when attempted == MaxAttempts" is
                // true on every later poll too, and re-announced the node until the run ended.
                if (!announced.Contains(node.Id))
                {
                    giveUps.Add(new GiveUp(node.Id, attempted, node.Status));
                }

                continue;
            }

            // A cloud agent takes no local slot and holds nothing on this machine.
            if (node.Cloud)
            {
                cloud.Add(new SpawnAgent(node.Id, attempted + 1));
                continue;
            }

            // All or nothing: a node starts only when every resource it uses has room.
            var needs = uses.GetValueOrDefault(node.Id) ?? [];
            var full = needs.Where(x => held.GetValueOrDefault(x) >= capacity.GetValueOrDefault(x, int.MaxValue)).ToList();
            if (full.Count > 0)
            {
                waiting[node.Id] = full;
                continue;
            }

            if (slots > 0) slots--;
            else if (node.ExpeditedBy is not null && reserved > 0) reserved--;
            else continue;

            foreach (var resource in needs) held[resource] = held.GetValueOrDefault(resource) + 1;
            spawn.Add(new SpawnAgent(node.Id, attempted + 1));
        }

        // Finished when nothing is running or settling, nothing more will be spawned, and every
        // launchable node has a terminal answer: done, given up, parked for a reason the runner
        // cannot change, or not ready because of something outside it.
        var finished = running.Count == 0
                       && inCloud.Count == 0
                       && settling.Count == 0
                       && spawn.Count == 0
                       && cloud.Count == 0
                       && launchable.All(x =>
                           x.Status == "done"
                           || parked.Contains(x.Id)
                           || attempts.GetValueOrDefault(x.Id) >= config.MaxAttempts
                           || !ReadyFor(x, config)
                           || (x.ClaimedBy is not null && x.ClaimedBy != config.Agent));

        return new RunnerDecision(spawn, giveUps, skipped, finished, waiting.Count > 0 ? waiting : null, cloud.Count > 0 ? cloud : null, realize.Count > 0 ? realize : null);
    }

    /// <summary>
    /// Ready as the plan derives it — or, for a node the operator named with
    /// <c>--ignore-dependencies</c>, ready whatever its upstream says, as long as the node itself is
    /// still to do. The plan's own status never changes: the node still renders blocked to everyone
    /// else, because ignoring a dependency is this run's decision, not a fact about the plan.
    /// </summary>
    public static bool ReadyFor(RunnerNode node, RunnerConfig config)
        => (node.Ready && !waitsOnIntegration(node, config))
           || (config.IgnoreDependencies
               && config.Only is not null && config.Only.Contains(node.Id)
               // Findings wait on a person (stoat#125, #270): vouching for a node's upstream is not deciding its findings.
               && node.Status is not ("done" or "running" or "missing" or "findings"));

    /// <summary>A dependency the plan calls done whose work has not landed on the integration branch yet.</summary>
    private static bool waitsOnIntegration(RunnerNode node, RunnerConfig config)
        => config.Unintegrated is { Count: > 0 } unintegrated
           && (node.DependsOn ?? []).Any(unintegrated.Contains);

    /// <summary>
    /// What is wrong with a <c>--node</c> / <c>--skip</c> scope against the plan as it stands. A
    /// mistyped id is refused rather than ignored: a scope that silently matches nothing is a run
    /// that does nothing and reports success.
    /// </summary>
    public static IReadOnlyList<string> ScopeErrors(IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        var errors = new List<string>();
        var known = nodes.ToDictionary(x => x.Id);

        foreach (var id in (config.Only ?? new HashSet<string>()).Concat(config.Skip ?? new HashSet<string>()).Distinct().Order())
        {
            if (!known.TryGetValue(id, out var node))
                errors.Add($"the plan has no node '{id}'");
            else if (config.Only?.Contains(id) == true && !IsLaunchable(node.Kind))
                errors.Add($"'{id}' is a {node.Kind} node — the runner launches only slice, issue and test-run-gate nodes");
        }

        if (config.IgnoreDependencies && config.Only is null)
            errors.Add("--ignore-dependencies needs --node: it vouches for named nodes, never for a whole plan");

        return errors;
    }

    /// <summary>
    /// Did a settled attempt get somewhere? A slice or gate that went done; an issue that went done or has
    /// a PR open to close it. Anything else is a failed attempt — what the consecutive-failure stop
    /// counts. Asserted by nothing the agent said: the evidence decides, as it does for done.
    /// </summary>
    public static bool Succeeded(RunnerNode node)
        => node.Status == "done" || (node.Kind == "issue" && node.OpenPrs > 0)
           // A review agent's work ends at its findings (stoat#125): what follows is a person's.
           // A worker that said what it left out did its job (stoat#200): what follows is a person's.
           || (node.Kind == "issue" && node.Status == "partial")
           || (node.Kind == "review" && node.Status is "findings" or "fixing")
           // A red gate's worker that diagnosed it into findings did its job (stoat#270), and so did one whose findings a person has
           // already accepted, leaving the gate waiting on its fixes: what follows is a person's, then the fixes'.
           || (node.Kind == "test-run-gate" && (node.Status == "findings" || WaitsOnItsFixes(node)));

    /// <summary>
    /// A gate not done because it waits on the fix nodes of its own accepted findings (stoat#270): its worker's diagnosis became
    /// work, so the attempt did its job. Only those fixes count: a gate launched with <c>--ignore-dependencies</c> waits on other
    /// unmet dependencies, and a red run of it is a failed attempt like any other.
    /// </summary>
    public static bool WaitsOnItsFixes(RunnerNode node)
        => node.Status != "done" && node.Unmet is { Count: > 0 } unmet && node.FixNodes is { Count: > 0 } fixes
           && unmet.Any(x => fixes.Contains(x, StringComparer.Ordinal));
}

/// <summary>
/// A node's attempts start over when more of what it depends on is done (stoat#270, design #248 case 2.4). A red gate whose findings
/// became fix nodes waits on them, given up or not; once they are done, the run it gets next is on a tree that has the fixes, so the
/// budget it spent on the old red says nothing about it. Pure: what each node's done dependencies are, which grew since the last
/// poll, and the resets, which the runner applies to its own ledgers.
/// </summary>
public static class AttemptResets
{
    /// <summary>Each node's dependencies that are done: what it depends on, less what the status says is not done.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> DoneDependencies(IReadOnlyList<RunnerNode> nodes)
        => nodes.ToDictionary(x => x.Id,
            x => (IReadOnlySet<string>)(x.DependsOn ?? []).Except(x.Unmet ?? [], StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>
    /// The nodes that spent attempts and whose done dependencies grew since <paramref name="before"/>. None on the first poll
    /// (<paramref name="before"/> null): a runner that just started has spent nothing.
    /// </summary>
    public static IReadOnlyList<string> Due(IReadOnlyDictionary<string, IReadOnlySet<string>>? before,
        IReadOnlyDictionary<string, IReadOnlySet<string>> now, IReadOnlyDictionary<string, int> attempts)
    {
        if (before is null) return [];
        return now
            .Where(x => attempts.GetValueOrDefault(x.Key) > 0 && before.TryGetValue(x.Key, out var was) && x.Value.Any(d => !was.Contains(d)))
            .Select(x => x.Key)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Start a node over in the runner's ledgers: no attempts spent, no give-up said, so it is launched and judged afresh.
    /// ⚠️ <c>a_gate_whose_fixes_landed_is_never_left_given_up</c>.</summary>
    public static void Apply(string nodeId, IDictionary<string, int> attempts, ISet<string> announced, List<GiveUp> gaveUp)
    {
        attempts.Remove(nodeId);
        announced.Remove(nodeId);
        gaveUp.RemoveAll(x => x.NodeId == nodeId);
    }
}

/// <summary>
/// When the runner renews a running agent's claim (stoat#201). A claim's lease moved only when its worker called <c>report_node</c>, and most never
/// did, so one on a task over 30 minutes lost its claim mid-work: <c>ask_person</c> refused it, another runner could take the node, and the agent cap stopped
/// counting it. The runner holds the process, so it knows the agent is alive. A third of the default lease leaves room for a missed round, and a dead agent
/// stops being renewed, so its claim still lapses by itself.
/// </summary>
public static class ClaimRenewals
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    public static bool Due(DateTimeOffset lastRenewed, DateTimeOffset now) => now - lastRenewed >= Every;
}

/// <summary>The loop's own stop conditions beyond <c>.stoat-stop</c> (stoat#68). Null means no limit.</summary>
/// <param name="MaxTotalUsd">Stop claiming once the per-attempt budgets handed out would pass this.
/// It counts budgets LAUNCHED, not spent: Stoat cannot see what an agent actually spent, so this is
/// a ceiling on what it allowed, which is the number it can promise.</param>
public record LoopLimits(double? MaxTotalUsd = null, TimeSpan? MaxDuration = null, int? MaxConsecutiveFailures = null);

/// <summary>Where the loop stands against its limits.</summary>
/// <param name="SpentUsd">What this run's agents reported they cost as they exited (stoat#178): what <c>--max-total-usd</c> counts
/// when no per-attempt budget was handed out.</param>
public record LoopProgress(double LaunchedUsd, TimeSpan Elapsed, int ConsecutiveFailures, double SpentUsd = 0);

public static class LoopStop
{
    /// <summary>
    /// Why the loop must stop claiming new work, or null. In-flight agents always finish: a stop
    /// is about what to start, never about killing what is running.
    /// </summary>
    /// <param name="nextAttemptUsd">The budget the next launch would hand out, if any.</param>
    public static string? Reason(LoopLimits limits, LoopProgress progress, double? nextAttemptUsd)
    {
        if (limits.MaxDuration is { } duration && progress.Elapsed >= duration)
            return $"the loop has run {Math.Round(progress.Elapsed.TotalMinutes)} minute(s), its --max-minutes limit";

        if (limits.MaxConsecutiveFailures is { } failures && progress.ConsecutiveFailures >= failures)
            return $"{progress.ConsecutiveFailures} attempt(s) in a row got nowhere — something in the environment is likely wrong";

        // With a per-attempt budget, the budgets handed out bound the spend before it happens. Without one (stoat#178), the cost
        // the agents reported is all there is: it lags, since an agent reports only as it exits, so it stops claiming at the cap
        // and the agents still running may carry the total past it.
        if (limits.MaxTotalUsd is { } cap && nextAttemptUsd is not null && progress.LaunchedUsd + nextAttemptUsd.Value > cap)
            return $"another ${nextAttemptUsd:0.##} attempt would pass the ${cap:0.##} total budget (${progress.LaunchedUsd:0.##} handed out so far)";

        if (limits.MaxTotalUsd is { } spentCap && nextAttemptUsd is null && progress.SpentUsd >= spentCap)
            return $"this run's agents have reported ${progress.SpentUsd:0.##}, at or past the ${spentCap:0.##} --max-total-usd";

        return null;
    }
}

/// <summary>What the runner can see of a slice's branch when its gate derives done (stoat#87).</summary>
/// <param name="AgentRunning">This run's agent for the node has not exited yet.</param>
/// <param name="Exists">This run made, or found, the node's worktree.</param>
/// <param name="Dirty">The worktree holds changes no commit carries — tracked or untracked.</param>
/// <param name="CommitsAhead">Commits on the node's branch that the base its worktree was cut from does not have
/// (<see cref="WorktreeStart.For"/>: the integration branch, else the release branch; never the checkout's HEAD, stoat#255).</param>
/// <param name="ProvenAtTip">The gate's evidence passed on the node branch's own tip, clean (stoat#111):
/// <see cref="SliceBranch.ProvenAtTip"/> of the tip and the node's <c>ProvenAt</c>.</param>
/// <param name="Gate">A test-run gate (stoat#258): a verification whose job may be to change nothing.</param>
public record BranchFacts(bool AgentRunning, bool Exists, bool Dirty, int CommitsAhead, bool ProvenAtTip = false, bool Gate = false);

public enum BranchVerdict
{
    /// <summary>The agent is still out there — its green run may be of code it has yet to commit.</summary>
    NotYet,

    /// <summary>No worktree of this run: the evidence came from outside it, so no branch here has the work.</summary>
    NotThisRun,

    /// <summary>Changes left uncommitted: the green run may be of code the branch does not carry.</summary>
    Uncommitted,

    /// <summary>A clean tree and nothing new on the branch: the green run was of code that never reached it.</summary>
    NothingCommitted,

    /// <summary>Nothing new on the branch, and either the green run was of the branch's own tip (stoat#111) or the node is a
    /// test-run gate (stoat#258): a verification that rightly changed nothing. Done, with nothing to land or merge.</summary>
    Verified,

    /// <summary>Committed work on a clean tree — mergeable, subject to re-running its specs on it.</summary>
    Committed
}

public static class SliceBranch
{
    /// <summary>
    /// Whether a slice that derived done has a branch worth merging (stoat#87). The gate reads green
    /// runs; it cannot see which TREE ran green — Bobcat stamps no commit — so a probe run and reverted,
    /// or a run in another checkout, both satisfy it. "Merge when ready" is the runner's own claim,
    /// though, and this is what it must check before making it.
    /// </summary>
    /// <remarks>
    /// <see cref="BranchVerdict.Committed"/> is necessary and not sufficient: the branch can carry an
    /// EARLIER attempt's red commit while the green run was of something since reverted, which is the
    /// exact case #87 reported. Only re-running the specs on the committed tree closes that — what
    /// <c>--verify-command</c> does.
    /// <para>
    /// ⚠️ A passing test-run gate with nothing to land is <see cref="BranchVerdict.Verified"/> whether or not its evidence names a
    /// commit (stoat#258, <c>a_passing_gate_with_nothing_to_land_never_raises_an_unmergeable_callout</c>): its job may be to change
    /// nothing, and a Bobcat run stamps no commit. Whether the pass is of the current tree is the gate's status (a pass behind its
    /// release branch or on a dirty tree is not done), so it is not asked again here. A slice still needs its proof at its tip.
    /// </para>
    /// </remarks>
    public static BranchVerdict Judge(BranchFacts facts)
        => facts switch
        {
            { AgentRunning: true } => BranchVerdict.NotYet,
            { Exists: false } => BranchVerdict.NotThisRun,
            { Dirty: true } => BranchVerdict.Uncommitted,
            { CommitsAhead: <= 0, ProvenAtTip: true } => BranchVerdict.Verified,
            { CommitsAhead: <= 0, Gate: true } => BranchVerdict.Verified,
            { CommitsAhead: <= 0 } => BranchVerdict.NothingCommitted,
            _ => BranchVerdict.Committed
        };

    /// <summary>
    /// Does the commit a gate's evidence passed on name this branch tip (stoat#111)? Either side may be
    /// abbreviated, never below git's own seven characters: a shorter prefix is a guess about a commit.
    /// </summary>
    public static bool ProvenAtTip(string? tip, string? provenAt)
    {
        if (tip is not { Length: >= 7 } || provenAt is not { Length: >= 7 }) return false;

        return tip.StartsWith(provenAt, StringComparison.OrdinalIgnoreCase)
               || provenAt.StartsWith(tip, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Which re-verifying gates the branch they release from has moved past (stoat#124, #228), decided by the runner because it
/// has the branch: the integration branch, else the repository's branch in the plan, else the remote default branch. Pure;
/// the git half is a tree lookup and a commit count.
/// </summary>
/// <remarks>
/// <para>
/// A gate verified the TREE at its <c>ProvenAt</c> commit, so it is stale exactly when the branch has commits the proof does
/// not contain AND its tree is no longer that tree. Its own landing never re-arms it: when nothing else landed meanwhile the
/// rebase is a no-op and the branch fast-forwards to the very commit it passed on, and a gate that committed nothing passed on
/// the tip already. Anything else landing first (another node, a base merge) changes the tree, and that is what it never saw.
/// The commit count is what keeps a gate with no integration branch from re-arming on its own unmerged fix: its commit is
/// ahead of the release branch, never behind it, until the branch moves.
/// </para>
/// <para>
/// A gate without <c>reverify</c>, one with no proven commit (a Bobcat run stamps none), or one whose commit is not in
/// this checkout is never reported: unknown is not stale.
/// </para>
/// </remarks>
public static class GateStaleness
{
    /// <param name="branch">The release branch as git names it (<c>plan/outbox</c>, <c>origin/main</c>).</param>
    /// <param name="treeOf">The tree a commit-ish points at, or null when this checkout does not have it.</param>
    /// <param name="head">The release branch's tip commit, said in the detail.</param>
    /// <param name="behindOf">How many commits the branch has that a commit does not contain, or null when it cannot be told.</param>
    public static IReadOnlyList<PlanRunners.StaleGate> For(IReadOnlyList<RunnerNode> nodes, IReadOnlySet<string> reverify, string branch,
        Func<string, string?> treeOf, string? head, Func<string, int?> behindOf)
    {
        if (head is null || treeOf(branch) is not { } current) return [];

        return nodes
            .Where(x => x.Kind == "test-run-gate" && reverify.Contains(x.Id) && x.Status is "done" or "stale" && x.ProvenAt is not null)
            .Where(x => treeOf(x.ProvenAt!) is { } proven && proven != current && behindOf(x.ProvenAt!) is > 0)
            .Select(x => new PlanRunners.StaleGate(x.Id, x.ProvenAt!, head))
            .ToList();
    }

    /// <summary>
    /// What a stale gate is re-armed once for (stoat#256): the pass that went stale, by the commit it proved and when its deciding run was observed.
    /// <c>ProvenAt</c> alone is null for a dirty pass, so every dirty pass of a node read as one and only the first ever reset its attempts; the
    /// observation time moves with every new pass, and a re-verify request keeps the pass it is about.
    /// </summary>
    public static string RearmKey(RunnerNode node)
        => $"{node.Id}|{node.ProvenAt ?? node.ProofCommit}|{node.ObservedAt?.ToUniversalTime().ToString("O") ?? ""}";
}

/// <summary>
/// How far the release branch has moved past what each done gate proved (stoat#228), measured by the runner that has the
/// commit, for the card's "proven at 96b9202 · dirty · 22 behind main". Pure. A dirty pass has a commit and no
/// <c>ProvenAt</c>, so this reads the proof's commit, not <c>ProvenAt</c>. A commit this checkout does not have (another
/// repository's gate, a pass never pushed here) is not measured: unknown is not behind.
/// </summary>
public static class GateProofs
{
    /// <param name="branch">The release branch as a person reads it (<c>main</c>, <c>plan/outbox</c>).</param>
    /// <param name="behindOf">How many commits the branch has that a commit does not contain, or null when it cannot be told.</param>
    public static IReadOnlyList<PlanRunners.GateProofBehind> For(IReadOnlyList<RunnerNode> nodes, string branch, Func<string, int?> behindOf)
        => nodes
            .Where(x => x.Kind == "test-run-gate" && x.Status is "done" or "stale" && x.ProofCommit is not null)
            .Select(x => behindOf(x.ProofCommit!) is { } behind ? new PlanRunners.GateProofBehind(x.Id, x.ProofCommit!, branch, behind) : null)
            .Where(x => x is not null)
            .Select(x => x!)
            .ToList();

    /// <summary>A release ref as a person reads it: <c>origin/main</c> is <c>main</c>.</summary>
    public static string Named(string branch) => branch.StartsWith("origin/", StringComparison.Ordinal) ? branch["origin/".Length..] : branch;
}
