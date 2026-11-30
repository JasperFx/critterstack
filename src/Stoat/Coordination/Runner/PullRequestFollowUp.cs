using Stoat.Coordination.GitHub;

namespace Stoat.Coordination.Runner;

/// <summary>Why the runner resumes an agent on its own pull request.</summary>
public enum FollowUpKind
{
    /// <summary>Its CI is red on the PR's head (stoat#129).</summary>
    FixCi,

    /// <summary>It conflicts with its base, or is behind a base the repository requires it to be up to date with (stoat#132).</summary>
    Rebase,

    /// <summary>The repository's commit gate has not passed on the PR's head (stoat#189).</summary>
    FixGate,

    /// <summary>With CI off, the PR's head carries a conflict resolution nothing has tested (stoat#268): the agent runs the repository's commit
    /// gate on that head, and nothing else.</summary>
    TestResolution
}

/// <summary>
/// A person's reply on a <c>fix</c> callout (#248 request 6b, stoat#263): one more attempt in the budget that ran out, with their words as the
/// agent's brief. It reaches the runner only as the <c>answer-question</c> command a person's chat reply sends (or the plan's live lead relays
/// for a person, when <paramref name="By"/> names both), so an agent can never grant itself an attempt.
/// </summary>
public record FixGrant(string By, string Brief);

/// <summary>Resume the agent that opened <see cref="PullRequest"/>, in its own session and worktree, to fix this.</summary>
/// <param name="PullRequest">"owner/repo#n".</param>
/// <param name="Attempt">Which fix attempt this is, of the node's shared budget.</param>
/// <param name="Why">What is wrong when it is not the plain reading of the PR (stoat#143): main went green again, the PR was
/// never tested against main's tip, or the agent stalled on its fix.</param>
/// <param name="Restart">Its agent is alive but made no progress (stoat#143): stop it and resume it, once, before a person.</param>
/// <param name="Gate">The commit gate that has not passed, for a <see cref="FollowUpKind.FixGate"/>.</param>
/// <param name="Cause">Which budget it spends (stoat#262): <see cref="Claims.FixCauses.Own"/> (<c>--max-fix-attempts</c>) or
/// <see cref="Claims.FixCauses.BaseMoved"/> (<c>--max-rebases</c>); <see cref="Attempt"/> and <see cref="MaxAttempts"/> are of that budget.</param>
/// <param name="BaseTip">The base tip a base-moved rebase is spent on: the newest merge to the base.</param>
/// <param name="Fresh">Its agent cannot be resumed, so a fresh worker of kind <c>resolve</c> is launched in a worktree at the PR's head branch, which
/// is the runner's own <c>stoat/{plan}/{node}</c> (stoat#266). Only ever for a rebase.</param>
/// <param name="Brief">A person's reply on the <c>fix</c> callout (stoat#263): the brief for the attempt they granted.</param>
/// <param name="GrantedBy">Who granted this attempt (stoat#263), recorded as theirs on <see cref="Claims.FixAttemptReported.By"/>.</param>
public record FollowUp(string NodeId, FollowUpKind Kind, string PullRequest, PullRequestView Pr, int Attempt, int MaxAttempts,
    string? Why = null, bool Restart = false, Gates.LocalGateView? Gate = null, Repositories.CiOffView? CiOff = null,
    string Cause = Claims.FixCauses.Own, string? BaseTip = null, bool Fresh = false, string? Brief = null, string? GrantedBy = null)
{
    /// <summary>The key a resume is spent on: one per PR head for the agent's own fix, one per PR head and base tip for a rebase another
    /// PR's merge caused (stoat#262).</summary>
    public string Key => Claims.FixKeys.For(PullRequest, Pr.HeadSha!, Cause == Claims.FixCauses.BaseMoved ? BaseTip : null);

    /// <summary>A rebase someone else's merge made necessary (stoat#262).</summary>
    public bool BaseMoved => Cause == Claims.FixCauses.BaseMoved;

    /// <summary>"rebase 1/5", "fix 2/2": the budget this resume spends, as the card says it.</summary>
    public string Budget => $"{(BaseMoved ? "rebase" : "fix")} {Attempt}/{MaxAttempts}";

    /// <summary>What is wrong, in a few words: "CI red on #585 (test)", "#587 conflicts with main".</summary>
    public string Problem => Why ?? FollowUps.ProblemOf(Kind, Pr);

    /// <summary>What the runner reports its agent as (stoat#271): a stall's restart and a fresh resolve worker first, then the problem's kind.</summary>
    public string WorkerKind => Restart ? PlanRunners.RunnerWorkerKinds.Restart
        : Fresh ? PlanRunners.RunnerWorkerKinds.Resolve
        : Kind switch
        {
            FollowUpKind.FixCi => PlanRunners.RunnerWorkerKinds.FixCi,
            FollowUpKind.Rebase => PlanRunners.RunnerWorkerKinds.Rebase,
            FollowUpKind.FixGate => PlanRunners.RunnerWorkerKinds.FixGate,
            FollowUpKind.TestResolution => PlanRunners.RunnerWorkerKinds.TestResolution,
            _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, null)
        };
}

