using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#236: heavy (stoat#191) and exclusive (stoat#221) are toggles on a card. A replace would clear the node's go-ahead, so the card goes
/// through its own command, which keeps it.
/// </summary>
public class MachineUseTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("machine-use");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("box")!, await _host.Reader.LoadAsync(ct))
            .Nodes.Single(x => x.Id == id);

    private async Task<PlanNode> planNode(string id) => (await _host.Plans.LoadAsync(ct)).Find("box")!.Document!.FindNode(id)!;

    private const string Document =
        """
        schema: 1
        plan: box
        resources:
          postgres: {}
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/stoat
            issue: 236
            uses: [postgres]
          - id: ship
            kind: publish
            package: Stoat
            version: 1.0.0
        """;

    private async Task seed() => (await send(new ImportPlan("box", Document, "seed"))).Succeeded.ShouldBeTrue();

    [Fact]
    public async Task marking_a_card_heavy_or_exclusive_never_clears_its_go_ahead()
    {
        await seed();
        (await send(new ApproveNodeForAgents("box", "fix", "jeremy"))).EventsAppended.ShouldBe(1);

        (await send(new SetNodeMachineUse("box", "fix", Heavy: true, Exclusive: null, "jeremy"))).EventsAppended.ShouldBe(1);
        (await planNode("fix")).Uses.ShouldBe(["heavy", "postgres"]);
        (await node("fix")).ApprovedForAgents.ShouldNotBeNull();

        (await send(new SetNodeMachineUse("box", "fix", Heavy: null, Exclusive: true, "jeremy"))).EventsAppended.ShouldBe(1);
        (await planNode("fix")).Exclusive.ShouldBe(ExclusiveScope.Machine);
        (await planNode("fix")).Uses.ShouldBe(["heavy", "postgres"]);

        (await send(new SetNodeMachineUse("box", "fix", Heavy: false, Exclusive: false, "jeremy"))).EventsAppended.ShouldBe(1);
        (await planNode("fix")).Uses.ShouldBe(["postgres"]);
        (await planNode("fix")).Exclusive.ShouldBeNull();
        (await node("fix")).ApprovedForAgents.ShouldNotBeNull();
    }

    [Fact]
    public async Task a_toggle_to_how_the_node_already_stands_appends_nothing()
    {
        await seed();
        (await send(new SetNodeMachineUse("box", "fix", Heavy: false, Exclusive: false, "jeremy"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task only_a_node_the_runner_launches_can_be_heavy_or_exclusive()
    {
        await seed();
        var refused = await send(new SetNodeMachineUse("box", "ship", Heavy: true, Exclusive: null, "jeremy"));
        refused.Succeeded.ShouldBeFalse();
        refused.Errors.ShouldContain(x => x.Contains("only the nodes the plan runner launches"));
    }

    [Fact]
    public async Task a_toggled_card_exports_what_it_now_says_and_imports_back_as_no_change()
    {
        await seed();
        await send(new SetNodeMachineUse("box", "fix", Heavy: true, Exclusive: true, "jeremy"));

        var exported = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("box")!.Document!);
        exported.ShouldContain("heavy");
        exported.ShouldContain("exclusive: machine");
        (await send(new ImportPlan("box", exported, "jeremy"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_toggle_heavy_or_exclusive_from_outside_authoring()
    {
        // Authoring still sets both (change_plan_node); the card's toggle has a twin only as the lead's relay (stoat#244).
        typeof(PlanTools).GetMethods().Select(x => x.Name.ToLowerInvariant())
            .ShouldNotContain(x => x.Contains("heavy") || x.Contains("exclusive") || x.Contains("machineuse"));
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("machine_use") || x.Contains("heavy") || x.Contains("exclusive"))
            .ShouldBe(["set_machine_use"]);
    }
}
