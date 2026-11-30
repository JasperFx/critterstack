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
    public async Task plan_status_and_next_ready_nodes_agree_on_every_go_ahead_and_expedite()
    {
        await seed();
        await send(new ApproveNodesForAgents("column", ["results-json", "cell-converters"], "jeremy"));
        await send(new ExpediteNode("column", "cell-converters", "jeremy"));

        var status = JsonDocument.Parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "column", ct)).RootElement
            .GetProperty("nodes").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString()!);
        var ready = JsonDocument.Parse(await PlanTools.NextReadyNodes(_host.Plans, _host.Reader, "column", ct)).RootElement
            .EnumerateArray().Select(x => x.GetProperty("node")).ToList();

        ready.Count.ShouldBeGreaterThan(0);
        foreach (var entry in ready)
        {
            var id = entry.GetProperty("id").GetString()!;
            foreach (var field in new[] { "approvedForAgents", "expedited", "approvable" })
                entry.GetProperty(field).GetRawText().ShouldBe(status[id].GetProperty(field).GetRawText(), $"{id}.{field}");
        }

        ready.Single(x => x.GetProperty("id").GetString() == "results-json").GetProperty("approvedForAgents").GetProperty("by").GetString().ShouldBe("jeremy");
        ready.Single(x => x.GetProperty("id").GetString() == "cell-converters").GetProperty("expedited").GetProperty("by").GetString().ShouldBe("jeremy");
    }

    // ------------------------------------------------------------------- stoat#131: expedite

    [Fact]
    public async Task a_person_expedites_a_node_and_the_status_says_who()
    {
        await seed();

        (await send(new ExpediteNode("column", "slice", "jeremy"))).EventsAppended.ShouldBe(1);
        (await send(new ExpediteNode("column", "slice", "jeremy"))).EventsAppended.ShouldBe(0);
        (await node("slice")).Expedited.ShouldNotBeNull().By.ShouldBe("jeremy");

        (await send(new WithdrawExpedite("column", "slice", "jeremy"))).EventsAppended.ShouldBe(1);
        (await node("slice")).Expedited.ShouldBeNull();
        (await send(new WithdrawExpedite("column", "slice", "jeremy"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task only_a_node_the_runner_launches_can_be_expedited()
    {
        await seed();

        var refused = await send(new ExpediteNode("column", "ship", "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("only the nodes the plan runner launches");
    }

    [Fact]
    public async Task an_expedite_survives_a_change_to_the_node_but_not_binding_it_to_other_work()
    {
        await seed();
        await send(new ExpediteNode("column", "results-json", "jeremy"));

        // Its turn, not what it says: retitling it keeps it at the head of the queue...
        (await send(new ChangePlanNode("column",
            new NodeSpec { Id = "results-json", Kind = "issue", Repo = "bobcat", Issue = 571, Title = "Results as JSON", DependsOn = [] },
            "jeremy"))).EventsAppended.ShouldBeGreaterThan(0);
        (await node("results-json")).Expedited.ShouldNotBeNull();

        // ...but a different issue is different work.
        await send(new BindPlanNode("column", "results-json", "JasperFx/bobcat", 999, null, "agent"));
        (await node("results-json")).Expedited.ShouldBeNull();
    }

    [Fact]
    public async Task an_import_neither_carries_nor_clears_an_expedite()
    {
        await seed();
        await send(new ExpediteNode("column", "slice", "jeremy"));

        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("column")!.Document!);
        yaml.ShouldNotContain("expedite");
        yaml.ShouldNotContain("jeremy");
        (await send(new ImportPlan("column", yaml, "file"))).EventsAppended.ShouldBe(0);

        (await node("slice")).Expedited.ShouldNotBeNull();
    }

    [Fact]
    public void a_done_node_is_never_expedited_however_it_was_asked()
    {
        var parsed = PlanParser.Parse(Document);
        parsed.Errors.ShouldBeEmpty();
        var document = parsed.Document! with
        {
            Expedited = new Dictionary<string, AgentApproval>
            {
                ["results-json"] = new("jeremy", DateTimeOffset.UtcNow),
                ["cell-converters"] = new("jeremy", DateTimeOffset.UtcNow),
            }
        };
        var cache = new GitHubStatusCache();
        cache.Upsert(new GitHubObservation("JasperFx/bobcat#571", "issue", "closed", "t", [], [], [], false, DateTimeOffset.UtcNow));
        cache.Upsert(new GitHubObservation("JasperFx/bobcat#572", "issue", "open", "t", [], [], [], false, DateTimeOffset.UtcNow));

        var nodes = PlanStatus.For(new RegisteredPlan("column", PlanSource.Store, document, null, DateTimeOffset.UtcNow, []),
            ObservationStores.Empty() with { GitHub = cache }).Nodes.ToDictionary(x => x.Id);

        nodes["results-json"].Status.ShouldBe("done");
        nodes["results-json"].Expedited.ShouldBeNull();
        nodes["results-json"].Approvable.ShouldBeFalse();
        nodes["cell-converters"].Expedited.ShouldNotBeNull();
    }

    // ------------------------------------------------------------------- people only

    [Fact]
    public void a_worker_can_never_approve_or_expedite_its_own_node()
    {
        // An agent that could approve its own work, or move its own node to the head of the queue, is no checkpoint. Both have an
        // MCP twin only as the plan's live lead relaying a person's word (stoat#244), refused on a node the lead holds itself.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("approve") || x.Contains("expedite") || x.Contains("priorit"))
            .Order().ShouldBe(["approve_for_agents", "expedite_node"]);
    }

    [Fact]
    public async Task plan_authoring_over_mcp_cannot_set_an_expedite_or_a_go_ahead()
    {
        await seed();

        // The document has no word for either: a node that says so is refused, not quietly dropped.
        foreach (var key in new[] { "expedited: true", "expedite: true", "approved_for_agents: true" })
        {
            var json = JsonDocument.Parse(await PlanTools.ImportPlan(_host.Bus, new Stoat.Coordination.PlanRunners.PlanRunnerRegistry(),
                Document.Replace("    issue: 571", $"    issue: 571\n    {key}"), "agent-a", cancellationToken: ct)).RootElement;
            json.TryGetProperty("error", out _).ShouldBeTrue(key);
        }

        (await node("results-json")).Expedited.ShouldBeNull();
        (await node("results-json")).ApprovedForAgents.ShouldBeNull();
        (await history()).ShouldNotContain(x => x.Data is NodeExpedited || x.Data is NodeApprovedForAgents);
    }
}