/// <param name="Resume">Resume the node's agent with this, now.</param>
/// <param name="NeedsPerson">The runner will not (or may no longer) fix it: why, for a <c>fix</c> callout.</param>
/// <param name="InHand">Something is wrong and the runner has already handed it to the agent, which has not pushed yet:
/// what the merge callout says ("its agent is rebasing (1/2)"). Never a person's.</param>
/// <param name="BaseRed">The PR is red because its base is (stoat#143): no agent is resumed for it, and the runner says once,
/// per base, that main needs a fix. <see cref="InHand"/> says it for this PR.</param>
public record FollowUpDecision(FollowUp? Resume = null, string? NeedsPerson = null, string? InHand = null, BaseRedView? BaseRed = null)
{
    public static readonly FollowUpDecision Nothing = new();
}

/// <summary>What the runner knows about one node's agent and its earlier follow-ups.</summary>
/// <param name="LaunchedHere">An agent of this run worked the node, so its PR is this run's to look after. After a restart, the node's latest
/// claim was this runner identity's (stoat#262, <see cref="FollowUps.Rebuild"/>).</param>
/// <param name="CanResume">The launcher took a preset session and can resume it (claude); codex and gemini cannot.</param>
/// <param name="Busy">An agent is working the node right now, or its exit is still settling.</param>
/// <param name="Used">The agent's own fix attempts already spent on the node (<see cref="Claims.FixCauses.Own"/>): CI, an owed gate, a conflict it made.</param>
/// <param name="Resumed">Every key (<see cref="Claims.FixKeys"/>) an agent was already resumed on: PR heads, and PR head and base tip pairs.</param>
/// <param name="Alive">An agent of this run is running on the node right now (not only settling after an exit).</param>
/// <param name="InHandFor">How long the problem has been in the agent's hands on this same PR head: no push since (stoat#143).</param>
/// <param name="HeldForBase">The PR was held because its base was red (stoat#143); once the base is green it is rebased.</param>
/// <param name="BehindBy">Commits on the base the PR's head was never tested with, found before a merge-on-green merge
/// (stoat#143); null when not known or none.</param>
/// <param name="Rebases">Rebases already spent on the node because another PR's merge moved its base (stoat#262, <see cref="Claims.FixCauses.BaseMoved"/>).</param>
/// <param name="LastMergeableHead">The PR head the runner last saw GitHub call mergeable (stoat#262); null when it never did.</param>
/// <param name="MergedSince">The PRs seen merged to the same base since the PR was mergeable on that head, oldest first (<see cref="FollowUps.MergedSince"/>).</param>
/// <param name="Granted">A person's reply on the node's <c>fix</c> callout (stoat#263): one more attempt past the budget, or past a head already
/// resumed on. Only the runner sets it, from a person's <c>answer-question</c>.</param>
/// <param name="HeadBranch">The PR's head branch when the head is in the node's own repository (stoat#266); null when not known or on a fork.</param>
/// <param name="OwnBranch">The branch the runner names for the node, <c>stoat/{plan}/{node}</c>: the only head a fresh resolve worker is sent to.</param>
public record FollowUpState(bool LaunchedHere, bool CanResume, bool Busy, int Used, IReadOnlySet<string> Resumed,
    bool Alive = false, TimeSpan? InHandFor = null, bool HeldForBase = false, int? BehindBy = null,
    int Rebases = 0, string? LastMergeableHead = null, IReadOnlyList<PullRequestView>? MergedSince = null,
    FixGrant? Granted = null, string? HeadBranch = null, string? OwnBranch = null)
{
    /// <summary>The PR's head is the runner's own branch in the node's repository (stoat#266): the one head a fresh worker may be sent to.</summary>
    public bool OnOwnBranch => HeadBranch is { Length: > 0 } head && OwnBranch is { Length: > 0 } own && head == own;
}

