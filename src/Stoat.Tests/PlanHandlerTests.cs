using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// Plans as events, against the real store (issue #5): every planning step is a command to
/// <see cref="PlanHandler"/>, the stream is the record, the reader hands back the same
/// <see cref="RegisteredPlan"/> shape the status derivation always consumed. The refusals are
/// the parser's own messages, because the rules are the parser's own code.
/// </summary>
public class PlanHandlerTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("plans");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<RegisteredPlan?> load(string slug) => (await _host.Plans.LoadAsync(ct)).Find(slug);

    private static NodeSpec node(string id, string kind, string? repo = null, int? issue = null,
        string? package = null, string? bump = null, params string[] dependsOn)
        => new() { Id = id, Kind = kind, Repo = repo, Issue = issue, Package = package, Bump = bump, DependsOn = dependsOn.ToList() };

    private async Task givenPlan(string slug = "epic")
    {
        (await send(new CreatePlan(slug, "The Epic", null, new Dictionary<string, string> { ["bobcat"] = "JasperFx/bobcat" }, "agent-a")))
            .Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_plan_is_built_step_by_step_and_reads_back_as_a_document()
    {
        await givenPlan();

        (await send(new AddPlanNode("epic", node("first", "issue", repo: "bobcat", issue: 1), "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new AddPlanNode("epic", node("ship", "publish", package: "Stoat", bump: "minor"), "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new LinkPlanNodes("epic", "ship", "first", "agent-a"))).Succeeded.ShouldBeTrue();

        var plan = await load("epic");
        plan.ShouldNotBeNull();
        plan.Source.ShouldBe(PlanSource.Store);
        plan.Document!.Title.ShouldBe("The Epic");
        plan.Document.FindNode("first")!.Repo.ShouldBe("JasperFx/bobcat"); // alias resolved
        plan.Document.FindNode("ship")!.DependsOn.ShouldBe(["first"]);
        plan.Document.InDependencyOrder.Select(x => x.Id).ShouldBe(["first", "ship"]);

        // The status derivation reads it like any plan.
        var status = PlanStatus.For(plan, ObservationStores.Empty());
        status.Nodes.Select(x => x.Id).ShouldBe(["first", "ship"]);
    }

    [Fact]
    public async Task the_history_is_who_did_what_when()
    {
        await givenPlan();
        await send(new AddPlanNode("epic", node("first", "issue", repo: "bobcat"), "agent-a"));
        await send(new BindPlanNode("epic", "first", null, 42, null, "agent-b"));

        var history = await PlanHistory.LoadAsync(_host.Store, "epic", ct);

        history.Select(x => x.Type).ShouldBe(["plan_created", "node_added", "node_bound"]);
        history.Select(x => x.By).ShouldBe(["agent-a", "agent-a", "agent-b"]);
        ((NodeBound)history[2].Data).Issue.ShouldBe(42);
    }

    [Fact]
    public async Task edits_that_would_break_the_plan_are_refused_with_the_parsers_messages()
    {
        await givenPlan();
        await send(new AddPlanNode("epic", node("a", "test-run-gate"), "agent-a"));
        await send(new AddPlanNode("epic", node("b", "test-run-gate", dependsOn: "a"), "agent-a"));

        // Unknown dependency on add.
        var dangling = await send(new AddPlanNode("epic", node("c", "test-run-gate", dependsOn: "nope"), "agent-a"));
        dangling.Succeeded.ShouldBeFalse();
        dangling.Errors.Single().ShouldContain("depends on unknown node 'nope'");

        // A cycle on link.
        var cycle = await send(new LinkPlanNodes("epic", "a", "b", "agent-a"));
        cycle.Succeeded.ShouldBeFalse();
        cycle.Errors.Single().ShouldContain("dependency cycle");

        // Wrong field for the kind.
        var wrongField = await send(new AddPlanNode("epic", node("d", "test-run-gate", package: "X"), "agent-a"));
        wrongField.Succeeded.ShouldBeFalse();
        wrongField.Errors.Single().ShouldContain("'package' does not apply");

        // Duplicate id.
        (await send(new AddPlanNode("epic", node("a", "test-run-gate"), "agent-a"))).Errors.Single().ShouldContain("already exists");

        // Removing a node others depend on is a decision, not a side effect.
        var remove = await send(new RemovePlanNode("epic", "a", "agent-a"));
        remove.Succeeded.ShouldBeFalse();
        remove.Errors.Single().ShouldContain("depended on by b");

        // Nothing above reached the stream.
        (await PlanHistory.LoadAsync(_host.Store, "epic", ct)).Count.ShouldBe(3);

        // Unlink, then remove, works.
        (await send(new UnlinkPlanNodes("epic", "b", "a", "agent-a"))).Succeeded.ShouldBeTrue();
        (await send(new RemovePlanNode("epic", "a", "agent-a"))).Succeeded.ShouldBeTrue();
        (await load("epic"))!.Document!.Nodes.Select(x => x.Id).ShouldBe(["b"]);
    }

    [Fact]
    public async Task binding_materializes_an_unrealized_node()
    {
        await givenPlan();
        await send(new AddPlanNode("epic", node("todo", "issue", repo: "bobcat"), "agent-a"));

        PlanStatus.For((await load("epic"))!, ObservationStores.Empty()).Nodes.Single().Status.ShouldBe("unrealized");

        (await send(new BindPlanNode("epic", "todo", null, 7, null, "agent-a"))).Succeeded.ShouldBeTrue();
        (await load("epic"))!.Document!.FindNode("todo")!.Issue.ShouldBe(7);

        // Not unrealized any more — unknown until the poller sees it, which is the honest next state.
        PlanStatus.For((await load("epic"))!, ObservationStores.Empty()).Nodes.Single().Status.ShouldBe("unknown");

        // A publish node has nothing to bind to.
        await send(new AddPlanNode("epic", node("ship", "publish", package: "X", bump: "fix"), "agent-a"));
        (await send(new BindPlanNode("epic", "ship", null, 1, null, "agent-a"))).Errors.Single().ShouldContain("only issue and pr nodes bind");
    }

    [Fact]
    public async Task importing_a_document_twice_records_nothing_and_a_change_records_only_the_diff()
    {
        const string v1 =
            """
            schema: 1
            plan: imported
            title: Imported
            nodes:
              - id: a
                kind: test-run-gate
              - id: b
                kind: test-run-gate
                depends_on: [a]
            """;

        var first = await send(new ImportPlan("imported", v1, "file:imported.yaml"));
        first.Succeeded.ShouldBeTrue();
        first.EventsAppended.ShouldBe(3); // created + 2 nodes

        var again = await send(new ImportPlan("imported", v1, "file:imported.yaml"));
        again.Succeeded.ShouldBeTrue();
        again.EventsAppended.ShouldBe(0);

        const string v2 =
            """
            schema: 1
            plan: imported
            title: Imported, renamed
            nodes:
              - id: a
                kind: test-run-gate
              - id: c
                kind: test-run-gate
                depends_on: [a]
            """;

        var changed = await send(new ImportPlan("imported", v2, "agent-a"));
        changed.Succeeded.ShouldBeTrue();

        var history = await PlanHistory.LoadAsync(_host.Store, "imported", ct);
        history.Skip(3).Select(x => x.Type).ShouldBe(["plan_header_changed", "node_removed", "node_added"]);
        history.Skip(3).Select(x => x.By).ShouldAllBe(x => x == "agent-a");

        var plan = (await load("imported"))!;
        plan.Document!.Title.ShouldBe("Imported, renamed");
        plan.Document.Nodes.Select(x => x.Id).ShouldBe(["a", "c"]);

        // A document that does not parse is refused before anything is decided.
        (await send(new ImportPlan("imported", "schema: 1\nplan: imported\nnodes: []\n", "agent-a")))
            .Errors.Single().ShouldContain("at least one node");
    }

    [Fact]
    public async Task archiving_takes_a_plan_out_of_the_active_set_but_keeps_its_history()
    {
        await givenPlan();
        await send(new AddPlanNode("epic", node("a", "test-run-gate"), "agent-a"));

        (await send(new ArchivePlan("epic", "agent-a"))).Succeeded.ShouldBeTrue();

        (await load("epic")).ShouldBeNull();
        (await PlanHistory.LoadAsync(_host.Store, "epic", ct)).Select(x => x.Type).Last().ShouldBe("plan_archived");

        // Gone from the active set means its slug can be created anew — a fresh stream of events.
        (await send(new AddPlanNode("epic", node("b", "test-run-gate"), "agent-a"))).NotFound.ShouldBeTrue();
        (await send(new CreatePlan("epic", "Second life", null, null, "agent-b"))).Succeeded.ShouldBeTrue();
        (await load("epic"))!.Document!.Title.ShouldBe("Second life");
    }

    [Fact]
    public async Task a_missing_plan_is_not_found_and_a_duplicate_create_is_refused()
    {
        (await send(new AddPlanNode("nope", node("a", "test-run-gate"), "agent-a"))).NotFound.ShouldBeTrue();

        await givenPlan();
        var twice = await send(new CreatePlan("epic", "Again", null, null, "agent-a"));
        twice.Succeeded.ShouldBeFalse();
        twice.Errors.Single().ShouldContain("already exists");
    }

    [Fact]
    public async Task the_directory_feeder_imports_files_and_is_idempotent()
    {
        var plansPath = Path.Combine(Path.GetTempPath(), "stoat-tests", $"feeder_{Guid.NewGuid():N}");
        Directory.CreateDirectory(plansPath);
        File.WriteAllText(Path.Combine(plansPath, "one.yaml"),
            """
            schema: 1
            plan: one
            nodes:
              - id: a
                kind: test-run-gate
            """);
        File.WriteAllText(Path.Combine(plansPath, "broken.yaml"), "schema: 1\nplan: broken\n");

        try
        {
            var importer = _host.Services.GetRequiredService<PlanImporter>();

            var first = await importer.ImportDirectoryAsync(plansPath, ct);
            first.Imported.ShouldBe(1);
            first.Failed.ShouldBe(1);
            first.Errors.Single().ShouldStartWith("broken.yaml:");

            var second = await importer.ImportDirectoryAsync(plansPath, ct);
            second.Imported.ShouldBe(0);
            second.Unchanged.ShouldBe(1);

            (await load("one"))!.Source.ShouldBe(PlanSource.Store);
            (await PlanHistory.LoadAsync(_host.Store, "one", ct)).First().By.ShouldBe("file:one.yaml");
        }
        finally
        {
            try { Directory.Delete(plansPath, recursive: true); }
            catch { }
        }
    }
}
