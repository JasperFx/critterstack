using System.Text.Json;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// Plan-from-model against a real store (critterstack#7): the merged model the server holds, the plan as it stands, and the
/// ordinary <see cref="ImportPlan"/> diff. A re-run on an unchanged model records nothing, and a slice dropped from the board
/// stays in the plan once somebody worked on it.
/// </summary>
public class PlanFromModelRunTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;
    private readonly string _consoleData = Directory.CreateTempSubdirectory("critterstack-plan-from-model-").FullName;
    private EventModelStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("plan-from-model");
        _store = new EventModelStore(_consoleData);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_consoleData, recursive: true); } catch (IOException) { }
    }

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private sealed class NoRepositories : IRepositoryIdentity
    {
        public string? SlugFor(string path) => null;
    }

    private static TypeDescriptor type(string name) => new(name, $"Shop.{name}", "Shop");

    private static EventModelSliceDescriptor command(string name, string emits, string spec)
        => new(name, null, null, type(name), null, [type(emits)], [], [])
        {
            Pattern = SlicePattern.Command, Domain = "Ordering", Specifications = [new SpecificationDescriptor(spec)]
        };

    private static EventModelSliceDescriptor view(string name, params string[] reads)
        => new(name, null, null, null, null, [], [], [type(name)])
        {
            Pattern = SlicePattern.View, Domain = "Ordering", ConsumedEvents = reads.Select(type).ToList(),
            Specifications = [new SpecificationDescriptor($"Ordering/{name} shows")]
        };

    private static EventModelDescriptor shop(bool cancel = true)
        => new("Shop", cancel
            ? [command("PlaceOrder", "OrderPlaced", "Ordering/placing"), command("CancelOrder", "OrderCancelled", "Ordering/cancelling"), view("OrderSummary", "OrderPlaced", "OrderCancelled")]
            : [command("PlaceOrder", "OrderPlaced", "Ordering/placing"), view("OrderSummary", "OrderPlaced")]);

    private static JsonElement json(EventModelDescriptor model)
        => JsonSerializer.SerializeToElement(model, EventModelStore.Wire);

    private Task<PlanFromModelResult> run(PlanFromModelRequest request, bool fromAgent = false)
        => PlanFromModelRun.RunAsync(request, _store, new NoRepositories(), _host.Plans, _host.Reader, _host.Bus, "jeremy", fromAgent, ct);

    private Task<PlanFromModelResult> run(EventModelDescriptor model, bool dryRun = false)
        => run(new PlanFromModelRequest { Descriptor = json(model), DryRun = dryRun });

    private async Task<PlanDocument?> plan(string slug) => (await _host.Plans.LoadAsync(ct)).Find(slug)?.Document;

    [Fact]
    public async Task a_model_makes_a_plan_and_a_re_run_on_the_same_model_records_nothing()
    {
        var first = await run(shop());
        first.Errors.ShouldBeEmpty();
        first.Creates.ShouldBeTrue();
        first.EventsAppended.ShouldBeGreaterThan(0);

        var document = (await plan("shop")).ShouldNotBeNull();
        document.Nodes.Select(x => x.Id).ShouldBe(["place-order", "cancel-order", "order-summary", "gate-ordering", "review"]);
        document.Branch.ShouldBe("shop");

        var again = await run(shop());
        again.Errors.ShouldBeEmpty();
        again.Creates.ShouldBeFalse();
        again.EventsAppended.ShouldBe(0);
        again.Added.ShouldBeEmpty();
        again.Changed.ShouldBeEmpty();
        again.Removed.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_slice_added_on_the_board_is_added_by_the_re_run()
    {
        (await run(shop(cancel: false))).Errors.ShouldBeEmpty();

        var again = await run(shop());

        again.Added.ShouldBe(["cancel-order"]);
        again.Changed.ShouldBe(["order-summary", "gate-ordering"]);
        again.EventsAppended.ShouldBe(3);
        (await plan("shop"))!.FindNode("order-summary")!.DependsOn.ShouldBe(["place-order", "cancel-order"]);
    }

    [Fact]
    public async Task a_slice_dropped_from_the_board_with_nobody_on_it_is_removed()
    {
        (await run(shop())).Errors.ShouldBeEmpty();

        var again = await run(shop(cancel: false));

        again.Errors.ShouldBeEmpty();
        again.Removed.ShouldBe(["cancel-order"]);
        again.Kept.ShouldBeEmpty();
        (await plan("shop"))!.FindNode("cancel-order").ShouldBeNull();
    }

    [Fact]
    public async Task a_slice_dropped_from_the_board_is_never_removed_once_someone_claimed_it()
    {
        (await run(shop())).Errors.ShouldBeEmpty();

        var claimed = await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode(NodeClaim.KeyFor("shop", "cancel-order"), "shop", "cancel-order", "worker-1", NodeClaim.DefaultLease), ct);
        claimed.Claim.ShouldNotBeNull();
        // Released, it still counts: the claim's reports and steps are on its stream
        (await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor("shop", "cancel-order"), "worker-1"), ct)).Released.ShouldBeTrue();

        var again = await run(shop(cancel: false));

        again.Errors.ShouldBeEmpty();
        again.Removed.ShouldBeEmpty();
        again.Kept.ShouldHaveSingleItem().Id.ShouldBe("cancel-order");
        again.Kept[0].Why.ShouldStartWith("claimed by worker-1");

        var document = (await plan("shop"))!;
        document.FindNode("cancel-order").ShouldNotBeNull();
        document.FindNode("order-summary")!.DependsOn.ShouldBe(["place-order"]);
    }

    [Fact]
    public async Task a_dry_run_says_what_would_change_and_records_nothing()
    {
        var dry = await run(shop(), dryRun: true);

        dry.Errors.ShouldBeEmpty();
        dry.DryRun.ShouldBeTrue();
        dry.Creates.ShouldBeTrue();
        dry.Yaml.ShouldNotBeNull().ShouldContain("plan: shop");
        dry.EventsAppended.ShouldBe(0);
        (await plan("shop")).ShouldBeNull();
    }

    [Fact]
    public async Task the_model_the_server_holds_is_read_and_the_gates_name_the_repository_it_was_pushed_from()
    {
        _store.TryStore(JsonSerializer.Serialize(shop(), EventModelStore.Wire), "Shop-Specs",
            EventModelPushOrigin.From("/code/shop", "JasperFx/shop", "main")).ShouldBeNull();

        var result = await run(new PlanFromModelRequest());

        result.Errors.ShouldBeEmpty();
        result.Model.ShouldBe("Shop");
        (await plan("shop"))!.FindNode("gate-ordering")!.Repo.ShouldBe("JasperFx/shop");
    }

    [Fact]
    public async Task with_no_model_pushed_it_says_so_and_makes_nothing()
    {
        var result = await run(new PlanFromModelRequest());

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldHaveSingleItem().ShouldContain("no Event Model has been pushed");
        (await run(new PlanFromModelRequest { Model = "Nope" })).Errors.ShouldHaveSingleItem().ShouldContain("no Event Model named 'Nope'");
    }

    [Fact]
    public async Task an_unknown_gate_grouping_is_refused()
    {
        (await run(new PlanFromModelRequest { Descriptor = json(shop()), Gates = "repository" }))
            .Errors.ShouldHaveSingleItem().ShouldContain("not one of: auto, module, chapter");
    }

    [Fact]
    public async Task the_mcp_tool_makes_the_plan_as_the_agent_and_starts_no_work()
    {
        _store.TryStore(JsonSerializer.Serialize(shop(), EventModelStore.Wire), "Shop-Specs").ShouldBeNull();

        var answer = await PlanTools.PlanFromModel(_host.Bus, _store, new NoRepositories(), _host.Plans, _host.Reader,
            "lead-agent", slug: "shop-plan", branch: "model/shop", cancellationToken: ct);

        using var parsed = JsonDocument.Parse(answer);
        parsed.RootElement.GetProperty("slug").GetString().ShouldBe("shop-plan");
        parsed.RootElement.GetProperty("eventsAppended").GetInt32().ShouldBeGreaterThan(0);

        var document = (await plan("shop-plan")).ShouldNotBeNull();
        document.Branch.ShouldBe("model/shop");
        // Nothing claimed: a plan is a work queue, and making one starts nothing
        (await _host.Reader.LoadAsync(ct)).Claims.All().ShouldBeEmpty();
    }
    // ------------------------------------------------------------------------------------------
    // critterstack#28: each gate's test step, from the spec run's half of the model
    // ------------------------------------------------------------------------------------------

    /// <summary>A checkout of the shop with its spec project, as write-specs lays it out, in the console's temp folder.</summary>
    private string shopCheckout()
    {
        var root = Path.Combine(_consoleData, "shop-checkout");
        Directory.CreateDirectory(Path.Combine(root, "Shop.Specs", "Ordering"));
        File.WriteAllText(Path.Combine(root, "Shop.Specs", "Shop.Specs.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit.v3" Version="4.0.2" /></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(root, "Shop.Specs", "Ordering", "PlaceOrder.cs"), "namespace Shop.Specs.Ordering;");
        return root;
    }

    private static EventModelDescriptor chaptered(EventModelDescriptor model)
        => model with { Slices = model.Slices.Select(x => x with { Domain = null, Chapter = "Ordering" }).ToList() };

    [Fact]
    public async Task a_spec_runs_half_gives_each_gate_its_test_step_and_a_re_run_keeps_a_step_a_person_edited()
    {
        var root = shopCheckout();
        _store.TryStore(JsonSerializer.Serialize(chaptered(shop()), EventModelStore.Wire), EventModelStore.SpecSourceFor("Shop.Specs"),
            EventModelPushOrigin.From(root, "JasperFx/shop", "main")).ShouldBeNull();

        var first = await run(new PlanFromModelRequest());

        first.Errors.ShouldBeEmpty();
        first.NeedsStep.ShouldBeEmpty();
        var gate = (await plan("shop"))!.FindNode("gate-ordering")!;
        gate.Repo.ShouldBe("JasperFx/shop");
        gate.Steps.ShouldHaveSingleItem().Run.ShouldBe("dotnet test --project Shop.Specs --filter-namespace Shop.Specs.Ordering");

        // A person narrows the step to one framework
        var edited = (await plan("shop"))!;
        var narrowed = new GateStep("specs", null, "dotnet test --project Shop.Specs -f net10.0 --filter-namespace Shop.Specs.Ordering");
        var nodes = edited.Nodes.Select(x => x.Id == "gate-ordering" ? x with { Steps = [narrowed] } : x).ToList();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(
            new ImportPlan("shop", PlanParser.Export(edited with { Nodes = nodes, InDependencyOrder = nodes }), "jeremy"), ct)).Succeeded.ShouldBeTrue();

        var again = await run(new PlanFromModelRequest());

        again.Errors.ShouldBeEmpty();
        again.EventsAppended.ShouldBe(0);
        (await plan("shop"))!.FindNode("gate-ordering")!.Steps.ShouldBe([narrowed]);
    }

    [Fact]
    public async Task with_no_spec_runs_half_the_gates_keep_no_step_and_the_dry_run_reports_them()
    {
        _store.TryStore(JsonSerializer.Serialize(chaptered(shop()), EventModelStore.Wire), EventModelStore.DefaultSource,
            EventModelPushOrigin.From(shopCheckout(), "JasperFx/shop", "main")).ShouldBeNull();

        var dry = await run(new PlanFromModelRequest { DryRun = true });

        dry.Errors.ShouldBeEmpty();
        dry.NeedsStep.ShouldHaveSingleItem().Id.ShouldBe("gate-ordering");
        PlanParser.Parse(dry.Yaml!).Document!.FindNode("gate-ordering")!.Steps.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------------------------------
    // critterstack#23: derived-only slices
    // ------------------------------------------------------------------------------------------

    /// <summary>The shop plus the inline snapshot the store derived for the order, binding no specification.</summary>
    private static EventModelDescriptor shopWithSnapshot()
        => shop() with
        {
            Slices =
            [
                .. shop().Slices,
                new EventModelSliceDescriptor("Order", null, null, null, null, [], [], [type("Order")])
                {
                    Pattern = SlicePattern.View, Domain = "Ordering", ConsumedEvents = [type("OrderPlaced")]
                }.WithProvenance(EventModelProvenance.Derived)
            ]
        };

    [Fact]
    public async Task a_derived_slice_with_no_spec_is_left_out_and_said_and_include_derived_brings_it_in()
    {
        var first = await run(new PlanFromModelRequest { Descriptor = json(shopWithSnapshot()) });

        first.Errors.ShouldBeEmpty();
        first.LeftOut.ShouldBe(["Order"]);
        var document = (await plan("shop"))!;
        document.FindNode("order").ShouldBeNull();
        document.FindNode("gate-ordering")!.DependsOn.ShouldBe(["place-order", "cancel-order", "order-summary"]);

        var included = await run(new PlanFromModelRequest { Descriptor = json(shopWithSnapshot()), IncludeDerived = true });

        included.LeftOut.ShouldBeEmpty();
        included.Added.ShouldBe(["order"]);
        (await plan("shop"))!.FindNode("gate-ordering")!.DependsOn.ShouldContain("order");

        // And the default again takes the untouched node back out
        var again = await run(new PlanFromModelRequest { Descriptor = json(shopWithSnapshot()) });
        again.Removed.ShouldBe(["order"]);
        (await plan("shop"))!.FindNode("order").ShouldBeNull();
    }

    [Fact]
    public async Task the_mcp_tool_takes_include_derived_and_answers_what_it_left_out()
    {
        _store.TryStore(JsonSerializer.Serialize(shopWithSnapshot(), EventModelStore.Wire), "Shop-Specs").ShouldBeNull();

        var byDefault = await PlanTools.PlanFromModel(_host.Bus, _store, new NoRepositories(), _host.Plans, _host.Reader,
            "lead-agent", dryRun: true, cancellationToken: ct);
        using (var parsed = JsonDocument.Parse(byDefault))
            parsed.RootElement.GetProperty("leftOut").EnumerateArray().Select(x => x.GetString()).ShouldBe(["Order"]);

        var included = await PlanTools.PlanFromModel(_host.Bus, _store, new NoRepositories(), _host.Plans, _host.Reader,
            "lead-agent", dryRun: true, includeDerived: true, cancellationToken: ct);
        using (var parsed = JsonDocument.Parse(included))
        {
            parsed.RootElement.GetProperty("leftOut").GetArrayLength().ShouldBe(0);
            parsed.RootElement.GetProperty("added").EnumerateArray().Select(x => x.GetString()).ShouldContain("order");
        }
    }
}