/// <summary>What a restarted runner takes back from the store for one node (stoat#262): whether the PR is its to look after, since when, and what
/// its budgets have spent.</summary>
/// <param name="LaunchedHere">The node's latest claim is this runner identity's, on an issue in this checkout's repository.</param>
/// <param name="Since">When that claim was taken: what "merged since" is counted from in the resume's prompt.</param>
public record RebuiltFollowUp(bool LaunchedHere, DateTimeOffset? Since, int Used, int Rebases, IReadOnlySet<string> Spent);

/// <summary>
/// An agent's job is not over when its PR opens (stoat#129, #132), decided here, pure, like the rest of
/// <see cref="ChapterRun"/>. For an issue node whose agent this run launched and whose PR is open: a PR that conflicts
/// with its base (or is behind a base the repository requires it to be up to date with) or whose CI is red resumes that
/// same agent session, in its worktree, to rebase or fix it. After that, or when the agent pushed nothing, a person is called.
/// </summary>
/// <remarks>
/// <para>
/// Two budgets, by cause (stoat#262, design #248 case 1.1). A conflict or <c>behind</c> on a head the agent has not changed since the PR was
/// last mergeable, with PRs merged to its base since, is <see cref="Claims.FixCauses.BaseMoved"/>: someone else's merge did it. It spends
/// <c>--max-rebases</c> (default 5), one per pair of PR head and base tip, so each new merge buys one rebase and a busy base cannot loop. Everything
/// else is <see cref="Claims.FixCauses.Own"/> and spends <c>--max-fix-attempts</c> (default 2), once per head. Both are kept on the node's claim
/// stream (<see cref="Claims.FixAttemptReported"/>), so a restarted runner starts from them (<see cref="Rebuild"/>).
/// </para>
/// <para>
/// A landing node (stoat#261: done, its PR still open) is followed up like one in <c>pr-open</c>: its dependents wait on that PR.
/// </para>
/// </remarks>
/// <remarks>
/// <para>
/// A conflict is looked at before CI: a red run on a branch that cannot merge says little, and the rebase changes the
/// head anyway. Nothing is decided without the head commit (an older server, a PR not swept yet): the bound is per head,
/// so a resume with no head to spend it on could not be bounded.
/// </para>
/// <para>
/// ⚠️ The runner never fixes anything itself: it never resolves a conflict, never merges a manual-review PR, never touches
/// a test. It only hands the problem back to the agent that made the PR, and then to a person. When that agent cannot be resumed, a rebase on
/// the runner's OWN branch goes to a fresh <c>resolve</c> worker (stoat#266); nobody is ever sent to push to a branch the runner did not name.
/// A person's reply on the <c>fix</c> callout is the one thing that buys an attempt past a budget (stoat#263).
/// </para>
/// </remarks>
public static class FollowUps
{
    public const int DefaultMaxAttempts = 2;

    /// <summary>Rebases another PR's merge may cost a node before a person is called (stoat#262), one per PR head and base tip.</summary>
    public const int DefaultMaxRebases = 5;

    /// <summary>How long an agent may hold a red or conflicting PR without pushing before it counts as stalled (stoat#143).</summary>
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromMinutes(20);

    public static string KeyFor(string pullRequest, string headSha) => Claims.FixKeys.For(pullRequest, headSha);

    /// <summary>
    /// Whose problem a PR's trouble is (stoat#262), pure. <see cref="Claims.FixCauses.BaseMoved"/> when it needs a rebase (a conflict, <c>behind</c>)
    /// on a head the agent has not changed since GitHub last called the PR mergeable, and PRs merged to its base since: someone else's merge did
    /// it. Anything else is <see cref="Claims.FixCauses.Own"/>: a new head it pushed, red CI, an owed gate, or a conflict on a head never seen
    /// mergeable (which includes one a restarted runner has not yet seen mergeable: the smaller budget, never a loop).
    /// </summary>
    /// <param name="rebase">The PR needs a rebase for another reason the runner found (behind the base's tip, main green again); by default a
    /// conflict or <c>behind</c>.</param>
    public static string CauseOf(PullRequestView pr, string? lastMergeableHead, IReadOnlyList<PullRequestView> mergedSince, bool? rebase = null)
        => (rebase ?? (pr.Conflicts || pr.Behind)) && pr.HeadSha is { } head && head == lastMergeableHead && mergedSince.Count > 0
            ? Claims.FixCauses.BaseMoved
            : Claims.FixCauses.Own;

