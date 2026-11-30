namespace Stoat.Coordination.Plans;

/// <summary>
/// A node a person does (stoat#199): <c>kind: person</c>, or a node an agent could work with <c>assignee: person</c>. No
/// agent claims it, <c>next_ready_nodes</c> does not offer it, and it needs no go-ahead. Read in one place, so none of those can drift.
/// </summary>
public static class PersonNode
{
    public const string Assignee = "person";

    public static bool Is(PlanNode node) => node.Kind == PlanNodeKind.Person || node.Assignee == Assignee;

    public const string ClaimRefusal = "this node is a person's: agents do not claim it. Pick other work from next_ready_nodes";

    public const string MarkRefusal = "only a person's node is marked done: anything else is done by its evidence";
}

/// <summary>
/// A person's go-ahead (stoat#68), as every read model and every decision reads it: ONE place. The status derivation
/// stamps <see cref="NodeStatusView.ApprovedForAgents"/> and <see cref="NodeStatusView.Approvable"/> from here, and
/// plan_status, next_ready_nodes, <c>/api/plans/ready</c> and the plan page's column all read those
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
    public static string? WhyNot(PlanNode node, NodeStatusView view)
    {
        if (!Takes(node.Kind)) return $"a {PlanWire.ToWire(node.Kind)} node takes no go-ahead";
        if (PersonNode.Is(node)) return "a person's node takes no go-ahead";
        if (view.ApprovedForAgents is not null) return "already approved";
        if (view.Status == "done") return "already done";
        if (view.Status is "unrealized" || node.Repo is null || (node.Issue is null && node.PullRequest is null))
            return "not bound to an issue";
        if (view.Status == "missing") return "its issue is missing";
        return null;
    }
}

/// <summary>Where a node's agent runs, as the plan page and the status read it (stoat#140).</summary>
/// <param name="By">Always <c>plan</c>: the plan's own <c>agent: cloud</c> says so.</param>
/// <param name="Declared">Always true: the plan declares it, and it is changed by editing the node.</param>
public record CloudMark(string By, DateTimeOffset? At, bool Declared);

/// <summary>
/// A node the plan keeps for a cloud agent (stoat#140): its own <c>agent: cloud</c>. No session on this machine should take it:
/// a cloud agent claims it with <c>where: cloud</c>.
/// </summary>
public static class CloudAgent
{
    /// <summary>The plan's <c>agent: cloud</c> on the node, or null, and null once it is done.</summary>
    public static CloudMark? Of(PlanNode node, string status)
        => status != "done" && node.Agent == AgentPlacement.Cloud ? new CloudMark("plan", null, true) : null;
}
