using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>stoat#101: a plan's shared resources and the nodes that use them, as authored and as the board shows them.</summary>
public class PlanResourcesTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("resources");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Document =
        """
        schema: 1
        plan: outbox
        resources:
          postgres: {}
        nodes:
          - id: marten
            kind: test-run-gate
            uses: [postgres]
          - id: core
            kind: test-run-gate
        """;

    [Fact]
    public void a_node_using_what_the_plan_does_not_declare_is_refused_and_a_capacity_is_at_least_one()
    {
        PlanParser.Parse(Document.Replace("uses: [postgres]", "uses: [postgress]")).Errors
            .ShouldContain("node 'marten' uses 'postgress', which the plan does not declare under 'resources'");
        PlanParser.Parse(Document.Replace("postgres: {}", "postgres: { capacity: 0 }")).Errors
            .ShouldContain(x => x.Contains("capacity must be at least 1"));
        PlanParser.Parse(Document)!.Document!.Resources.ShouldBe(new Dictionary<string, int> { ["postgres"] = 1 });
    }

    [Fact]
    public async Task a_resource_a_node_still_uses_cannot_be_removed_and_an_undeclared_one_cannot_be_used()
    {
        (await send(new ImportPlan("outbox", Document, "seed"))).Succeeded.ShouldBeTrue();

        (await send(new DeclarePlanResources("outbox", new Dictionary<string, int> { ["sqlserver"] = 1 }, "jeremy")))
            .Errors.ShouldContain("node 'marten' uses 'postgres', which the plan does not declare under 'resources'");
        (await send(new AddPlanNode("outbox", new NodeSpec { Id = "ef", Kind = "test-run-gate", Uses = ["oracle"], DependsOn = [] }, "agent")))
            .Errors.ShouldContain("node 'ef' uses 'oracle', which the plan does not declare under 'resources'");

        (await send(new DeclarePlanResources("outbox", new Dictionary<string, int> { ["postgres"] = 2, ["sqlserver"] = 1 }, "jeremy"))).EventsAppended.ShouldBe(1);
        (await _host.Plans.LoadAsync(ct)).Find("outbox")!.Document!.Resources["postgres"].ShouldBe(2);
    }

    [Fact]
    public void a_ready_node_a_runner_holds_back_says_what_it_waits_on_and_stays_ready()
    {
        var plan = new RegisteredPlan("outbox", PlanSource.Store, PlanParser.Parse(Document).Document, null, DateTimeOffset.UtcNow, []);
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([], null, DateTimeOffset.UtcNow));
        var stores = ObservationStores.Empty() with
        {
            Runs = runs,
            ResourceWaits = new ResourceWaitCache([("outbox", "marten", ["postgres"])])
        };

        var marten = PlanStatus.For(plan, stores).Nodes.Single(x => x.Id == "marten");
        marten.WaitingOn.ShouldBe(["postgres"]);
        marten.Ready.ShouldBeTrue();
        marten.Status.ShouldBe("waiting");
    }
}
