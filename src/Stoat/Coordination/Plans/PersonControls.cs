namespace Stoat.Coordination.Plans;

/// <summary>
/// A node a person does (stoat#199): <c>kind: person</c>, or a launchable node with <c>assignee: person</c>. No runner launches it, no
/// agent claims it, <c>next_ready_nodes</c> does not offer it, and it needs no go-ahead. Read in one place, so none of those can drift.
/// </summary>
public static class PersonNode
{
    public const string Assignee = "person";

    public static bool Is(PlanNode node) => node.Kind == PlanNodeKind.Person || node.Assignee == Assignee;

    public const string ClaimRefusal = "this node is a person's: agents do not claim it. Pick other work from next_ready_nodes";

    public const string MarkRefusal = "only a person's node is marked done: anything else is done by its evidence";
}

/// <summary>One live claim taking a slot under a plan's agent cap (stoat#181).</summary>
public record AgentCapHolder(string Node, string Agent);

/// <summary>A plan's agent cap and what is using it (stoat#181).</summary>
public record AgentCapView(int Cap, int InUse, IReadOnlyList<AgentCapHolder> Holders)
{
    public bool Full => InUse >= Cap;
}

/// <summary>
/// How many agents may hold claims on a plan at once (stoat#181): a person's control, read in one place. A live claim takes a
/// slot, a stalled one and one parked on <c>ask_person</c> included, since that agent may still be alive. An orphaned claim
/// does not: its session is gone, and holding a slot for it would stall the plan until its lease lapsed.
/// </summary>
public static class AgentCap
{
    public static AgentCapView? Of(int? cap, IEnumerable<NodeStatusView> nodes)
    {
        if (cap is not { } limit) return null;

        var holders = nodes.Where(x => x.ClaimedBy is not null && x.ClaimHealth != Sessions.ClaimHealth.Orphaned)
            .Select(x => new AgentCapHolder(x.Id, x.ClaimedBy!))
            .ToList();
        return new AgentCapView(limit, holders.Count, holders);
    }
}

/// <summary>
/// A person's go-ahead (stoat#68), as every read model and every decision reads it: ONE place. The status derivation
/// stamps <see cref="NodeStatusView.ApprovedForAgents"/> and <see cref="NodeStatusView.Approvable"/> from here, and
/// plan_status, next_ready_nodes, <c>/api/plans/ready</c>, the runner and the plan page's column all read those
/// fields rather than a second copy of the rule (stoat#127: next_ready_nodes was once seen saying null for nodes
/// plan_status called approved).
/// </summary>
public static class GoAhead
{
    /// <summary>Only issue nodes take a go-ahead: a slice's work is bounded by its specs, a gate's by its tag.</summary>
    public static bool Takes(PlanNodeKind kind) => kind == PlanNodeKind.Issue;

    public static string Refusal(PlanNode node)
        => $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only issue nodes take a go-ahead; a slice's specs already bound its work";

    /// <summary>The node's go-ahead, or null.</summary>
    public static AgentApproval? Of(PlanDocument document, string nodeId) => document.AgentApprovals.GetValueOrDefault(nodeId);

    /// <summary>
    /// Why a person cannot give this node a go-ahead right now, or null when they can: it takes one, it is bound to
    /// something (an unbound issue derives <c>unrealized</c>), it is not done, and it has none yet. What the plan page's
    /// "approve all" in a column picks, and what the batch endpoint skips.
    /// </summary>
    /// <param name="realizable">The plan's runners may create the issue (stoat#193): the go-ahead then goes on the unbound node, which is when a person has actually read it.</param>
    public static string? WhyNot(PlanNode node, NodeStatusView view, bool realizable = false)
    {
        if (!Takes(node.Kind)) return $"a {PlanWire.ToWire(node.Kind)} node takes no go-ahead";
        if (PersonNode.Is(node)) return "a person's node takes no go-ahead";
        if (view.ApprovedForAgents is not null) return "already approved";
        if (view.Status == "done") return "already done";
        if (realizable && node.Repo is not null && node.Issue is null && node.PullRequest is null) return null;
        if (view.Status is "unrealized" || node.Repo is null || (node.Issue is null && node.PullRequest is null))
            return "not bound to an issue";
        if (view.Status == "missing") return "its issue is missing";
        return null;
    }
}

/// <summary>
/// A person asking for a node to run next (stoat#131), read in one place like the go-ahead. Only the kinds the plan
/// runner launches can be expedited, and an expedite stops counting once the node is done.
/// </summary>
public static class Expedite
{
    public static bool Takes(PlanNodeKind kind)
        => kind is PlanNodeKind.Issue or PlanNodeKind.Slice or PlanNodeKind.TestRunGate or PlanNodeKind.Review;

    public static string Refusal(PlanNode node)
        => $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only the nodes the plan runner launches (issue, slice, test-run-gate, review) can be expedited";

    /// <summary>Who expedited the node and when, or null — and null once the node is done, so a finished node never
    /// holds the head of the queue. Derived, not cleared: nothing appends when an issue closes.</summary>
    public static AgentApproval? Of(PlanDocument document, string nodeId, string status)
        => status == "done" ? null : document.Expedited.GetValueOrDefault(nodeId);
}

/// <summary>Where a node's agent runs, as the plan page, the runner and the status read it (stoat#140).</summary>
/// <param name="By">Who marked it, or <c>plan</c> when only the plan's own <c>agent: cloud</c> says so.</param>
/// <param name="Declared">The plan itself declares <c>agent: cloud</c>: a person's mark can be taken back, a declaration
/// is changed by editing the node.</param>
public record CloudMark(string By, DateTimeOffset? At, bool Declared);

/// <summary>
/// A node marked for a cloud agent (stoat#140), read in one place like the go-ahead and the expedite. A person's mark, or
/// the plan's own <c>agent: cloud</c>. The plan runner never takes a local slot for it: with a <c>--cloud-launcher</c> it
/// hands the node to a cloud agent, without one it says the node is waiting for one, and a person or the lead launches it.
/// </summary>
public static class CloudAgent
{
    /// <summary>The kinds the plan runner launches, the same set as an expedite.</summary>
    public static bool Takes(PlanNodeKind kind) => Expedite.Takes(kind);

    public static string Refusal(PlanNode node)
        => $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only the nodes the plan runner launches (issue, slice, test-run-gate, review) can be marked for a cloud agent";

    /// <summary>Who marked the node for the cloud, or null — and null once it is done, like an expedite. A person's mark
    /// wins over the declaration, so the card says who chose it.</summary>
    public static CloudMark? Of(PlanDocument document, PlanNode node, string status)
    {
        if (status == "done") return null;
        if (document.CloudMarks.GetValueOrDefault(node.Id) is { } marked) return new CloudMark(marked.By, marked.At, node.Agent == AgentPlacement.Cloud);
        return node.Agent == AgentPlacement.Cloud ? new CloudMark("plan", null, true) : null;
    }
}
