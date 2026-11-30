using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#127 (a column's "approve all") and stoat#131 (a person expedites a node): two controls that are a person's
/// alone, like the single go-ahead and the merge pill. Each test refuses one way they could quietly be wrong.
/// </summary>
public class PersonControlsTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("person-controls");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("column")!, await _host.Reader.LoadAsync(ct))
            .Nodes.Single(x => x.Id == id);

    private const string Document =
        """
        schema: 1
        plan: column
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: results-json
            kind: issue
            repo: bobcat
            issue: 571
          - id: cell-converters
            kind: issue
            repo: bobcat
            issue: 572
          - id: unbound
            kind: issue
            repo: bobcat
          - id: slice
            kind: slice
            pattern: command
          - id: ship
            kind: publish
            package: Bobcat
            bump: minor
        """;

    private async Task seed() => (await send(new ImportPlan("column", Document, "seed"))).Succeeded.ShouldBeTrue();

    private async Task<IReadOnlyList<PlanHistoryEntry>> history()
        => await PlanHistory.LoadAsync(_host.Services.GetRequiredService<IDocumentSessionFactory>(), "column", ct);

    // ------------------------------------------------------------------- stoat#127: approve a column

    [Fact]
    public async Task approving_a_column_records_one_go_ahead_per_node_with_the_same_by_and_at()
    {
        await seed();

        (await send(new ApproveNodesForAgents("column", ["results-json", "cell-converters"], "jeremy"))).EventsAppended.ShouldBe(2);

        var approvals = (await history()).Where(x => x.Data is NodeApprovedForAgents).Select(x => (NodeApprovedForAgents)x.Data).ToList();
        approvals.Select(x => x.NodeId).ShouldBe(["results-json", "cell-converters"]);
        approvals.Select(x => (x.By, x.At)).Distinct().ShouldHaveSingleItem().By.ShouldBe("jeremy");

        (await node("results-json")).ApprovedForAgents.ShouldNotBeNull().By.ShouldBe("jeremy");
        (await node("cell-converters")).ApprovedForAgents.ShouldNotBeNull().By.ShouldBe("jeremy");

        // Per node, so withdrawing one leaves the other.
        await send(new WithdrawNodeApproval("column", "results-json", "jeremy"));
        (await node("results-json")).ApprovedForAgents.ShouldBeNull();
        (await node("cell-converters")).ApprovedForAgents.ShouldNotBeNull();
    }

    [Fact]
    public async Task a_batch_naming_a_node_that_takes_no_go_ahead_approves_nothing()
    {
        await seed();

        var refused = await send(new ApproveNodesForAgents("column", ["results-json", "slice", "nope"], "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.ShouldContain(x => x.Contains("only issue nodes take a go-ahead"));
        refused.Errors.ShouldContain(x => x.Contains("no node 'nope'"));
        (await node("results-json")).ApprovedForAgents.ShouldBeNull();
    }

    [Fact]
    public async Task a_node_already_approved_is_skipped_and_its_go_ahead_keeps_who_gave_it()
    {
        await seed();
        await send(new ApproveNodeForAgents("column", "results-json", "pat"));

        (await send(new ApproveNodesForAgents("column", ["results-json", "cell-converters"], "jeremy"))).EventsAppended.ShouldBe(1);

        (await node("results-json")).ApprovedForAgents!.By.ShouldBe("pat");
    }

    [Fact]
    public async Task withdrawing_a_column_takes_back_only_the_go_aheads_there_are()
    {
        await seed();
        await send(new ApproveNodesForAgents("column", ["results-json", "cell-converters"], "jeremy"));

        (await send(new WithdrawNodeApprovals("column", ["results-json", "cell-converters", "unbound"], "jeremy"))).EventsAppended.ShouldBe(2);
        (await send(new WithdrawNodeApprovals("column", ["results-json"], "jeremy"))).EventsAppended.ShouldBe(0);

        (await node("cell-converters")).ApprovedForAgents.ShouldBeNull();
    }

    [Fact]
    public async Task what_a_column_may_approve_is_a_bound_issue_with_no_go_ahead_yet()
    {
        await seed();
        await send(new ApproveNodeForAgents("column", "cell-converters", "jeremy"));

        (await node("results-json")).Approvable.ShouldBeTrue();
        (await node("cell-converters")).Approvable.ShouldBeFalse(); // already approved
        (await node("unbound")).Approvable.ShouldBeFalse(); // nothing to fix and nothing to close yet
        (await node("slice")).Approvable.ShouldBeFalse(); // takes none
    }

    /// <summary>
    /// 2026-10-16: next_ready_nodes was seen returning approvedForAgents: null for nodes plan_status showed approved.
    /// The go-ahead is stamped in one place (<see cref="GoAhead.Of"/>, inside the status derivation), and every read
    /// says the same thing.
    /// </summary>
    [Fact]
    public async Task plan_status_and_next_ready_nodes_agree_on_every_go_ahead()
    {
        await seed();
        await send(new ApproveNodesForAgents("column", ["results-json", "cell-converters"], "jeremy"));

        var status = JsonDocument.Parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "column", ct)).RootElement
            .GetProperty("nodes").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!);
        var ready = JsonDocument.Parse(await PlanTools.NextReadyNodes(_host.Plans, _host.Reader, "column", ct)).RootElement
            .EnumerateArray().Select(x => x.GetProperty("node")).ToList();

        ready.Count.ShouldBeGreaterThan(0);
        foreach (var entry in ready)
        {
            var id = entry.GetProperty("id").GetString()!;
            foreach (var field in new[] { "approvedForAgents", "approvable" })
                entry.GetProperty(field).GetRawText().ShouldBe(status[id].GetProperty(field).GetRawText(), $"{id}.{field}");
        }

        ready.Single(x => x.GetProperty("id").GetString() == "results-json").GetProperty("approvedForAgents").GetProperty("by").GetString().ShouldBe("jeremy");
    }

    // ------------------------------------------------------------------- people only

    [Fact]
    public void a_worker_can_never_approve_its_own_node()
    {
        // An agent that could approve its own work is no checkpoint. The go-ahead has an MCP twin only as the plan's live lead
        // relaying a person's word (stoat#244), refused on a node the lead holds itself.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("approve") || x.Contains("expedite") || x.Contains("priorit"))
            .ShouldBe(["approve_for_agents"]);
    }

    [Fact]
    public async Task plan_authoring_over_mcp_cannot_set_a_go_ahead()
    {
        await seed();

        // The document has no word for either: a node that says so is refused, not quietly dropped.
        foreach (var key in new[] { "expedited: true", "expedite: true", "approved_for_agents: true" })
        {
            var json = JsonDocument.Parse(await PlanTools.ImportPlan(_host.Bus,
                Document.Replace("    issue: 571", $"    issue: 571\n    {key}"), "agent-a", cancellationToken: ct)).RootElement;
            json.TryGetProperty("error", out _).ShouldBeTrue(key);
        }

        (await node("results-json")).ApprovedForAgents.ShouldBeNull();
        (await history()).ShouldNotContain(x => x.Data is NodeApprovedForAgents);
    }
}
