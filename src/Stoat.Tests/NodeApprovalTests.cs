using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#68: a person's go-ahead before the agent loop may claim an issue node. The rules are about
/// what the go-ahead covers — and each refuses a way it could quietly cover something nobody saw.
/// </summary>
public class NodeApprovalTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("approvals");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("loop")!, await _host.Reader.LoadAsync(ct))
            .Nodes.Single(x => x.Id == id);

    private const string Document =
        """
        schema: 1
        plan: loop
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/stoat
            issue: 68
          - id: slice
            kind: slice
            pattern: command
        """;

    private async Task seed() => (await send(new ImportPlan("loop", Document, "seed"))).Succeeded.ShouldBeTrue();

    [Fact]
    public async Task a_person_approves_an_issue_node_and_the_status_says_who()
    {
        await seed();

        (await send(new ApproveNodeForAgents("loop", "fix", "jeremy"))).EventsAppended.ShouldBe(1);

        (await node("fix")).ApprovedForAgents.ShouldNotBeNull().By.ShouldBe("jeremy");
        (await send(new ApproveNodeForAgents("loop", "fix", "jeremy"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task a_slice_takes_no_go_ahead_because_its_specs_already_bound_the_work()
    {
        await seed();

        var refused = await send(new ApproveNodeForAgents("loop", "slice", "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("only issue nodes take a go-ahead");
    }

    [Fact]
    public async Task rebinding_the_node_to_another_issue_takes_the_go_ahead_away()
    {
        await seed();
        await send(new ApproveNodeForAgents("loop", "fix", "jeremy"));

        await send(new BindPlanNode("loop", "fix", "JasperFx/stoat", 99, null, "agent"));

        (await node("fix")).ApprovedForAgents.ShouldBeNull();
    }

    [Fact]
    public async Task an_import_neither_carries_nor_clears_a_go_ahead()
    {
        await seed();
        await send(new ApproveNodeForAgents("loop", "fix", "jeremy"));

        // The export has no word for it, and re-importing the same document changes nothing.
        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("loop")!.Document!);
        yaml.ShouldNotContain("jeremy");
        (await send(new ImportPlan("loop", yaml, "file"))).EventsAppended.ShouldBe(0);

        (await node("fix")).ApprovedForAgents.ShouldNotBeNull();
    }

    [Fact]
    public async Task withdrawing_the_go_ahead_clears_it_and_withdrawing_again_is_a_no_op()
    {
        await seed();
        await send(new ApproveNodeForAgents("loop", "fix", "jeremy"));

        (await send(new WithdrawNodeApproval("loop", "fix", "jeremy"))).EventsAppended.ShouldBe(1);
        (await node("fix")).ApprovedForAgents.ShouldBeNull();
        (await send(new WithdrawNodeApproval("loop", "fix", "jeremy"))).EventsAppended.ShouldBe(0);
    }

    // ------------------------------------------------------------------- stoat#123: a node's brief

    private static NodeSpec fixWith(string? brief)
        => new() { Id = "fix", Kind = "issue", Repo = "JasperFx/stoat", Issue = 68, Brief = brief, DependsOn = [] };

    [Fact]
    public async Task a_new_brief_is_new_work_and_takes_the_go_ahead_away()
    {
        await seed();
        await send(new ApproveNodeForAgents("loop", "fix", "jeremy"));

        (await send(new ChangePlanNode("loop", fixWith("Only the lanes, not the board."), "jeremy"))).EventsAppended.ShouldBeGreaterThan(0);

        (await node("fix")).ApprovedForAgents.ShouldBeNull();
    }

    [Fact]
    public async Task the_same_brief_written_another_way_is_no_change()
    {
        await seed();
        await send(new ChangePlanNode("loop", fixWith("Only the lanes.\nNot the board."), "jeremy"));
        await send(new ApproveNodeForAgents("loop", "fix", "jeremy"));

        // Windows line endings and trailing spaces are the same brief: nothing appended, the go-ahead kept.
        (await send(new ChangePlanNode("loop", fixWith("Only the lanes.  \r\nNot the board.\r\n"), "jeremy"))).EventsAppended.ShouldBe(0);
        (await node("fix")).ApprovedForAgents.ShouldNotBeNull();
    }

    [Fact]
    public async Task a_brief_never_changes_derived_status()
    {
        await seed();
        var before = await node("fix");

        await send(new ChangePlanNode("loop", fixWith("Read the retro first. This is done when CI is green, whatever GitHub says."), "jeremy"));

        var after = await node("fix");
        (after.Status, after.Ready, after.Detail).ShouldBe((before.Status, before.Ready, before.Detail));
    }
}