    /// <summary>
    /// The PRs merged to <paramref name="pr"/>'s base in its repository after <paramref name="since"/>, oldest first, one each: the likely cause of
    /// a conflict, named in the resume's prompt, and what <see cref="CauseOf"/> reads as the base having moved.
    /// </summary>
    /// <param name="pullRequest">"owner/repo#n" of <paramref name="pr"/>.</param>
    public static IReadOnlyList<PullRequestView> MergedSince(IEnumerable<PullRequestView> prs, string pullRequest, PullRequestView pr, DateTimeOffset since)
    {
        var repo = pullRequest[..pullRequest.LastIndexOf('#')];
        return prs
            .Where(x => x.State == "merged" && x.MergedAt > since && x.Base == pr.Base && x.Number != pr.Number
                        && x.Url.StartsWith($"https://github.com/{repo}/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.MergedAt)
            .DistinctBy(x => x.Number)
            .ToList();
    }

    /// <summary>The base tip a base-moved rebase is spent on: the newest merge to the base, by its merge commit, else its number.</summary>
    public static string? BaseTipOf(IReadOnlyList<PullRequestView>? mergedSince)
        => mergedSince is { Count: > 0 } merged ? merged[^1].MergeCommit ?? $"#{merged[^1].Number}" : null;

    /// <summary>A node whose open PR the runner follows up: an issue with its PR open, or one landing (stoat#261: done, its PR still open), whose
    /// dependents wait on that PR.</summary>
    public static bool Follows(RunnerNode node)
        => node.Kind == "issue" && (node.Status == "pr-open" || node.Status == "done" && (node.OpenPrs > 0 || (node.Prs ?? []).Any(x => x.IsOpen)));

    /// <summary>
    /// What a restarted runner takes back for <paramref name="node"/> (stoat#262), pure, the way the resume line is rebuilt (stoat#230): the PR is
    /// still its to look after when the node's latest claim is this runner identity's and the node is an issue in this checkout's repository; and
    /// its budgets are what the store kept, never zero.
    /// </summary>
    public static RebuiltFollowUp Rebuild(RunnerNode node, string agentIdentity, string? projectRepository)
    {
        var launched = node.Kind == "issue" && node.LastClaimAgent == agentIdentity
            && (projectRepository is null || string.Equals(node.Repo, projectRepository, StringComparison.OrdinalIgnoreCase));
        var budget = node.FixBudget;
        return new RebuiltFollowUp(launched, launched ? node.LastClaimAt : null, budget?.Fix?.Used ?? 0, budget?.Rebase?.Used ?? 0,
            (budget?.Spent ?? []).ToHashSet(StringComparer.Ordinal));
    }

    /// <param name="stallAfter">An alive agent with the problem in hand this long and no push is stalled (stoat#143): it is
    /// restarted once, then a person is called. Null: never judged stalled.</param>
    /// <param name="maxRebases">The rebase budget for <see cref="Claims.FixCauses.BaseMoved"/> (stoat#262); <paramref name="maxAttempts"/> is the
    /// agent's own.</param>
    public static FollowUpDecision Decide(RunnerNode node, FollowUpState state, int maxAttempts, TimeSpan? stallAfter = null, int maxRebases = DefaultMaxRebases)
    {
        if (!Follows(node) || node.Repo is null || !state.LaunchedHere) return FollowUpDecision.Nothing;

        // One open PR is the agent's; two are a person's to choose between, which merge-on-green already says.
        var open = (node.Prs ?? []).Where(x => x.IsOpen).ToList();
        if (open.Count != 1) return FollowUpDecision.Nothing;

        var pr = open[0];
        if (pr.HeadSha is null) return FollowUpDecision.Nothing;

        var pullRequest = $"{node.Repo}#{pr.Number}";
        var @base = pr.Base ?? "its base";

        // Red because main is (stoat#143): every PR cut from it fails the same check, and none can fix it alone. Nothing is
        // resumed; once main is green the PR is rebased so its CI runs against the fix.
        if (!pr.Conflicts && pr.RedOnBase)
            return new FollowUpDecision(InHand: $"{pr.BaseRed!.Describe()}, not #{pr.Number} — waiting on a fix there", BaseRed: pr.BaseRed);

        var untested = !pr.Conflicts && !pr.Behind && state.BehindBy is > 0;
        var gate = OwedGate(node);
        FollowUpKind? kind = pr.Conflicts || pr.Behind || untested ? FollowUpKind.Rebase
            : pr.CiFailing ? (state.HeldForBase ? FollowUpKind.Rebase : FollowUpKind.FixCi)
            : gate is not null ? FollowUpKind.FixGate
            // With CI off a conflict resolution waits for the commit gate on its head (stoat#268); its agent is the one to run it.
            : pr.ResolvedUntested && node.CiOff is not null ? FollowUpKind.TestResolution
            : null;
        if (kind is not { } why) return FollowUpDecision.Nothing;

        string? said = untested
            ? $"#{pr.Number} was never tested against {@base}'s latest ({state.BehindBy} commit{(state.BehindBy == 1 ? "" : "s")} behind)"
            : why == FollowUpKind.Rebase && !pr.Conflicts && !pr.Behind && state.HeldForBase
                ? $"#{pr.Number} went red with {@base}, which is green again"
                : null;
        if (why == FollowUpKind.FixGate) said = $"{gate!.Sentence} on #{pr.Number}";
        if (why == FollowUpKind.TestResolution)
        {
            said = $"#{pr.Number} was {pr.Untested ?? "resolved, not tested"}";
            gate = node.CiOff!.Gate is { } commitGate ? node.LocalGates?.FirstOrDefault(x => x.Name == commitGate) : null;
            if (gate is null)
                return new FollowUpDecision(NeedsPerson: $"{said}, and with CI off and no commit gate declared nothing can test it — a person tests it");
            if (gate.State == Gates.LocalGateStates.Running) return new FollowUpDecision(InHand: $"{said}: {gate.Sentence}");
        }
        var problem = said ?? ProblemOf(why, pr);

        // Whose problem it is, and so which budget it spends (stoat#262): another PR's merge moving the base is not the agent's doing, and a
        // busy base must neither spend the agent's own fixes nor rebase the same head onto the same tip twice.
        var cause = CauseOf(pr, state.LastMergeableHead, state.MergedSince ?? [], why == FollowUpKind.Rebase);
        var baseMoved = cause == Claims.FixCauses.BaseMoved;
        var tip = baseMoved ? BaseTipOf(state.MergedSince) : null;
        var key = Claims.FixKeys.For(pullRequest, pr.HeadSha, tip);
        var (used, max) = baseMoved ? (state.Rebases, maxRebases) : (state.Used, maxAttempts);

        // The agent is on it, or just came off it and its push may not have been swept yet. Alive with no push for too long is
        // not "fixing it" (stoat#143): it is restarted once, in its own session, then a person is called.
        if (state.Busy)
        {
            if (stallAfter is { } after && state is { Alive: true, InHandFor: { } held } && held >= after && state.CanResume)
            {
                var minutes = (int)held.TotalMinutes;
                return state.Resumed.Contains(key)
                    ? new FollowUpDecision(NeedsPerson: $"{problem}: its agent was restarted on {shortSha(pr.HeadSha)} and has gone {minutes} minutes with no push again — stalled on the fix, needs a person")
                    : new FollowUpDecision(new FollowUp(node.Id, why, pullRequest, pr, used, max,
                        $"{problem}, and its agent has gone {minutes} minutes with no push — stalled on the fix", Restart: true, Gate: gate, CiOff: node.CiOff,
                        Cause: cause, BaseTip: tip));
            }

            return new FollowUpDecision(InHand: $"{problem} — its agent is {(why == FollowUpKind.Rebase ? "rebasing" : "fixing it")}");
        }

        // An agent that cannot be resumed (codex or gemini, its worktree gone, another machine): a rebase on the runner's OWN branch goes to a fresh
        // `resolve` worker checked out at that branch (stoat#266). Never a branch a person made, a fork's, or one not known here: the runner sends
        // nobody to push where it did not name, and it never resolves anything itself.
        var fresh = false;
        if (!state.CanResume)
        {
            if (why != FollowUpKind.Rebase)
                return new FollowUpDecision(NeedsPerson: $"{problem}, and this run's launcher cannot resume the agent that opened it — needs a person");
            if (!state.OnOwnBranch)
                return new FollowUpDecision(NeedsPerson: $"{problem}, and this run cannot resume the agent that opened it; "
                    + (state.HeadBranch is { Length: > 0 } head ? $"its head branch '{head}'" : "its head branch, not known here or on a fork,")
                    + $" is not the runner's own{(state.OwnBranch is { } own ? $" '{own}'" : "")}, so no worker is sent to it — needs a person");
            fresh = true;
        }

        // A person's reply on the fix callout (stoat#263) is one more attempt, in the budget that ran out, and may be spent on a head the agent was
        // already resumed on. Nothing else lifts either bound.
        if (state.Granted is not { } granted)
        {
            if (state.Resumed.Contains(key))
                return new FollowUpDecision(NeedsPerson: baseMoved
                    ? $"{problem}: its agent was resumed to rebase {shortSha(pr.HeadSha)} onto {shortSha(tip!)} and pushed nothing new — needs a person"
                    : $"{problem}: its {(fresh ? "resolve worker was sent" : "agent was resumed")} on {shortSha(pr.HeadSha)} and pushed nothing new — needs a person");

            if (used >= max)
                return new FollowUpDecision(NeedsPerson: baseMoved
                    ? $"{problem} after other PRs merged, and its {used} rebase{(used == 1 ? "" : "s")} (--max-rebases) are spent — needs a person"
                    : $"{problem} after {used} fix attempt{(used == 1 ? "" : "s")} — needs a person");

            return new FollowUpDecision(new FollowUp(node.Id, why, pullRequest, pr, used + 1, max, said, Gate: gate, CiOff: node.CiOff,
                Cause: cause, BaseTip: tip, Fresh: fresh));
        }

        return new FollowUpDecision(new FollowUp(node.Id, why, pullRequest, pr, used + 1, Math.Max(max, used + 1), said, Gate: gate, CiOff: node.CiOff,
            Cause: cause, BaseTip: tip, Fresh: fresh, Brief: granted.Brief, GrantedBy: granted.By));
    }

    /// <summary>
    /// Why a person's reply on <paramref name="node"/>'s <c>fix</c> callout cannot re-drive it now (stoat#263), or null when it can: what
    /// <see cref="Decide"/> answers with the grant in hand, so the acknowledgement and the resume can never disagree.
    /// </summary>
    public static string? WhyNotGrant(RunnerNode node, FollowUpState state, int maxAttempts, int maxRebases = DefaultMaxRebases)
    {
        if (state.Busy) return $"an agent is on '{node.Id}' right now";
        var decision = Decide(node, state with { Granted = new FixGrant("a person", "") }, maxAttempts, null, maxRebases);
        return decision.Resume is not null
            ? null
            : decision.NeedsPerson ?? decision.InHand ?? $"nothing on '{node.Id}''s pull request needs its agent any more";
    }

    /// <summary>The commit gate the agent still owes on its PR's head (stoat#189), first by name. A gate only the primary checkout can run is not an agent's, and a running one is in hand.</summary>
    public static Gates.LocalGateView? OwedGate(RunnerNode node)
        // With CI off (stoat#224) a worker runs the part of the gate its change needs, by hand, so the whole gate is owed by nobody.
        => node.CiOff is not null ? null : node.LocalGates?.FirstOrDefault(x => x is { Role: Gates.RepositoryGateRoles.Commit, Primary: false } && x.State is not (Gates.LocalGateStates.Passed or Gates.LocalGateStates.Running));

    /// <summary>"CI red on #585 (test)", "#587 conflicts with main", "#587 is behind main".</summary>
    public static string ProblemOf(FollowUpKind kind, PullRequestView pr)
    {
        var @base = pr.Base ?? "its base";
        if (kind == FollowUpKind.TestResolution) return $"#{pr.Number} was {pr.Untested ?? "resolved, not tested"}";
        if (kind == FollowUpKind.Rebase)
            return pr.Conflicts ? $"#{pr.Number} conflicts with {@base}" : $"#{pr.Number} is behind {@base}, which it must be up to date with to merge";

        // The failing test, when the check's annotations name it (stoat#143): a person reading "test" goes to a 2,000-line log.
        var tests = pr.FailingTests is { Count: > 0 } named ? $": {string.Join(", ", named.Take(3))}{(named.Count > 3 ? ", …" : "")}" : "";
        return pr.FailingChecks.Count > 0
            ? $"CI red on #{pr.Number} ({string.Join(", ", pr.FailingChecks.Take(5))}{(pr.FailingChecks.Count > 5 ? ", …" : "")}{tests})"
            : $"CI red on #{pr.Number}{tests}";
    }

    private static string shortSha(string sha) => sha.Length > 7 ? sha[..7] : sha;

    /// <summary>
    /// What the resumed agent is told (stoat#129, #132). It resumes its own session, so it already knows the issue, the
    /// worktree and the branch; this says what changed, what to do about it, and where its job ends now.
    /// </summary>
    /// <param name="mergedSince">PRs that merged to the same base while this one was open, "#583", newest last: the likely
    /// cause of a conflict, named so the agent reads what they changed rather than guessing.</param>
    public static string Prompt(FollowUp followUp, string worktree, string branch, IReadOnlyList<string> mergedSince)
    {
        var (repo, number) = (followUp.PullRequest[..followUp.PullRequest.LastIndexOf('#')], followUp.Pr.Number);
        var @base = followUp.Pr.Base ?? "the default branch";
        var budget = followUp.BaseMoved
            ? $"Other pull requests merged to {@base} after {(followUp.Fresh ? "it" : "yours")} was mergeable, so this rebase is not counted against {(followUp.Fresh ? "its" : "your")} fixes: it is rebase {followUp.Attempt} of {followUp.MaxAttempts}; after that a person is called."
            : $"This is fix attempt {followUp.Attempt} of {followUp.MaxAttempts}; after that a person is called.";
        var head = followUp.Restart
            ? $"Your pull request #{number} in {repo} (branch {branch}, worktree {worktree}) still needs you, and you were stopped: "
              + $"{followUp.Problem}. You are resumed in this same session to finish it; if you are stuck, say so to a person rather than wait."
            // stoat#266: the agent that opened it cannot be resumed, so a fresh worker starts at the PR's head, knowing nothing yet.
            : followUp.Fresh
                ? $"You are a resolve worker for coordination plan node '{followUp.NodeId}': pull request #{number} in {repo} needs a rebase ({followUp.Problem}). "
                  + $"The agent that opened it cannot be resumed, so you start fresh, in a worktree checked out at the PR's head branch {branch}: {worktree}. "
                  + $"Read the PR and the issue it closes first (gh pr view {number} --repo {repo}), so you know what its change is for. {budget}"
                : $"Your pull request #{number} in {repo} (branch {branch}, worktree {worktree}) needs you again"
                  + (followUp.Why is { } why ? $": {why}" : "")
                  + $". {budget}";

        // stoat#263: a person read why the runner stopped and gave one more attempt; their words are the brief for it.
        if (followUp.Brief is { Length: > 0 } brief)
            head += $"\n{followUp.GrantedBy ?? "A person"} read why the runner stopped and gave you this one more attempt. Their words are your brief for it:\n<brief>\n{brief.Trim()}\n</brief>";

        var what = followUp.Kind == FollowUpKind.TestResolution
            ? $"""
               CI is off in this repository, so nothing tests a conflict resolution: your PR's head {(followUp.Pr.HeadSha is { } sha ? shortSha(sha) : "")} resolved a conflict and has not been tested.
               Run the repository's commit gate on that head, and do nothing else: {followUp.Gate!.Rerun}
               A run of only what the resolution touched counts too, recorded under the same step: {followUp.Gate.Rerun.Replace("stoat gate run ", "stoat gate exec ", StringComparison.Ordinal)} -- <the scoped command>
               Change no code for this. If it fails, stop and tell a person exactly what failed, rather than fixing it here.
               """
            : followUp.Kind == FollowUpKind.FixGate
            ? $"""
               The repository's commit gate has not passed on your PR's head: {followUp.Gate!.Sentence}.
               Fix what it found on this branch, commit and push, then run it on that commit, which records the commit it ran on: {followUp.Gate.Rerun}
               Run it again after any further commit or rebase. Never edit, skip or loosen a test just to make it pass.
               """
            : followUp.Kind == FollowUpKind.Rebase
            ? $"""
               It {(followUp.Pr.Conflicts ? "conflicts with" : followUp.Pr.Behind ? "is behind" : "must be rebased onto")} {@base}{(mergedSince.Count > 0 ? $", after {string.Join(", ", mergedSince)} merged there" : "")}.
               Rebase it: git fetch origin && git rebase origin/{@base}. Read what landed (gh pr view <n> for each PR named above) before resolving anything.
               Keep BOTH sides' intent: theirs is merged work, yours is this issue. Never drop their change to make yours apply.
               Generated files (contracts, generated TypeScript, lock files, snapshots) are REGENERATED with the repository's own
               generator after the rebase, never hand-merged. Then re-run the tests, and push with git push --force-with-lease.
               If the two sides disagree about behaviour (a design conflict, not a textual one), do not pick a winner: ask a person.
               """
               + (followUp.Fresh
                   ? $"""

                      Push ONLY to {branch}, the pull request's own head: git push --force-with-lease origin {branch}.
                      Never push any other branch, never open a new pull request, never merge, and change nothing beyond the rebase.
                      """
                   : "")
            : $"""
               Its CI is red{(followUp.Pr.FailingChecks.Count > 0 ? $": {string.Join(", ", followUp.Pr.FailingChecks)}" : "")}{(followUp.Pr.FailingTests is { Count: > 0 } tests ? $" — failing: {string.Join(", ", tests)}" : "")}.
               Read the failure first: gh pr checks {number} --repo {repo}, then gh run view <run-id> --repo {repo} --log-failed.
               Fix the cause on this branch, re-run the tests locally, commit and push. Never edit, skip or loosen a test just to make it pass.
               If the failure is genuinely unrelated to your change (flaky, infrastructure), re-run the failed jobs ONCE
               (gh run rerun <run-id> --repo {repo} --failed) and say so in a PR comment with the evidence: the error, and why it is not yours.
               """;

        return $"""
            {head}
            {what}
            {(followUp.Kind is FollowUpKind.FixGate or FollowUpKind.TestResolution ? "See it pass, and the PR mergeable, before you finish."
                : followUp.CiOff is not null ? "Re-run the tests your change needs, and see the PR mergeable, before you finish."
                : $"Then wait for CI on the new head (gh pr checks {number} --repo {repo} --watch) and see it green and the PR mergeable before you finish.")}
            {(followUp.CiOff is { } off ? CiOffWatch(off) : WatchItThrough)}
            """;
    }

    /// <summary>
    /// An issue agent's job does not end at "PR open" (stoat#129, #132): the sentence every issue prompt and every resume
    /// carries. Pinned by <c>RunPlanPromptTests</c>.
    /// </summary>
    /// <summary>What a worker is told about its PR once it is open: watch CI through, or, with the repository's CI off on purpose (stoat#224),
    /// prove the change locally and stop at the open PR.</summary>
    public static string Watch(RunnerNode node) => node.CiOff is { } off ? CiOffWatch(off) : WatchItThrough;

    public static string CiOffWatch(Repositories.CiOffView off)
    {
        var gate = off.GateCommand is { } command
            ? $"the repository's commit gate is `{command}` ({off.Gate}). Run only the part of it your change needs, never the whole of a long gate."
              + (off.Scope is { } scope ? "\n  How to run only what a change needs:\n" + string.Join("\n", scope.Split('\n').Select(x => $"    {x}")) : "")
            : "run the test project(s) that cover the code you changed, never the whole suite.";
        return $"""
            CI is OFF on purpose in this repository{(off.Reason is { Length: > 0 } why ? $" ({why})" : "")}: no checks will run on your pull request.
            Do not wait for checks, and do not try to trigger, approve or fix the workflows.
            Prove the change locally before you push: {gate}
            Say in a PR comment exactly what you ran and its result, then leave the PR open and finish.
            - Conflicts with the default branch: rebase onto it, keep both sides' intent, regenerate generated files rather than hand-merging
              them, re-run the tests, and push with --force-with-lease.
            - Anything you cannot resolve: ask a person, with exactly what is needed, rather than exiting quietly.
            """;
    }

    public const string WatchItThrough =
        """
        Your work is NOT done when the pull request opens. Wait for its CI (gh pr checks <n> --watch) and keep it green and mergeable:
        - CI red: read the failure, fix it on the same branch and push. If it is genuinely unrelated or flaky, re-run the failed jobs
          once and say so in a PR comment with the evidence. Never edit or skip a test to make it pass.
        - Conflicts with the default branch (gh pr view <n> --json mergeable says CONFLICTING): rebase onto it, keep both sides' intent,
          regenerate generated files rather than hand-merging them, re-run the tests, and push with --force-with-lease.
        - Anything you cannot resolve (a design conflict between two PRs, a failure you cannot explain): ask a person, with exactly
          what is needed, rather than exiting quietly.
        """;
}
