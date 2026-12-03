using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>A ready node nobody is on says whether it is free to take, or what holds it.</summary>
public class NodeLaunchTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    private static PlanNode node(PlanNodeKind kind, string id = "work")
        => new() { Id = id, Kind = kind, Title = id, DependsOn = [] };

    private static NodeStatusView view(PlanNode node, string status = "waiting", bool ready = true)
        => new(node.Id, PlanWire.ToWire(node.Kind), node.Title, status, ready, null, null, null, null, null, null, []);

    [Fact]
    public void a_ready_node_nothing_holds_is_free_to_take()
    {
        var gate = node(PlanNodeKind.TestRunGate);

        NodeLaunches.For(gate, view(gate)).ShouldBe(new NodeLaunch(LaunchReasons.Next, "ready — nothing holds it, so an agent can claim it"));
    }

    [Fact]
    public void a_bound_issue_is_free_to_take_with_no_persons_word_and_an_unbound_one_waits_for_its_bind()
    {
        // The go-ahead is gone (critterstack#41): critterstack holds no work back for a person's permission.
        var issue = node(PlanNodeKind.Issue);

        NodeLaunches.For(issue, view(issue, "open")).ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Next);
        NodeLaunches.For(issue, view(issue, "unrealized")).ShouldBeNull();
    }

    [Fact]
    public void a_node_that_is_not_ready_or_already_taken_says_nothing()
    {
        var gate = node(PlanNodeKind.TestRunGate);

        NodeLaunches.For(gate, view(gate, ready: false)).ShouldBeNull();
        NodeLaunches.For(gate, view(gate, "done", ready: false)).ShouldBeNull();
        NodeLaunches.For(gate, view(gate) with { ClaimedBy = "claude" }).ShouldBeNull();
        NodeLaunches.For(gate, view(gate) with { Cloud = new CloudMark("jeremy", Noon, false) }).ShouldBeNull();
        NodeLaunches.For(gate, view(gate) with { ForPerson = true }).ShouldBeNull();
    }

    [Fact]
    public void a_kind_no_agent_works_says_nothing()
    {
        var publish = node(PlanNodeKind.Publish);

        NodeLaunches.For(publish, view(publish)).ShouldBeNull();
    }
}
