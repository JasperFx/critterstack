namespace Stoat.Coordination.Plans;

/// <summary>Whether a ready node nobody is on is free to take, and what holds it when it is not.</summary>
/// <param name="Reason">One of <see cref="LaunchReasons"/>: what the card badges and an agent switches on.</param>
/// <param name="Detail">The sentence: "ready — nothing holds it, so an agent can claim it".</param>
public record NodeLaunch(string Reason, string Detail);

public static class LaunchReasons
{
    /// <summary>An exclusive node elsewhere keeps the machine to itself: nothing else is claimed until it has run.</summary>
    public const string Exclusive = "exclusive";

    /// <summary>A resource the whole machine shares is full: another plan's or repository's node holds it, a running gate included.</summary>
    public const string MachineResource = "machine-resource";

    /// <summary>Nothing holds it: an agent can claim it.</summary>
    public const string Next = "next";
}

/// <summary>
/// Whether a ready node is free for an agent to take, as a pure function over its status, so <c>plan_status</c>,
/// <c>next_ready_nodes</c>, the node detail and the card read one answer. Only a ready node of a kind an agent works, with nobody on it
/// and not kept for a cloud agent or a person, gets one: everything else is explained by its own status. <see cref="PlanStatus.ForAll"/>
/// then says what else holds it: a machine resource, an exclusive node.
/// </summary>
public static class NodeLaunches
{
    /// <summary>The kinds an agent session works: a slice, a test-run gate, an issue, a review.</summary>
    public static bool Takes(PlanNodeKind kind)
        => kind is PlanNodeKind.Issue or PlanNodeKind.Slice or PlanNodeKind.TestRunGate or PlanNodeKind.Review;

    public static NodeLaunch? For(PlanNode node, NodeStatusView view)
    {
        if (!view.Ready || view.Status == "done" || !Takes(node.Kind)) return null;
        if (view.ClaimedBy is not null || view.Cloud is not null || view.ForPerson) return null;
        // An issue bound to nothing yet owes a person its bind (critterstack#41 kept that need); its status explains it.
        if (node.Kind == PlanNodeKind.Issue && view.Status == "unrealized") return null;


        return new NodeLaunch(LaunchReasons.Next, "ready — nothing holds it, so an agent can claim it");
    }
}
