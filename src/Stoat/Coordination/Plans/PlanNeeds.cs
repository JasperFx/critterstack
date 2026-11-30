using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Plans;

/// <summary>One thing under an action: a repository to start a runner in, a node to look at.</summary>
/// <param name="Command">The exact command to run, when the action is one.</param>
/// <param name="Link">Where to do it, when that is somewhere else: a pull request.</param>
/// <param name="Holds">How many not-done nodes wait on the node (stoat#233): what a group's items are ranked by, so the ones that unblock most come first.</param>
/// <param name="Repository">The node's repository, spelled as its pill (stoat#237): three items titled "Pack --version/--feed" in a 13-repository plan are told
/// apart by it. Null for an item that names no node, or a node that names no repository.</param>
/// <param name="After">On a merge (stoat#267): the upstream PRs still open that this one should follow, <c>after #790 (weasel-tfm): this depends on it</c>
/// (<see cref="NodeStatusView.MergeOrder"/>'s words). Null when nothing upstream is open.</param>
public record PlanNeedItem(string Label, string? Node = null, string? Command = null, string? Link = null, int? Holds = null, string? Repository = null,
    string? After = null);

/// <summary>One kind of thing a plan needs from a person, with how many.</summary>
public record PlanNeed(string Kind, string Title, int Count, IReadOnlyList<PlanNeedItem> Items);

/// <summary>What a plan needs from a person (stoat#196), grouped by action.</summary>
/// <param name="Stalled">Work is waiting and nothing is running. Without this a plan that stopped looks the same as one between tasks.</param>
public record PlanNeedsView(bool Stalled, string Headline, IReadOnlyList<PlanNeed> Actions);

/// <summary>What a person can owe on one node (stoat#210). A filter reads these, so a kind is a promise. <c>start-runner</c> and <c>start-paused</c> are a repository's, not a node's.</summary>
public static class NodeNeeds
{
    public const string Question = "question";
    public const string GoAhead = "go-ahead";

    /// <summary>An open PR under <c>manual-review</c>. Never the policy alone, which is the default on most cards.</summary>
    public const string Merge = "merge";

    public const string Partial = "partial";

    /// <summary>A review node whose findings wait on a person to accept or reject (stoat#125), so a stance of <c>you</c> covers it (stoat#233).</summary>
    public const string Findings = "findings";

    public const string Person = "person";
    public const string Bump = "bump";
    public const string Bind = "bind";

    /// <summary>A real publish whose rehearsal landed (stoat#220): a person publishes it, and then the runner replays the pins.</summary>
    public const string Publish = "publish";

    /// <summary>A pin below what an upstream release in the plan needs (stoat#231): a version diamond, said before the release PR merges.</summary>
    public const string Align = "align";

    /// <summary>The node's own merge turned its repository's default branch red (stoat#259, <see cref="NodeStatusView.BrokeBase"/>), and no fix node
    /// exists yet: a person fixes it or adds the node that will. Gone once the branch is green or a node's brief carries the red's marker.</summary>
    public const string FixBase = "fix-base";

    /// <summary>In the order the panel lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Question, GoAhead, FixBase, Merge, Partial, Findings, Person, Publish, Bump, Align, Bind];
}

/// <summary>
/// Every action a person owes a plan, in one place (stoat#196). On <c>critterwatch-1-2</c>, seventeen nodes were ready, nothing was running, the one runner
/// read a calm <c>waiting</c>, and the answer was spread across cards: it took an agent reading <c>/status</c> and the source to say what to do next. Pure over
/// what the status already derived, so it can never disagree with the cards, and a lead agent reads the same answer a person does.
/// </summary>
public static class PlanNeeds
{
    public const string StalledHeadline = "Nothing is running. To continue:";
    public const string WorkingHeadline = "What this plan needs from you:";

    private const int MaxItems = 8;

