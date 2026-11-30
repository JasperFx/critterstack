using System.Text;
using System.Text.RegularExpressions;
using JasperFx.Events;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Wolverine.Persistence;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Plans;

/// <summary>
/// Add the fix node for a default branch a node's merge turned red (stoat#260, design #248 3.3), and link the nodes whose open PRs it
/// holds. Built by <see cref="BaseFixes.Propose"/> from the plan's status, so a person's button and the lead's relay add the same node.
/// </summary>
/// <param name="FromAgent">An agent's proposal: refused if it would put the node on merge-on-green.</param>
public record ProposeBaseFix(string Slug, NodeSpec Node, string Repo, string Branch, string Commit, string BrokenBy, IReadOnlyList<string> Hold,
    string By, bool FromAgent = false, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A base-fix proposal on its node's status (stoat#260).</summary>
/// <param name="BrokenBy">The node, in the same plan, whose merge turned the branch red.</param>
/// <param name="Touched">Someone other than its proposer changed, bound, approved, linked or noted it.</param>
/// <param name="Resolved">The branch is green again, or went green and red again at another commit, as the sweep last saw it: the red this
/// node was proposed for is over. False while the sweep has not seen the branch.</param>
public record BaseFixView(string Repo, string Branch, string Commit, string BrokenBy, string ProposedBy, DateTimeOffset ProposedAt, bool Touched,
    string? TouchedBy, bool Resolved);

/// <summary>What <see cref="BaseFixes.Propose"/> answers: the command to send, the fix that already exists, or why not.</summary>
public record BaseFixProposalResult(ProposeBaseFix? Command, string? Existing, string? Refusal);

/// <summary>
/// The fix node for a red default branch (stoat#260). Pure: the node, its brief and which nodes wait on it. The endpoint and the
/// lead's relay are orchestration only.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One node per repository and red-since commit, <c>{node}-fix-{branch}</c>, unbound, manual review, no go-ahead. Its brief carries
/// <see cref="BaseBreaks.Marker"/>, which stops a second proposal and takes away the <c>fix-base</c> need (stoat#259).</item>
/// <item>Only nodes whose open PR is held <see cref="PullRequestView.RedOnBase"/> wait on it (decision 11). A node that has not started does
/// its work on a red main; its PR is held and rebased by the rule that exists (3.5).</item>
/// <item>Stoat never reverts a merge (3.6). The brief says a person may.</item>
/// </list>
/// </remarks>
public static partial class BaseFixes
{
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
    /// The node a person's button or the lead's relay adds for <paramref name="nodeId"/>'s red, or the fix that already exists, or why not.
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
}
