namespace Stoat.Coordination.Plans;

/// <summary>Whether a ready node nobody is on is free to take, and what holds it when it is not (stoat#176).</summary>
/// <param name="Reason">One of <see cref="LaunchReasons"/>: what the card badges and an agent switches on.</param>
/// <param name="Detail">The sentence: "ready, and waiting for a person's go-ahead before an agent may claim it".</param>
public record NodeLaunch(string Reason, string Detail);

public static class LaunchReasons
{
    /// <summary>A session limit for its repository or the machine is full, or holding at zero (stoat#197).</summary>
    public const string SessionLimit = "session-limit";

    /// <summary>An exclusive node elsewhere keeps the machine to itself (stoat#221): nothing else is claimed until it has run.</summary>
    public const string Exclusive = "exclusive";

    /// <summary>The plan's agent cap is full (stoat#181).</summary>
    public const string AgentCap = "agent-cap";

    /// <summary>A resource the whole machine shares is full (stoat#191): another plan's or repository's node holds it, a running gate included.</summary>
    public const string MachineResource = "machine-resource";

    /// <summary>An issue still waiting for a person's go-ahead (stoat#68).</summary>
    public const string GoAhead = "go-ahead";

    /// <summary>Nothing holds it: an agent can claim it.</summary>
    public const string Next = "next";
}

/// <summary>
/// Whether a ready node is free for an agent to take (stoat#176), as a pure function over its status, so <c>plan_status</c>,
/// <c>next_ready_nodes</c>, the node detail and the card read one answer. Only a ready node of a kind an agent works, with nobody on it
/// and not kept for a cloud agent or a person, gets one: everything else is explained by its own status. <see cref="PlanStatus.ForAll"/>
/// then says what else holds it: a machine resource, an exclusive node.
/// </summary>
public static class NodeLaunches
{
    /// <summary>The kinds an agent session works: a slice, a test-run gate, an issue, a review.</summary>
    public static bool Takes(PlanNodeKind kind) => Expedite.Takes(kind);

    public static NodeLaunch? For(PlanNode node, NodeStatusView view)
    {
        if (!view.Ready || view.Status == "done" || !Takes(node.Kind)) return null;
        if (view.ClaimedBy is not null || view.Cloud is not null || view.ForPerson) return null;

        if (node.Kind == PlanNodeKind.Issue && view.ApprovedForAgents is null)
            return new NodeLaunch(LaunchReasons.GoAhead, "ready, and waiting for a person's go-ahead before an agent may claim it");

        return new NodeLaunch(LaunchReasons.Next, "ready — nothing holds it, so an agent can claim it");
    }
}
