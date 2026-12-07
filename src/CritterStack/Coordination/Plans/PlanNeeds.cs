namespace CritterStack.Coordination.Plans;

/// <summary>One thing under an action: a node to look at.</summary>
/// <param name="Command">The exact command to run, when the action is one.</param>
/// <param name="Link">Where to do it, when that is somewhere else: a pull request.</param>
/// <param name="Holds">How many not-done nodes wait on the node: what a group's items are ranked by, so the ones that unblock most come first.</param>
/// <param name="Repository">The node's repository, spelled as its pill: three items titled "Pack --version/--feed" in a 13-repository plan are told
/// apart by it. Null for an item that names no node, or a node that names no repository.</param>
/// <param name="After">On a merge: the upstream PRs still open that this one should follow, <c>after #790 (weasel-tfm): this depends on it</c>
/// (<see cref="NodeStatusView.MergeOrder"/>'s words). Null when nothing upstream is open.</param>
/// <param name="Nodes">On a merge: every node the pull request closes, <see cref="Node"/> first, when it closes more than one. A PR is one line
/// however many nodes it closes (critterstack#46). Null otherwise.</param>
public record PlanNeedItem(string Label, string? Node = null, string? Command = null, string? Link = null, int? Holds = null, string? Repository = null,
    string? After = null, IReadOnlyList<string>? Nodes = null);

/// <summary>One kind of thing a plan needs from a person, with how many.</summary>
public record PlanNeed(string Kind, string Title, int Count, IReadOnlyList<PlanNeedItem> Items);

/// <summary>What a plan needs from a person, grouped by action.</summary>
/// <param name="Stalled">Work is waiting and nothing is running. Without this a plan that stopped looks the same as one between tasks.</param>
public record PlanNeedsView(bool Stalled, string Headline, IReadOnlyList<PlanNeed> Actions);

/// <summary>What a person can owe on one node. A filter reads these, so a kind is a promise.</summary>
public static class NodeNeeds
{
    public const string Question = "question";

    /// <summary>An open PR under <c>manual-review</c>. Never the policy alone, which is the default on most cards.</summary>
    public const string Merge = "merge";

    public const string Partial = "partial";

    /// <summary>A review node whose findings wait on a person to accept or reject, so a stance of <c>you</c> covers it.</summary>
    public const string Findings = "findings";

    public const string Person = "person";
    public const string Bump = "bump";
    public const string Bind = "bind";

    /// <summary>A real publish whose rehearsal landed: a person publishes it.</summary>
    public const string Publish = "publish";

    /// <summary>A pin below what an upstream release in the plan needs: a version diamond, said before the release PR merges.</summary>
    public const string Align = "align";

    /// <summary>The node's own merge turned its repository's default branch red (<see cref="NodeStatusView.BrokeBase"/>), and no fix node
    /// exists yet: a person fixes it or adds the node that will. Gone once the branch is green or a node's brief carries the red's marker.</summary>
    public const string FixBase = "fix-base";

    /// <summary>critterstack stopped a merge-when-green request (critterstack#39): the merge command refused, or the request no longer held. A
    /// person looks, merges by hand or asks again; critterstack never retries.</summary>
    public const string MergeRefused = "merge-refused";

    /// <summary>In the order the panel lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Question, FixBase, Merge, MergeRefused, Partial, Findings, Person, Publish, Bump, Align, Bind];
}

/// <summary>
/// Every action a person owes a plan, in one place, so the answer to "what do I do next" is not spread across cards. Pure over
/// what the status already derived, so it can never disagree with the cards, and a lead agent reads the same answer a person does.
/// </summary>
public static class PlanNeeds
{
    public const string StalledHeadline = "Nothing is running, and work is ready. To continue:";

    /// <summary>Stalled with nothing a person owes: the ready work waits only for a session to claim it.</summary>
    public const string UnclaimedHeadline = "Nothing is running. Ready work waits for an agent to claim it.";
    public const string WorkingHeadline = "What this plan needs from you:";

    private const int MaxItems = 8;

