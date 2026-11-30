using System.Text;
using System.Text.RegularExpressions;
using JasperFx.Events;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Runner;
using Wolverine.Persistence;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Plans;

/// <summary>
/// Add the fix node for a default branch a node's merge turned red (stoat#260, design #248 3.3), and link the nodes whose open PRs it
/// holds. Built by <see cref="BaseFixes.Propose"/> from the plan's status, so a runner and a person's button add the same node.
/// </summary>
/// <param name="FromAgent">A runner's (or an agent's) proposal: refused if it would put the node on merge-on-green.</param>
public record ProposeBaseFix(string Slug, NodeSpec Node, string Repo, string Branch, string Commit, string BrokenBy, IReadOnlyList<string> Hold,
    string By, bool FromAgent = false, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A proposer takes back its own untouched base-fix proposal once the branch is green another way (stoat#260, decision 9).</summary>
public record WithdrawBaseFix(string Slug, string NodeId, string Why, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A base-fix proposal on its node's status (stoat#260).</summary>
/// <param name="BrokenBy">The node, in the same plan, whose merge turned the branch red.</param>
/// <param name="Touched">Someone other than its proposer changed, bound, approved, linked or noted it: its proposer never withdraws it.</param>
/// <param name="Resolved">The branch is green again, or went green and red again at another commit, as the sweep last saw it: the red this
/// node was proposed for is over. False while the sweep has not seen the branch.</param>
public record BaseFixView(string Repo, string Branch, string Commit, string BrokenBy, string ProposedBy, DateTimeOffset ProposedAt, bool Touched,
    string? TouchedBy, bool Resolved);

/// <summary>The merging agent's session a base fix resumes, and the worktree it ran in, which is where it is resumed (stoat#260, decision 10).</summary>
public record BaseFixResume(string Session, string Worktree, string BrokenBy);

/// <summary>What <see cref="BaseFixes.Propose"/> answers: the command to send, the fix that already exists, or why not.</summary>
public record BaseFixProposalResult(ProposeBaseFix? Command, string? Existing, string? Refusal);

/// <summary>
/// The fix node for a red default branch (stoat#260, design #248 3.3-3.6, decisions 8-11). Pure: the node, its brief, which nodes wait on
/// it, and the runner's decisions about proposing, withdrawing and resuming. The runner and the endpoints are orchestration only.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One node per repository and red-since commit, <c>{node}-fix-{branch}</c>, unbound, manual review, no go-ahead. Its brief carries
/// <see cref="BaseBreaks.Marker"/>, which stops a second proposal and takes away the <c>fix-base</c> need (stoat#259).</item>
/// <item>Only nodes whose open PR is held <see cref="PullRequestView.RedOnBase"/> wait on it (decision 11). A node that has not started does
/// its work on a red main; its PR is held and rebased by the rule that exists (3.5).</item>
/// <item>A runner withdraws only its own proposal, and only while it is unbound, unapproved, unclaimed and untouched (decision 9).</item>
/// <item>Stoat never reverts a merge (3.6). The brief says a person may.</item>
/// </list>
/// </remarks>
public static partial class BaseFixes
{
    /// <summary>How a runner signs what it proposes: <c>runner:{agent}</c>.</summary>
    public const string RunnerPrefix = "runner:";

    public static string RunnerBy(string agent) => $"{RunnerPrefix}{agent}";

    /// <summary><c>{node}-fix-{branch}</c>, the branch made a node id's kebab, with <c>-2</c>, <c>-3</c>… when it is taken.</summary>
    public static string IdFor(string brokenBy, string branch, IEnumerable<string> taken)
    {
        var slug = NotKebab().Replace(branch.ToLowerInvariant(), "-").Trim('-');
        var id = $"{brokenBy}-fix-{(slug.Length > 0 ? slug : "base")}";
        var used = taken.ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(id)) return id;

        for (var n = 2; ; n++)
        {
            if (!used.Contains($"{id}-{n}")) return $"{id}-{n}";
        }
    }

    public static string Title(BrokeBaseView red) => $"Fix {red.Branch}: red since {shortSha(red.Commit)} after #{red.Pr}";

    /// <summary>The fix node's brief: what fails, the merge that turned it red, where to fix it, never a revert, the workflow-scope note, the marker.</summary>
    public static string Brief(BrokeBaseView red, string brokenBy)
    {
        var text = new StringBuilder();
        text.AppendLine($"`{red.Branch}` in {red.Repo} has been red since {shortSha(red.Commit)}, the merge of [#{red.Pr}]({red.Url}) for `{brokenBy}`.");
        text.AppendLine();
        if (red.Checks.Count > 0) text.AppendLine($"Failing checks: {string.Join(", ", red.Checks.Select(x => $"`{x}`"))}.");
        if (red.Tests.Count > 0) text.AppendLine($"Failing tests: {string.Join(", ", red.Tests.Take(20).Select(x => $"`{x}`"))}.");
        if (red.Checks.Count > 0 || red.Tests.Count > 0) text.AppendLine();
        text.AppendLine($"Fix it on `{red.Branch}` in a new PR; do not revert #{red.Pr} unless a person says so.");
        text.AppendLine();
        text.AppendLine("A fix that only changes `.github/workflows` needs a token with the `workflow` scope to push. If the push is refused for that, " +
                        "ask a person (ask_person) rather than working around it or giving up quietly.");
        text.AppendLine();
        text.Append(BaseBreaks.Marker(red.Repo, red.Commit));
        return PlanParser.NormalizeBrief(text.ToString())!;
    }

    /// <summary>The nodes of this plan, in <paramref name="repo"/>, whose open PR is red only because the base is: what waits on the fix
    /// (decision 11). Nothing that has not started, and nothing whose PR is red on its own account.</summary>
    public static IReadOnlyList<string> Held(IEnumerable<NodeStatusView> nodes, string repo)
        => nodes
            .Where(x => string.Equals(x.Repository, repo, StringComparison.OrdinalIgnoreCase)
                        && (x.Prs ?? []).Any(pr => pr.IsOpen && pr.RedOnBase))
            .Select(x => x.Id)
            .ToList();

    /// <summary>
    /// The node a person's button or a runner adds for <paramref name="nodeId"/>'s red, or the fix that already exists, or why not.
    /// </summary>
    public static BaseFixProposalResult Propose(PlanStatusView status, string nodeId, string by, bool fromAgent, string? relayedBy = null)
    {
        var broken = status.Nodes.FirstOrDefault(x => x.Id == nodeId);
        if (broken is null) return new BaseFixProposalResult(null, null, $"plan '{status.Slug}' has no node '{nodeId}'");
        if (broken.BrokeBase is not { } red)
            return new BaseFixProposalResult(null, null,
                $"'{nodeId}' did not turn its repository's default branch red, or that branch is green again: there is nothing to fix");
        if (red.FixNode is { } existing) return new BaseFixProposalResult(null, existing, null);

        var id = IdFor(nodeId, red.Branch, status.Nodes.Select(x => x.Id));
        var spec = new NodeSpec
        {
            Id = id,
            Kind = "issue",
            Title = Title(red),
            Repo = red.Repo,
            Merge = "manual-review",
            Brief = Brief(red, nodeId)
        };

        var hold = Held(status.Nodes.Where(x => x.Id != nodeId), red.Repo);
        return new BaseFixProposalResult(new ProposeBaseFix(status.Slug, spec, red.Repo, red.Branch, red.Commit, nodeId, hold, by, fromAgent, relayedBy),
            null, null);
    }

    /// <summary>The view of <paramref name="proposal"/> on its node's status.</summary>
    public static BaseFixView View(BaseFixProposal proposal, (DefaultBranchHealth Health, BaseRedView? Red)? branch)
        => new(proposal.Repo, proposal.Branch, proposal.Commit, proposal.BrokenBy, proposal.By, proposal.At, proposal.Touched, proposal.TouchedBy,
            Resolved(proposal, branch));

    /// <summary>
    /// The red a proposal was for is over: the sweep sees the branch green, or red again at another commit it saw the branch TURN on (so it was
    /// green between). A branch still red after a restart, whose red-since is only the latest commit, is not over: nothing says it went green.
    /// </summary>
    public static bool Resolved(BaseFixProposal proposal, (DefaultBranchHealth Health, BaseRedView? Red)? branch)
        => branch is { Health: { } health } known
           && string.Equals(health.Branch, proposal.Branch, StringComparison.Ordinal)
           && (known.Red is null
               || known.Red is { Turned: true, Since: { } since } && !string.Equals(since, proposal.Commit, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------- the runner's decisions

    /// <summary>
    /// The nodes whose red this runner proposes a fix for (decision 8): a node that broke its default branch in THIS checkout's repository,
    /// with no fix yet, once per repository and red-since commit. A runner elsewhere leaves it to the runner in that repository.
    /// </summary>
    public static IReadOnlyList<string> ToPropose(IReadOnlyList<RunnerNode> nodes, string? projectRepository)
    {
        if (projectRepository is null) return [];

        return nodes
            .Where(x => x.BrokeBase is { FixNode: null } red && string.Equals(red.Repo, projectRepository, StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => (Repo: x.BrokeBase!.Repo.ToLowerInvariant(), Commit: x.BrokeBase.Commit.ToLowerInvariant()))
            .Select(x => x.First().Id)
            .ToList();
    }

    /// <summary>
    /// This runner's own proposals whose red is over, still exactly as it left them: unbound, unapproved, never claimed, touched by nobody,
    /// not done (decision 9). Anything a person touched stays.
    /// </summary>
    public static IReadOnlyList<string> ToWithdraw(IReadOnlyList<RunnerNode> nodes, string runnerBy)
        => nodes
            .Where(x => x.BaseFix is { Resolved: true, Touched: false } fix && string.Equals(fix.ProposedBy, runnerBy, StringComparison.OrdinalIgnoreCase)
                        && Untouched(x))
            .Select(x => x.Id)
            .ToList();

    /// <summary>Unbound, unapproved, never claimed, not done: the node as its proposer added it, as far as the status can tell.</summary>
    public static bool Untouched(RunnerNode node)
        => node.Ref is null && !node.Approved && node.ClaimedBy is null && node.LastClaimAgent is null && node.Status != "done";

    /// <summary>
    /// The session that merged the node a fix is for, and the worktree it ran in, when this runner can resume it there (decision 10, stoat#230's
    /// rules): the broken node's last claim was this runner identity's, with a session; the launcher can resume; nothing is running it or
    /// holding a live claim on it (a second process on one session is two writers); its worktree is on this machine; and the session's
    /// transcript is under THAT worktree's project directory, since Claude Code finds a session by the directory it ran in. Resumed anywhere
    /// else, <c>--resume</c> finds nothing and the attempt dies, so every one of these is checked before anything is claimed or launched, and a
    /// miss is a fresh worker, never a failed attempt. Null for a fresh worker.
    /// </summary>
    /// <param name="worktreeOf">A node's worktree path on this machine.</param>
    /// <param name="transcriptAt">Whether a session's transcript is where a resume run in that directory looks for it.</param>
    public static BaseFixResume? ResumeOf(RunnerNode fix, IReadOnlyList<RunnerNode> nodes, string agentIdentity, bool canResume,
        Func<string, string> worktreeOf, Func<string, bool> directoryExists, Func<string, string, bool> transcriptAt, IReadOnlySet<string> busy)
    {
        if (!canResume || fix.BaseFix is not { } proposal) return null;
        if (nodes.FirstOrDefault(x => x.Id == proposal.BrokenBy) is not { } broken) return null;
        if (broken.LastClaimSession is not { } session || broken.LastClaimAgent != agentIdentity) return null;
        if (broken.ClaimedBy is not null || busy.Contains(broken.Id)) return null;

        var worktree = worktreeOf(broken.Id);
        if (!directoryExists(worktree) || !transcriptAt(worktree, session)) return null;

        return new BaseFixResume(session, worktree, broken.Id);
    }

    /// <summary>The branch a resumed merging agent fixes the base on, in its own worktree: the fix node's branch, marked as the resume's, so a
    /// later fresh attempt can still cut the fix node's own branch in its own worktree.</summary>
    public static string ResumeBranch(string fixBranch) => $"{fixBranch}-resumed";

    /// <summary>The prompt's opening for a resumed merging agent: the change it knows turned the branch red, and where to fix it now.</summary>
    public static string ResumeOpening(BaseFixView fix, string worktree, string branch)
        => $"Your merge for '{fix.BrokenBy}' turned {fix.Branch} in {fix.Repo} red at {shortSha(fix.Commit)}. You know that change, so you are asked to " +
           $"fix it. Your worktree {worktree} is now on a new branch, {branch}, cut from origin/{fix.Branch}: fix it there and open a new PR. The plan " +
           "node for the fix is below.";

    private static string shortSha(string sha) => sha[..Math.Min(7, sha.Length)];

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotKebab();
}

/// <summary>
/// The base-fix decisions (stoat#260), as store-agnostic handlers over the plan's stream, validated like every structural edit
/// (<see cref="PlanHandler.Decide"/>).
/// </summary>
public static class BaseFixHandler
{
    public static async Task<PlanCommandResult> Handle(
        ProposeBaseFix command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var marker = BaseBreaks.Marker(command.Repo, command.Commit);
        if (command.Node.Brief?.Contains(marker, StringComparison.OrdinalIgnoreCase) != true)
            return PlanCommandResult.Refused($"a base fix's brief carries its red's marker ({marker})");

        // One fix per red, wherever it is (the marker is what stoat#259 reads): a second proposal appends nothing.
        if (plan.Nodes.Any(x => x.Brief?.Contains(marker, StringComparison.OrdinalIgnoreCase) == true)
            || (await plans.LoadAsync(ct)).All().Where(x => x.IsValid && x.Slug != plan.Slug)
                .Any(x => x.Document!.Nodes.Any(n => n.Brief?.Contains(marker, StringComparison.OrdinalIgnoreCase) == true)))
        {
            return new PlanCommandResult(plan, [], 0);
        }

        if (plan.Nodes.All(x => x.Id != command.BrokenBy)) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.BrokenBy}'");

        var errors = new List<string>();
        var node = PlanParser.BuildNode(command.Node, plan.Repos, errors);
        if (node is null || errors.Count > 0) return new PlanCommandResult(null, errors, 0);
        if (plan.Nodes.Any(x => x.Id == node.Id)) return PlanCommandResult.Refused($"node '{node.Id}' already exists in plan '{plan.Slug}'");
        if (command.FromAgent && PlanHandler.AgentAutoMerge([node], plan.Nodes) is { } refusal) return PlanCommandResult.Refused(refusal);

        List<object> events =
        [
            new NodeAdded(node, command.By, now),
            new BaseFixProposed(node.Id, command.Repo, command.Branch, command.Commit, command.BrokenBy, command.By, now, command.RelayedBy)
        ];
        foreach (var held in command.Hold.Distinct(StringComparer.Ordinal))
        {
            if (plan.Nodes.FirstOrDefault(x => x.Id == held) is { } waiting && !waiting.DependsOn.Contains(node.Id))
                events.Add(new DependencyAdded(held, node.Id, command.By, now));
        }

        return await PlanHandler.Decide(stream, plan, events, plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        WithdrawBaseFix command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, IObservationReader observations, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.BaseFixes.GetValueOrDefault(command.NodeId) is not { } fix)
            return PlanCommandResult.Refused($"'{command.NodeId}' is not a proposed base fix in plan '{plan.Slug}'");
        if (!string.Equals(fix.By, command.By, StringComparison.OrdinalIgnoreCase))
            return PlanCommandResult.Refused($"'{command.NodeId}' was proposed by {fix.By}: only its proposer withdraws it, and a person removes it like any node");
        if (fix.Touched)
            return PlanCommandResult.Refused($"{fix.TouchedBy} has touched '{command.NodeId}', so it stays: a runner never withdraws a base fix a person touched");

        var node = plan.Nodes.First(x => x.Id == command.NodeId);
        if (node.Issue is not null || node.PullRequest is not null) return PlanCommandResult.Refused($"'{command.NodeId}' is bound, so it stays");
        if (plan.Approvals.ContainsKey(command.NodeId)) return PlanCommandResult.Refused($"'{command.NodeId}' has a go-ahead, so it stays");
        if ((await observations.LoadAsync(ct)).Claims.Latest(plan.Slug, command.NodeId) is not null)
            return PlanCommandResult.Refused($"'{command.NodeId}' has been claimed, so it stays");

        var qualified = PlanRefs.Qualify(plan.Slug, command.NodeId);
        var elsewhere = (await plans.LoadAsync(ct)).All().Where(x => x.IsValid && x.Slug != plan.Slug)
            .SelectMany(x => x.Document!.Nodes.Where(n => n.DependsOn.Contains(qualified)).Select(n => PlanRefs.Qualify(x.Slug, n.Id)))
            .ToList();
        if (elsewhere.Count > 0) return PlanCommandResult.Refused($"'{command.NodeId}' is depended on from {string.Join(", ", elsewhere)}, so it stays");

        // Unlink first, then remove (the remove refuses a node with dependents), and say why on the plan.
        List<object> events = plan.Nodes.Where(x => x.DependsOn.Contains(command.NodeId))
            .Select(x => (object)new DependencyRemoved(x.Id, command.NodeId, command.By, now))
            .ToList();
        events.Add(new NodeRemoved(command.NodeId, command.By, now));
        events.Add(new PlanNoteAdded(null, $"Withdrew '{command.NodeId}', the proposed fix for {fix.Branch} in {fix.Repo} red since " +
                                           $"{fix.Commit[..Math.Min(7, fix.Commit.Length)]}: {command.Why}", null, command.By, now));

        return await PlanHandler.Decide(stream, plan, events, plans, ct);
    }
}
