using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// What a person's controls no longer include: the go-ahead (critterstack#41) and, earlier, expediting a node. Each test
/// refuses one way they could come back quietly.
/// </summary>
public class PersonControlsTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("person-controls");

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

    // ------------------------------------------------------------------- the go-ahead is gone (critterstack#41)

    [Fact]
    public void no_tool_route_launch_or_need_offers_a_go_ahead()
    {
        // It was a person's permission for an agent to take an issue node: launch control, which critterstack does not do.
        RelayedControls.Tools().Select(x => x.Name).ShouldNotContain("approve_for_agents");
        NodeNeeds.All.ShouldNotContain("go-ahead");
        typeof(LaunchReasons).GetFields().Select(x => x.GetValue(null)).ShouldNotContain("go-ahead");

        var routes = typeof(PlanTools).Assembly.GetTypes().SelectMany(x => x.GetMethods())
            .SelectMany(x => x.GetCustomAttributes(true)).OfType<Wolverine.Http.WolverineHttpMethodAttribute>().Select(x => x.Template);
        routes.ShouldNotContain(x => x.EndsWith("/approve"));
    }

    [Fact]
    public async Task a_bound_issue_is_free_to_take_on_plan_status_and_next_ready_nodes_alike()
    {
        await seed();

        (await node("results-json")).Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Next);
        (await node("results-json")).Needs.ShouldBeEmpty();
        (await node("unbound")).Needs.ShouldBe([NodeNeeds.Bind]);

        var ready = JsonDocument.Parse(await PlanTools.NextReadyNodes(_host.Plans, _host.Reader, "column", cancellationToken: ct)).RootElement;
        ready.ToString().ShouldNotContain("go-ahead");
    }

    // ------------------------------------------------------------------- people only

    [Fact]
    public void no_tool_approves_expedites_or_prioritizes_a_node()
    {
        RelayedControls.Tools().Select(x => x.Name).Where(x => x.Contains("approve") || x.Contains("expedite") || x.Contains("priorit"))
            .ShouldBeEmpty();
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

        (await history()).ShouldNotContain(x => x.Data is NodeApprovedForAgents);
    }
}