    /// <param name="realizeIssues">The plan's runners create issues (stoat#193), so an unbound node wants a go-ahead rather than a bind.</param>
    public static PlanNeedsView? For(string plan, IReadOnlyList<NodeStatusView> own, IReadOnlyList<PlanRunnerRow> rows, bool realizeIssues = false)
    {
        var actions = new List<PlanNeed>();

        // Ranked by what each node holds behind it (stoat#233), most first, before MaxItems cuts the list: the go-ahead that unblocks 142 cards is
        // never the one left off. A stable sort, so equal ones keep the plan's order.
        var holds = own.Where(x => x.Holds > 0).ToDictionary(x => x.Id, x => x.Holds!.Value, StringComparer.Ordinal);
        var repositories = own.Where(x => x.Repository is not null).ToDictionary(x => x.Id, x => x.Repository!, StringComparer.Ordinal);

        // A group whose order is already decided (the merges, stoat#267) keeps it.
        void add(string kind, string title, IReadOnlyList<PlanNeedItem> items, bool ordered = false)
        {
            if (items.Count == 0) return;

            var stamped = items
                .Select(x => x.Node is { } node && holds.TryGetValue(node, out var held) ? x with { Holds = held } : x)
                .Select(x => x.Node is { } node && repositories.TryGetValue(node, out var repository) ? x with { Repository = repository } : x);
            var ranked = (ordered ? stamped : stamped.OrderByDescending(x => x.Holds ?? 0))
                .Take(MaxItems)
                .ToList();
            actions.Add(new PlanNeed(kind, title, items.Count, ranked));
        }

        IEnumerable<NodeStatusView> owing(string need) => own.Where(x => owes(x, need, realizeIssues));

        add(NodeNeeds.Question, "Answer a question", owing(NodeNeeds.Question)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        add("start-runner", "Start a runner", rows.Where(x => x.State is PlanRunnerRows.NoRunner or PlanRunnerRows.RunnerGone)
            .Select(x => new PlanNeedItem($"{x.Repository ?? "any checkout"} ({x.Ready} ready)", Command: StartCommand(plan, x.Repository))).ToList());

        add("start-paused", "Start a paused runner", rows.Where(x => x is { State: PlanRunnerRows.Paused, Ready: > 0 })
            .Select(x => new PlanNeedItem($"{x.Repository ?? "any checkout"} ({x.Ready} ready)")).ToList());

        add(NodeNeeds.GoAhead, "Give a go-ahead", owing(NodeNeeds.GoAhead)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        add(NodeNeeds.FixBase, "Fix a red default branch", owing(NodeNeeds.FixBase)
            .Select(x => new PlanNeedItem($"{x.Title}: {x.BrokeBase!.Describe()}", x.Id, Link: x.BrokeBase.Url)).ToList());

        // Upstream first (stoat#267), before MaxItems cuts the list: under manual review a person merging a dependent ahead of the PR it depends on is
        // exactly how weasel#792 made weasel#790 conflict. The order is MergeOrder's, stamped on the node; holds only for a node that predates it.
        add(NodeNeeds.Merge, "Merge", own.SelectMany(x => toMerge(x).Select(pr => (Node: x, Pr: pr)))
            .OrderBy(x => x.Node.MergeOrder?.Rank ?? int.MaxValue)
            .ThenByDescending(x => x.Node.Holds ?? 0)
            .Select(x => new PlanNeedItem($"#{x.Pr.Number}: {x.Node.Title}", x.Node.Id, Link: x.Pr.Url, After: x.Node.MergeOrder?.Words)).ToList(), ordered: true);

        add(NodeNeeds.Partial, "Accept or send back partial work", owing(NodeNeeds.Partial)
            .Select(x => new PlanNeedItem($"{x.Title} ({x.Partial?.Label ?? "partial"})", x.Id)).ToList());

        add(NodeNeeds.Findings, "Decide findings", owing(NodeNeeds.Findings)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        add(NodeNeeds.Person, "Ready for you", owing(NodeNeeds.Person)
            .Select(x => new PlanNeedItem(x.Unblocks > 0 ? $"{x.Title}: unblocks {x.Unblocks}" : x.Title, x.Id)).ToList());

        add(NodeNeeds.Publish, "Publish to the real feed", owing(NodeNeeds.Publish)
            .Select(x => new PlanNeedItem($"{x.Title} ({x.Ref}): its rehearsal '{x.RehearsedBy}' is packed", x.Id)).ToList());

        add(NodeNeeds.Bump, "Bump a package", owing(NodeNeeds.Bump)
            .Select(x => new PlanNeedItem($"{x.Title}: {x.BumpDue} has shipped", x.Id)).ToList());

        add(NodeNeeds.Align, "Align a version", owing(NodeNeeds.Align)
            .SelectMany(x => x.VersionSkew!.Select(w => new PlanNeedItem(w, x.Id))).ToList());

        add(NodeNeeds.Bind, "Bind an issue", owing(NodeNeeds.Bind)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        var working = rows.Any(x => x.State == PlanRunnerRows.Running) || own.Any(x => x.ClaimHealth == Sessions.ClaimHealth.Held) || own.Any(x => x.Status == "running");
        var waiting = own.Any(x => x.Ready && x.Status != "done");

        if (actions.Count == 0 && (working || !waiting)) return null;

        var stalled = !working && waiting;
        return new PlanNeedsView(stalled, stalled ? StalledHeadline : WorkingHeadline, actions);
    }

    /// <summary>
    /// What a person owes on this one node (stoat#210): the panel's answer, node by node, with nothing cut off. <see cref="For"/> stops listing at
    /// <see cref="MaxItems"/>, and <c>critter-stack-net11</c> has 11 go-aheads and shows 8, so a filter built on that list would lose three.
    /// </summary>
    public static IReadOnlyList<string> Of(NodeStatusView node, bool realizeIssues = false)
        => NodeNeeds.All.Where(need => owes(node, need, realizeIssues)).ToArray();

    private static bool owes(NodeStatusView node, string need, bool realizeIssues) => need switch
    {
        NodeNeeds.Question => node.Question is not null && node.QuestionRoute != Leads.QuestionRoutes.Lead,
        NodeNeeds.GoAhead => node.Launch?.Reason == LaunchReasons.GoAhead,
        NodeNeeds.FixBase => node.BrokeBase is { FixNode: null },
        NodeNeeds.Merge => toMerge(node).Any(),
        NodeNeeds.Partial => node.Status == "partial",
        // A red gate's findings too (stoat#270): its worker's diagnosis, a person's to accept into fix work or reject.
        NodeNeeds.Findings => node is { Kind: "review" or "test-run-gate", Status: "findings" },
        NodeNeeds.Person => node is { ForPerson: true, Ready: true } && node.Status != "done",
        NodeNeeds.Publish => node is { Kind: "publish", RehearsedBy: not null, Ready: true } && node.Status != "done",
        // A pin a rehearsal feeds is the runner's to move (stoat#218), and one another node moves is that node's (stoat#226): neither is a person's bump.
        // Nor is one riding an open pin-bump PR: that is a Merge for a person under manual review, or merge-on-green's to land.
        NodeNeeds.Bump => node.BumpDue is not null && node.Pin is not { Rehearsal: not null } and not { BumpedBy: not null }
                          && !(node.Kind == "consume" && (node.Prs ?? []).Any(pr => pr.IsOpen)),
        NodeNeeds.Align => node.VersionSkew is { Count: > 0 },
        NodeNeeds.Bind => !realizeIssues && node is { Kind: "issue", Status: "unrealized", Ready: true },
        _ => false
    };

    private static IEnumerable<GitHub.PullRequestView> toMerge(NodeStatusView node)
        => (node.Prs ?? []).Where(pr => pr.IsOpen && node.Merge == "manual-review");

    private static string StartCommand(string plan, string? repository)
        => $"stoat run-plan {plan} <{(repository is null ? "a checkout" : $"a checkout of {repository}")}> --watch --paused --agent-args \"--dangerously-skip-permissions\"";
}
