using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// Dependencies cross plans (decided 2026-08-21): a node's home plan owns it, other plans borrow
/// it with a qualified <c>plan/node</c> reference, the derivation runs over every plan in one
/// global order, and a junction's transitive dependents across plans are its leverage. Pure
/// derivation tests over in-memory snapshots, then the handler's cross-plan validation against
/// the real store.
/// </summary>
public class CrossPlanDerivationTests
{
    private static RegisteredPlan plan(string yaml)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan(result.Document!.Plan, PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);
    }

    // The upstream release train: one issue, one publish. Two downstream plans each have an
    // issue that must land BEFORE the publish (they feed it) and a consume that waits on it.
    private static readonly RegisteredPlan jasperfx = plan(
        """
        schema: 1
        plan: jasperfx-2-54
        color: "#2563eb"
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/jasperfx
            issue: 700
          - id: publish
            kind: publish
            package: JasperFx.Events
            version: 2.54.0
            depends_on: [fix, critterwatch/upstream-fix, wolverine/upstream-fix]
        """);

    private static readonly RegisteredPlan critterwatch = plan(
        """
        schema: 1
        plan: critterwatch
        color: "#16a34a"
        nodes:
          - id: upstream-fix
            kind: issue
            repo: JasperFx/jasperfx
            issue: 701
          - id: consume
            kind: consume
            repo: JasperFx/CritterWatch
            package: JasperFx.Events
            depends_on: [jasperfx-2-54/publish]
          - id: gate
            kind: test-run-gate
            depends_on: [consume]
        """);

    private static readonly RegisteredPlan wolverine = plan(
        """
        schema: 1
        plan: wolverine
        color: "#d97706"
        nodes:
          - id: upstream-fix
            kind: issue
            repo: JasperFx/jasperfx
            issue: 702
          - id: consume
            kind: consume
            repo: JasperFx/wolverine
            package: JasperFx.Events
            depends_on: [jasperfx-2-54/publish]
        """);

    private static GitHubObservation issue(int number, string state)
        => new($"JasperFx/jasperfx#{number}", "issue", state, "t", [], [], [], false, DateTimeOffset.UtcNow);

    [Fact]
    public void a_junction_waits_on_nodes_from_every_plan_and_its_leverage_counts_across_plans()
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(issue(700, "closed"));
        gitHub.Upsert(issue(701, "closed"));
        gitHub.Upsert(issue(702, "open")); // wolverine's upstream fix is the one thing left
        var stores = ObservationStores.Empty() with { GitHub = gitHub };

        var all = PlanStatus.ForAll(new PlanRegistry([jasperfx, critterwatch, wolverine]), stores);

        var publish = all["jasperfx-2-54"].Nodes.Single(x => x.Id == "publish");
        publish.Ready.ShouldBeFalse(); // wolverine/upstream-fix is open
        publish.Unblocks.ShouldBe(3); // critterwatch consume + gate, wolverine consume
        publish.UnblocksPlans.ShouldBe(["critterwatch", "wolverine"]);
        publish.Plan.ShouldBe("jasperfx-2-54");
        publish.Color.ShouldBe("#2563eb");

        // The one open upstream fix is the highest-leverage ready node: it unblocks the publish
        // and everything behind it, in two other plans.
        var wolverineFix = all["wolverine"].Nodes.Single(x => x.Id == "upstream-fix");
        wolverineFix.Ready.ShouldBeTrue();
        wolverineFix.Unblocks.ShouldBe(4); // publish, cw consume, cw gate, wolverine consume
        wolverineFix.UnblocksPlans.ShouldBe(["critterwatch", "jasperfx-2-54"]);

        // Downstream consumes are not ready: their dependency lives in another plan and is not done.
        all["critterwatch"].Nodes.Single(x => x.Id == "consume").Ready.ShouldBeFalse();
        all["critterwatch"].Ready.ShouldBeEmpty(); // its upstream fix is done, the rest waits on the junction
    }

    [Fact]
    public void a_node_says_which_of_its_dependencies_are_not_done_in_any_plan()
    {
        // What a merge-on-green PR waits on, spelled as the plan spells it, across plans too.
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(issue(700, "closed"));
        gitHub.Upsert(issue(701, "open"));
        gitHub.Upsert(issue(702, "open"));
        var all = PlanStatus.ForAll(new PlanRegistry([jasperfx, critterwatch, wolverine]), ObservationStores.Empty() with { GitHub = gitHub });

        all["jasperfx-2-54"].Nodes.Single(x => x.Id == "publish").Unmet.ShouldBe(["critterwatch/upstream-fix", "wolverine/upstream-fix"]);
        all["jasperfx-2-54"].Nodes.Single(x => x.Id == "fix").Unmet.ShouldBeNull();
    }

    [Fact]
    public void borrowed_nodes_come_with_their_owners_plan_and_colour()
    {
        var all = PlanStatus.ForAll(new PlanRegistry([jasperfx, critterwatch, wolverine]), ObservationStores.Empty());

        var borrowed = all["critterwatch"].Borrowed.Single();
        borrowed.Id.ShouldBe("publish");
        borrowed.Plan.ShouldBe("jasperfx-2-54");
        borrowed.Color.ShouldBe("#2563eb");

        // And the upstream plan borrows from both downstream plans.
        all["jasperfx-2-54"].Borrowed.Select(x => $"{x.Plan}/{x.Id}").ShouldBe(["critterwatch/upstream-fix", "wolverine/upstream-fix"]);
    }

    [Fact]
    public void a_reference_to_a_plan_that_is_not_loaded_is_simply_never_done()
    {
        // Single-plan derivation of a plan that borrows: the borrowed node is missing, so the
        // consume never becomes ready — the honest answer, not a crash.
        var view = PlanStatus.For(critterwatch, ObservationStores.Empty());
        view.Nodes.Single(x => x.Id == "consume").Ready.ShouldBeFalse();
        view.Borrowed.ShouldBeEmpty();
    }
}

