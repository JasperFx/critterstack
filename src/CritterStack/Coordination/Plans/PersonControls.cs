namespace CritterStack.Coordination.Plans;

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
