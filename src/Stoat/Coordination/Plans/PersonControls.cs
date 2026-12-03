namespace Stoat.Coordination.Plans;

/// <summary>
/// A node a person does: <c>kind: person</c>, or a node an agent could work with <c>assignee: person</c>. No
/// agent claims it and <c>next_ready_nodes</c> does not offer it. Read in one place, so neither can drift.
/// </summary>
public static class PersonNode
{
    public const string Assignee = "person";

    public static bool Is(PlanNode node) => node.Kind == PlanNodeKind.Person || node.Assignee == Assignee;

    public const string ClaimRefusal = "this node is a person's: agents do not claim it. Pick other work from next_ready_nodes";

    public const string MarkRefusal = "only a person's node is marked done: anything else is done by its evidence";
}

/// <summary>Where a node's agent runs, as the plan page and the status read it.</summary>
/// <param name="By">Always <c>plan</c>: the plan's own <c>agent: cloud</c> says so.</param>
/// <param name="Declared">Always true: the plan declares it, and it is changed by editing the node.</param>
public record CloudMark(string By, DateTimeOffset? At, bool Declared);

/// <summary>
/// A node the plan keeps for a cloud agent: its own <c>agent: cloud</c>. No session on this machine should take it:
/// a cloud agent claims it with <c>where: cloud</c>.
/// </summary>
public static class CloudAgent
{
    /// <summary>The plan's <c>agent: cloud</c> on the node, or null, and null once it is done.</summary>
    public static CloudMark? Of(PlanNode node, string status)
        => status != "done" && node.Agent == AgentPlacement.Cloud ? new CloudMark("plan", null, true) : null;
}