public class CrossPlanHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("cross-plan");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private static NodeSpec gate(string id, params string[] dependsOn)
        => new() { Id = id, Kind = "test-run-gate", DependsOn = dependsOn.ToList() };

    private async Task givenTwoPlans()
    {
        (await send(new CreatePlan("up", "Upstream", null, null, "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new AddPlanNode("up", gate("publish"), "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new CreatePlan("down", "Downstream", null, null, "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new AddPlanNode("down", gate("consume"), "agent-a"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task linking_across_plans_works_and_is_validated_against_the_other_plan()
    {
        await givenTwoPlans();

        (await send(new LinkPlanNodes("down", "consume", "up/publish", "agent-a"))).Succeeded.ShouldBeTrue();

        var all = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), ObservationStores.Empty());
        all["down"].Nodes.Single().DependsOn.ShouldBe(["up/publish"]);
        all["down"].Borrowed.Single().Plan.ShouldBe("up");
        all["up"].Nodes.Single().Unblocks.ShouldBe(1);
        all["up"].Nodes.Single().UnblocksPlans.ShouldBe(["down"]);

        // No such plan / node.
        (await send(new LinkPlanNodes("down", "consume", "nope/publish", "agent-a")))
            .Errors.Single().ShouldContain("not a node in an active plan");
        (await send(new LinkPlanNodes("down", "consume", "up/nope", "agent-a")))
            .Errors.Single().ShouldContain("not a node in an active plan");

        // Qualifying your own plan is a mistake worth naming.
        (await send(new AddPlanNode("down", gate("other", "down/consume"), "agent-a")))
            .Errors.Single().ShouldContain("is in this plan");
    }

    [Fact]
    public async Task a_cycle_across_plans_is_refused_with_its_path()
    {
        await givenTwoPlans();
        (await send(new LinkPlanNodes("down", "consume", "up/publish", "agent-a"))).Succeeded.ShouldBeTrue();

        var cycle = await send(new LinkPlanNodes("up", "publish", "down/consume", "agent-a"));
        cycle.Succeeded.ShouldBeFalse();
        cycle.Errors.Single().ShouldContain("dependency cycle across plans");
        cycle.Errors.Single().ShouldContain("up/publish");
    }

    [Fact]
    public async Task a_node_borrowed_by_another_plan_cannot_be_removed_from_under_it()
    {
        await givenTwoPlans();
        await send(new LinkPlanNodes("down", "consume", "up/publish", "agent-a"));

        var remove = await send(new RemovePlanNode("up", "publish", "agent-a"));
        remove.Succeeded.ShouldBeFalse();
        remove.Errors.Single().ShouldContain("down/consume");
    }

    [Fact]
    public async Task every_plan_gets_a_distinct_server_assigned_colour_and_can_change_it()
    {
        (await send(new CreatePlan("one", "One", null, null, "agent-a"))).Plan!.Color.ShouldBe(PlanColors.Palette[0]);
        (await send(new CreatePlan("two", "Two", null, null, "agent-a"))).Plan!.Color.ShouldBe(PlanColors.Palette[1]);

        // Explicit wins, and shows on the derived status and the summary.
        (await send(new CreatePlan("three", "Three", null, null, "agent-a", "#123456"))).Plan!.Color.ShouldBe("#123456");
        var registry = await _host.Plans.LoadAsync(ct);
        PlanStatus.ForAll(registry, ObservationStores.Empty())["three"].Color.ShouldBe("#123456");
        PlanViews.Summarize(registry.Find("three")!).Color.ShouldBe("#123456");

        (await send(new ChangePlanHeader("three", null, null, null, "agent-a", "#abcdef"))).Plan!.Color.ShouldBe("#abcdef");
        (await send(new ChangePlanHeader("three", null, null, null, "agent-a", "red"))).Errors.Single().ShouldContain("#rrggbb");
    }
}