    /// <param name="heldBy">How many not-done nodes wait on any of a set of this plan's node ids, counted once each: what a merge line
    /// that closes several nodes unblocks. Left out (a test), the most any one of them holds.</param>
    public static PlanNeedsView? For(IReadOnlyList<NodeStatusView> own, Func<IReadOnlyList<string>, int>? heldBy = null)
    {
        var actions = new List<PlanNeed>();

        // Ranked by what each node holds behind it, most first, before MaxItems cuts the list: the need that unblocks 142 cards is
        // never the one left off. A stable sort, so equal ones keep the plan's order.
        var holds = own.Where(x => x.Holds > 0).ToDictionary(x => x.Id, x => x.Holds!.Value, StringComparer.Ordinal);
        var repositories = own.Where(x => x.Repository is not null).ToDictionary(x => x.Id, x => x.Repository!, StringComparer.Ordinal);

        // A group whose order is already decided (the merges) keeps it.
        void add(string kind, string title, IReadOnlyList<PlanNeedItem> items, bool ordered = false)
        {
            if (items.Count == 0) return;

            var stamped = items
                .Select(x => x.Holds is null && x.Node is { } node && holds.TryGetValue(node, out var held) ? x with { Holds = held } : x)
                .Select(x => x.Node is { } node && repositories.TryGetValue(node, out var repository) ? x with { Repository = repository } : x);
            var ranked = (ordered ? stamped : stamped.OrderByDescending(x => x.Holds ?? 0))
                .Take(MaxItems)
                .ToList();
            actions.Add(new PlanNeed(kind, title, items.Count, ranked));
        }

        IEnumerable<NodeStatusView> owing(string need) => own.Where(x => owes(x, need));

        add(NodeNeeds.Question, "Answer a question", owing(NodeNeeds.Question)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        add(NodeNeeds.FixBase, "Fix a red default branch", owing(NodeNeeds.FixBase)
            .Select(x => new PlanNeedItem($"{x.Title}: {x.BrokeBase!.Describe()}", x.Id, Link: x.BrokeBase.Url)).ToList());

        // Upstream first, before MaxItems cuts the list: under manual review a person merging a dependent ahead of the PR it depends on is
        // exactly how weasel#792 made weasel#790 conflict. The order is MergeOrder's, stamped on the node; holds only for a node that predates it.
        // One line per pull request, however many nodes it closes (critterstack#46: one PR closing six issues read as six merges). Its rank
        // is its most urgent node's, and what it unblocks is the union of what those nodes hold, never their sum.
        add(NodeNeeds.Merge, "Merge", own.SelectMany(x => toMerge(x).Select(pr => (Node: x, Pr: pr)))
            .GroupBy(x => x.Pr.Url, StringComparer.OrdinalIgnoreCase)
            .Select(pr => pr
                .OrderBy(x => x.Node.MergeOrder?.Rank ?? int.MaxValue)
                .ThenByDescending(x => x.Node.Holds ?? 0)
                .ToList())
            .OrderBy(x => x[0].Node.MergeOrder?.Rank ?? int.MaxValue)
            .ThenByDescending(x => x[0].Node.Holds ?? 0)
            .Select(x => mergeLine(x.Select(n => n.Node).ToList(), x[0].Pr, heldBy)).ToList(), ordered: true);

        add(NodeNeeds.MergeRefused, "A merge critterstack stopped", owing(NodeNeeds.MergeRefused)
            .Select(x => new PlanNeedItem($"{x.Title}: {x.MergeRequest!.Reason}", x.Id,
                Link: x.Prs?.FirstOrDefault(pr => pr.Number == x.MergeRequest.Pr)?.Url ?? x.Prs?.FirstOrDefault(pr => pr.IsOpen)?.Url)).ToList());

        add(NodeNeeds.Partial, "Accept or send back partial work", owing(NodeNeeds.Partial)
            .Select(x => new PlanNeedItem($"{x.Title} ({x.Partial?.Label ?? "partial"})", x.Id)).ToList());

        add(NodeNeeds.Findings, "Decide findings", owing(NodeNeeds.Findings)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        // The line's own words never say its leverage: the panel's badge does, from Holds (critterstack#47, it said it twice).
        add(NodeNeeds.Person, "Ready for you", owing(NodeNeeds.Person)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        add(NodeNeeds.Publish, "Publish to the real feed", owing(NodeNeeds.Publish)
            .Select(x => new PlanNeedItem($"{x.Title} ({x.Ref}): its rehearsal '{x.RehearsedBy}' is packed", x.Id)).ToList());

        add(NodeNeeds.Bump, "Bump a package", owing(NodeNeeds.Bump)
            .Select(x => new PlanNeedItem($"{x.Title}: {x.BumpDue} has shipped", x.Id)).ToList());

        add(NodeNeeds.Align, "Align a version", owing(NodeNeeds.Align)
            .SelectMany(x => x.VersionSkew!.Select(w => new PlanNeedItem(w, x.Id))).ToList());

        add(NodeNeeds.Bind, "Bind an issue", owing(NodeNeeds.Bind)
            .Select(x => new PlanNeedItem(x.Title, x.Id)).ToList());

        var working = own.Any(x => x.ClaimHealth == Sessions.ClaimHealth.Held) || own.Any(x => x.Status == "running");
        var waiting = own.Any(x => x.Ready && x.Status != "done");

        if (actions.Count == 0 && (working || !waiting)) return null;

        var stalled = !working && waiting;
        return new PlanNeedsView(stalled, stalled ? actions.Count > 0 ? StalledHeadline : UnclaimedHeadline : WorkingHeadline, actions);
    }

    /// <summary>
    /// What a person owes on this one node: the panel's answer, node by node, with nothing cut off. <see cref="For"/> stops listing at
    /// <see cref="MaxItems"/>, and <c>critter-stack-net11</c> once had 11 of one kind and showed 8, so a filter built on that list would lose three.
    /// </summary>
    public static IReadOnlyList<string> Of(NodeStatusView node)
        => NodeNeeds.All.Where(need => owes(node, need)).ToArray();

    private static bool owes(NodeStatusView node, string need) => need switch
    {
        NodeNeeds.Question => node.Question is not null && node.QuestionRoute != Leads.QuestionRoutes.Lead,
        NodeNeeds.FixBase => node.BrokeBase is { FixNode: null },
        NodeNeeds.Merge => toMerge(node).Any(),
        NodeNeeds.MergeRefused => Merging.MergeWhenGreen.Owes(node),
        NodeNeeds.Partial => node.Status == "partial",
        // A red gate's findings too: its worker's diagnosis, a person's to accept into fix work or reject.
        NodeNeeds.Findings => node is { Kind: "review" or "test-run-gate", Status: "findings" },
        NodeNeeds.Person => node is { ForPerson: true, Ready: true } && node.Status != "done",
        NodeNeeds.Publish => node is { Kind: "publish", RehearsedBy: not null, Ready: true } && node.Status != "done",
        // A pin another node moves is that node's, not a bump for a person. Nor is one riding an open pin-bump PR: that is a
        // Merge for a person under manual review.
        NodeNeeds.Bump => node.BumpDue is not null && node.Pin is not { BumpedBy: not null }
                          && !(node.Kind == "consume" && (node.Prs ?? []).Any(pr => pr.IsOpen)),
        NodeNeeds.Align => node.VersionSkew is { Count: > 0 },
        NodeNeeds.Bind => node is { Kind: "issue", Status: "unrealized", Ready: true },
        _ => false
    };

    private static PlanNeedItem mergeLine(IReadOnlyList<NodeStatusView> nodes, GitHub.PullRequestView pr, Func<IReadOnlyList<string>, int>? heldBy)
    {
        // The PR's own title leads (critterstack#61): "closes" followed by one issue's title read as that issue's title. Before the sweep has
        // read the title (after a restart), the node's title or the issues it closes stand in.
        var first = nodes[0];
        if (nodes.Count == 1) return new PlanNeedItem($"PR #{pr.Number}: {pr.Title ?? first.Title}", first.Id, Link: pr.Url, After: first.MergeOrder?.Words);

        var ids = nodes.Select(x => x.Id).ToList();
        var label = pr.Title is { Length: > 0 } title
            ? $"PR #{pr.Number}: {title} · closes {nodes.Count} issues"
            : $"PR #{pr.Number} closes {string.Join(", ", nodes.Take(2).Select(x => x.Title)) + (nodes.Count > 2 ? $", +{nodes.Count - 2}" : "")}";
        var holds = heldBy?.Invoke(ids) ?? nodes.Max(x => x.Holds ?? 0);
        return new PlanNeedItem(label, first.Id, Link: pr.Url, Holds: holds > 0 ? holds : null, After: first.MergeOrder?.Words,
            Nodes: ids);
    }

    /// <summary>The open PRs a person owes a merge on under manual review: only one ready for review (critterstack#61). A draft, a conflict or
    /// red CI is the agent side's to fix first, so the cards, the panel, ⚑ and the supervisor stream never ask a person for it.</summary>
    private static IEnumerable<GitHub.PullRequestView> toMerge(NodeStatusView node)
        => (node.Prs ?? []).Where(pr => pr.ReadyForReview && node.Merge == "manual-review");
}
