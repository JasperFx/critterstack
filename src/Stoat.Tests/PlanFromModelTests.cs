using System.Net;
using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;
using Stoat.ModelImport;

namespace Stoat.Tests;

/// <summary>
/// Plan-from-model's pure halves (critterstack#7): <see cref="PlanFromModel.Derive"/>, from the merged Event Model to the plan
/// document an import reads, and <see cref="PlanFromModel.Merge"/>, folding it into the plan already stored. No server.
/// </summary>
public class PlanFromModelTests
{
    // ------------------------------------------------------------------------------------------
    // A model, built the way the merged descriptor carries it
    // ------------------------------------------------------------------------------------------

    private static TypeDescriptor type(string name) => new(name, $"Shop.{name}", "Shop");

    private static EventModelSliceDescriptor slice(string name, SlicePattern? pattern,
        string[]? emits = null, string[]? reads = null, string[]? specs = null, string? domain = null, string? chapter = null,
        string[]? readModels = null, string[]? readsFrom = null, string? trigger = null, string? triggerLabel = null,
        string[]? publishes = null)
        => new(name, triggerLabel, trigger is null ? null : type(trigger), null, null,
            (emits ?? []).Select(type).ToList(), [], (readModels ?? []).Select(type).ToList())
        {
            Pattern = pattern,
            ConsumedEvents = (reads ?? []).Select(type).ToList(),
            ReadsFrom = (readsFrom ?? []).Select(type).ToList(),
            PublishedMessages = (publishes ?? []).Select(type).ToList(),
            Specifications = (specs ?? []).Select(x => new SpecificationDescriptor(x)).ToList(),
            Domain = domain,
            Chapter = chapter
        };

    private static EventModelDescriptor model(string name, params EventModelSliceDescriptor[] slices) => new(name, slices);

    /// <summary>Orders placed and cancelled, a summary over both, a fulfilment automation, a payment translation and a query.</summary>
    private static EventModelDescriptor shop() => model("Shop",
        slice("PlaceOrder", SlicePattern.Command, emits: ["OrderPlaced"], specs: ["Ordering/placing an order", "Ordering/an empty basket is refused"], domain: "Ordering"),
        slice("CancelOrder", SlicePattern.Command, emits: ["OrderCancelled"], specs: ["Ordering/cancelling an order"], domain: "Ordering"),
        slice("OrderSummary", SlicePattern.View, reads: ["OrderPlaced", "OrderCancelled"], readModels: ["OrderSummary"],
            specs: ["Ordering/the summary shows an order"], domain: "Ordering"),
        slice("FulfilOrder", SlicePattern.Automation, emits: ["OrderShipped"], trigger: "OrderPlaced", specs: ["Shipping/an order ships"], domain: "Shipping"),
        slice("PaymentReceived", SlicePattern.Translation, emits: ["OrderPaid"], reads: ["OrderPlaced"], specs: ["Payments/a payment arrives"], domain: "Payments"),
        slice("GetOrderSummary", SlicePattern.Query, readsFrom: ["OrderSummary"], specs: ["Ordering/the summary is served"], domain: "Ordering"));

    private static PlanNode node(DerivedPlan plan, string id) => plan.Document.FindNode(id).ShouldNotBeNull($"no node '{id}'");

    // ------------------------------------------------------------------------------------------
    // Derive: nodes
    // ------------------------------------------------------------------------------------------

    [Fact]
    public void one_slice_node_per_slice_carrying_its_pattern_module_and_bound_specs()
    {
        var plan = PlanFromModel.Derive(shop());

        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.Slice).Select(x => x.Id)
            .ShouldBe(["place-order", "cancel-order", "order-summary", "fulfil-order", "payment-received", "get-order-summary"]);

        var place = node(plan, "place-order");
        place.Slice.ShouldBe("PlaceOrder");
        place.Title.ShouldBe("PlaceOrder");
        place.Pattern.ShouldBe(SlicePatternKind.Command);
        place.Domain.ShouldBe("Ordering");
        // Sorted, so halves merged in another order write the same node
        place.Specs.ShouldBe(["Ordering/an empty basket is refused", "Ordering/placing an order"]);

        node(plan, "order-summary").Pattern.ShouldBe(SlicePatternKind.View);
        node(plan, "fulfil-order").Pattern.ShouldBe(SlicePatternKind.Automation);
        node(plan, "payment-received").Pattern.ShouldBe(SlicePatternKind.Translation);
        node(plan, "get-order-summary").Pattern.ShouldBe(SlicePatternKind.Query);
    }

    [Fact]
    public void a_slice_with_no_bound_spec_is_still_a_node_and_is_said()
    {
        var plan = PlanFromModel.Derive(model("Shop", slice("PlaceOrder", SlicePattern.Command)));

        node(plan, "place-order").Specs.ShouldBeEmpty();
        plan.Notes.ShouldContain(x => x.Contains("'PlaceOrder' has no bound specification"));
    }

    /// <summary>A slice the code alone claims, as a host's half of the model carries a GET route or a store's snapshot.</summary>
    private static EventModelSliceDescriptor derived(EventModelSliceDescriptor slice)
        => slice with { Provenance = EventModelProvenance.Derived };

    [Fact]
    public void a_slice_only_the_code_derives_with_no_bound_spec_gets_no_node_and_no_gate_waits_on_it()
    {
        // critterstack#23: on CritterCrush these were 17 GET routes, 10 inline snapshots (carrying their chapter) and three
        // handlers for other chapters' events, each unrealized for good, with chapter gates waiting on them
        var plan = PlanFromModel.Derive(model("Shop",
            slice("PlaceOrder", SlicePattern.Command, emits: ["OrderPlaced"], specs: ["Ordering/placing an order"], chapter: "Ordering"),
            derived(slice("Order", SlicePattern.View, reads: ["OrderPlaced"], readModels: ["Order"], chapter: "Ordering")),
            derived(slice("GET /api/orders/{id}", SlicePattern.Query, readsFrom: ["Order"])),
            derived(slice("PaymentArrived", null, publishes: ["OrderPaid"]))));

        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.Slice).Select(x => x.Id).ShouldBe(["place-order"]);
        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.TestRunGate).Select(x => x.Id).ShouldBe(["gate-ordering"]);
        node(plan, "gate-ordering").DependsOn.ShouldBe(["place-order"]);

        plan.Notes.ShouldContain(x => x.Contains("left out 3 slice(s) only the code derives that bind no specification")
                                      && x.Contains("'Order'") && x.Contains("'GET /api/orders/{id}'") && x.Contains("'PaymentArrived'"));
        // Nothing is said twice: a left-out slice has no "no bound specification" or "no pattern" note of its own
        plan.Notes.ShouldNotContain(x => x.Contains("has no bound specification") || x.Contains("has no pattern"));
    }

    [Fact]
    public void a_slice_the_code_derives_keeps_its_node_once_a_spec_binds_it()
    {
        var plan = PlanFromModel.Derive(model("Shop",
            derived(slice("GetOrder", SlicePattern.Query, readsFrom: ["Order"], specs: ["Ordering/an order is served"]))));

        node(plan, "get-order").Specs.ShouldBe(["Ordering/an order is served"]);
    }

    [Fact]
    public void a_declared_slice_the_code_also_derives_keeps_its_node_before_write_specs_binds_its_specs()
    {
        // The merge reads Derived once the scaffold's handler exists, but the board's claim on the trigger is still there
        var scaffolded = slice("PlaceOrder", SlicePattern.Command, emits: ["OrderPlaced"]) with
        {
            Provenance = EventModelProvenance.Derived,
            ClaimedBy = new Dictionary<EventModelRole, EventModelProvenance>
            {
                [EventModelRole.TriggerLabel] = EventModelProvenance.Declared,
                [EventModelRole.CommandType] = EventModelProvenance.Derived
            }
        };

        var plan = PlanFromModel.Derive(model("Shop", scaffolded));

        node(plan, "place-order").Specs.ShouldBeEmpty();
        plan.Notes.ShouldContain(x => x.Contains("'PlaceOrder' has no bound specification"));
    }

    [Fact]
    public void a_slice_with_no_pattern_is_read_from_its_shape_and_is_said()
    {
        var plan = PlanFromModel.Derive(model("Shop",
            slice("PlaceOrder", null, emits: ["OrderPlaced"]),
            slice("OrderSummary", null, readModels: ["OrderSummary"])));

        node(plan, "place-order").Pattern.ShouldBe(SlicePatternKind.Command);
        node(plan, "order-summary").Pattern.ShouldBe(SlicePatternKind.View);
        plan.Notes.ShouldContain(x => x.Contains("'OrderSummary' has no pattern in the model; read as view"));
    }

    [Theory]
    [InlineData("SwipeOnDog", "swipe-on-dog")]
    [InlineData("Swipe on dog", "swipe-on-dog")]
    [InlineData("K9Crush", "k9-crush")]
    [InlineData("HTTPGateway", "httpgateway")]
    [InlineData("  Place  Order!  ", "place-order")]
    [InlineData("order_v2", "order-v2")]
    public void a_name_becomes_a_lower_case_kebab_id(string name, string id) => PlanFromModel.IdFor(name).ShouldBe(id);

    [Fact]
    public void two_slices_that_read_the_same_in_kebab_case_get_their_own_ids_in_model_order()
    {
        var plan = PlanFromModel.Derive(model("Shop",
            slice("PlaceOrder", SlicePattern.Command), slice("Place order", SlicePattern.Command), slice("Review", SlicePattern.Command)));

        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.Slice).Select(x => (x.Id, x.Slice))
            .ShouldBe([("place-order", "PlaceOrder"), ("place-order-2", "Place order"), ("review", "Review")]);
        // The review node yields to a slice holding its id
        plan.Document.Nodes.Single(x => x.Kind == PlanNodeKind.Review).Id.ShouldBe("review-2");
    }

    [Fact]
    public void the_slug_title_and_branch_default_from_the_model_and_take_what_is_given()
    {
        var plan = PlanFromModel.Derive(shop());
        plan.Document.Plan.ShouldBe("shop");
        plan.Document.Title.ShouldBe("Shop, from its Event Model");
        plan.Document.Branch.ShouldBe("shop");

        var named = PlanFromModel.Derive(shop(), new PlanFromModelOptions("shop-v2", "The shop", "model/shop"));
        named.Document.Plan.ShouldBe("shop-v2");
        named.Document.Title.ShouldBe("The shop");
        named.Document.Branch.ShouldBe("model/shop");
    }

    [Fact]
    public void the_same_model_always_writes_the_same_plan_and_it_parses_as_an_import_reads_it()
    {
        var first = PlanFromModel.Derive(shop());
        PlanFromModel.Derive(shop()).Yaml.ShouldBe(first.Yaml);

        var parsed = PlanParser.Parse(first.Yaml);
        parsed.Errors.ShouldBeEmpty();
        // No colour is declared, so a new plan takes the server's
        parsed.Document!.DeclaredColor.ShouldBeNull();
        first.Yaml.ShouldNotContain("color:");
    }

    // ------------------------------------------------------------------------------------------
    // Derive: edges
    // ------------------------------------------------------------------------------------------

    [Fact]
    public void a_view_depends_on_the_slices_emitting_the_events_it_reads()
    {
        node(PlanFromModel.Derive(shop()), "order-summary").DependsOn.ShouldBe(["place-order", "cancel-order"]);
    }

    [Fact]
    public void an_automation_depends_on_the_slice_emitting_its_trigger()
    {
        node(PlanFromModel.Derive(shop()), "fulfil-order").DependsOn.ShouldBe(["place-order"]);

        // ...whether the model names the trigger as an event it consumes, a message another slice publishes, or a label
        var plan = PlanFromModel.Derive(model("Shop",
            slice("PlaceOrder", SlicePattern.Command, emits: ["OrderPlaced"]),
            slice("Notify", SlicePattern.Command, publishes: ["SendReceipt"]),
            slice("Consumes", SlicePattern.Automation, reads: ["OrderPlaced"]),
            slice("Published", SlicePattern.Automation, trigger: "SendReceipt"),
            slice("Labelled", SlicePattern.Automation, triggerLabel: "Order placed")));

        node(plan, "consumes").DependsOn.ShouldBe(["place-order"]);
        node(plan, "published").DependsOn.ShouldBe(["notify"]);
        node(plan, "labelled").DependsOn.ShouldBe(["place-order"]);
    }

    [Fact]
    public void a_translation_sits_at_the_edge_with_no_slice_upstream()
    {
        // It reads OrderPlaced, which PlaceOrder emits, and still depends on nothing
        node(PlanFromModel.Derive(shop()), "payment-received").DependsOn.ShouldBeEmpty();
    }

    [Fact]
    public void a_command_depends_on_no_slice()
    {
        var plan = PlanFromModel.Derive(shop());
        node(plan, "place-order").DependsOn.ShouldBeEmpty();
        node(plan, "cancel-order").DependsOn.ShouldBeEmpty();
    }

    [Fact]
    public void a_query_depends_on_the_view_projecting_what_it_reads()
    {
        node(PlanFromModel.Derive(shop()), "get-order-summary").DependsOn.ShouldBe(["order-summary"]);
    }

    [Fact]
    public void an_automation_triggered_by_what_it_emits_itself_never_depends_on_itself()
    {
        var plan = PlanFromModel.Derive(model("Shop", slice("Retry", SlicePattern.Automation, emits: ["RetryDue"], trigger: "RetryDue")));
        node(plan, "retry").DependsOn.ShouldBeEmpty();
    }

    [Fact]
    public void an_edge_that_would_close_a_cycle_is_left_out_and_said()
    {
        var plan = PlanFromModel.Derive(model("Shop",
            slice("Ping", SlicePattern.Automation, emits: ["Pinged"], trigger: "Ponged"),
            slice("Pong", SlicePattern.Automation, emits: ["Ponged"], trigger: "Pinged")));

        node(plan, "ping").DependsOn.ShouldBe(["pong"]);
        node(plan, "pong").DependsOn.ShouldBeEmpty();
        plan.Notes.ShouldContain(x => x.Contains("left out 'pong' depending on 'ping'"));
    }

    // ------------------------------------------------------------------------------------------
    // Derive: gates and the review
    // ------------------------------------------------------------------------------------------

    [Fact]
    public void one_gate_per_module_depending_on_that_modules_slices()
    {
        var plan = PlanFromModel.Derive(shop());

        plan.GroupedBy.ShouldBe("module");
        var gates = plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.TestRunGate).ToList();
        gates.Select(x => x.Id).ShouldBe(["gate-ordering", "gate-shipping", "gate-payments"]);
        gates[0].DependsOn.ShouldBe(["place-order", "cancel-order", "order-summary", "get-order-summary"]);
        gates[0].Title.ShouldBe("Ordering module: every spec green");
        gates[1].DependsOn.ShouldBe(["fulfil-order"]);
        gates[2].DependsOn.ShouldBe(["payment-received"]);
        gates[0].Brief!.ShouldContain("critterstack gate exec shop/gate-ordering");
    }

    [Fact]
    public void gates_follow_the_chapters_when_asked_and_when_not_every_slice_names_a_module()
    {
        var mixed = model("K9",
            slice("Swipe", SlicePattern.Command, chapter: "Swiper"),
            slice("Match", SlicePattern.Automation, chapter: "Swiper", domain: "Discovery"),
            slice("Chat", SlicePattern.Command, chapter: "Talking"));

        var auto = PlanFromModel.Derive(mixed);
        auto.GroupedBy.ShouldBe("chapter");
        auto.Document.Nodes.Where(x => x.Kind == PlanNodeKind.TestRunGate).Select(x => (x.Id, string.Join(",", x.DependsOn)))
            .ShouldBe([("gate-swiper", "swipe,match"), ("gate-talking", "chat")]);

        PlanFromModel.Derive(shop(), new PlanFromModelOptions(Gates: GateGrouping.Chapter)).Document.Nodes
            .Where(x => x.Kind == PlanNodeKind.TestRunGate).Select(x => x.Id)
            // No slice of the shop names a chapter: they are all the model's own
            .ShouldBe(["gate-shop"]);

        PlanFromModel.Derive(mixed, new PlanFromModelOptions(Gates: GateGrouping.Module)).Document.Nodes
            .Where(x => x.Kind == PlanNodeKind.TestRunGate).Select(x => x.Id)
            .ShouldBe(["gate-k9", "gate-discovery"]);
    }

    [Fact]
    public void a_model_naming_no_module_or_chapter_gets_one_gate()
    {
        var plan = PlanFromModel.Derive(model("Shop", slice("PlaceOrder", SlicePattern.Command), slice("CancelOrder", SlicePattern.Command)));

        plan.GroupedBy.ShouldBe("model");
        var gate = plan.Document.Nodes.Single(x => x.Kind == PlanNodeKind.TestRunGate);
        gate.Id.ShouldBe("gate-shop");
        gate.Title.ShouldBe("Shop: every spec green");
        gate.DependsOn.ShouldBe(["place-order", "cancel-order"]);
    }

    [Fact]
    public void the_gates_name_the_applications_repository_when_it_is_known()
    {
        PlanFromModel.Derive(shop(), new PlanFromModelOptions(Repository: "JasperFx/shop")).Document.Nodes
            .Where(x => x.Kind == PlanNodeKind.TestRunGate).ShouldAllBe(x => x.Repo == "JasperFx/shop");
        PlanFromModel.Derive(shop()).Document.Nodes
            .Where(x => x.Kind == PlanNodeKind.TestRunGate).ShouldAllBe(x => x.Repo == null);
    }

    [Fact]
    public void the_review_depends_on_every_gate_before_the_plans_pr_from_its_integration_branch()
    {
        var plan = PlanFromModel.Derive(shop(), new PlanFromModelOptions(Branch: "model/shop"));

        var review = node(plan, "review");
        review.Kind.ShouldBe(PlanNodeKind.Review);
        review.DependsOn.ShouldBe(["gate-ordering", "gate-shipping", "gate-payments"]);
        review.Title.ShouldBe("Review Shop on model/shop");
        review.Brief!.ShouldContain("`model/shop`");
        plan.Document.Branch.ShouldBe("model/shop");
    }

    // ------------------------------------------------------------------------------------------
    // Derive: a real model, from a board through Bobcat.EventModel's import
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task a_board_import_gives_a_plan_with_its_view_after_the_command_and_the_automation()
    {
        var plan = PlanFromModel.Derive(await BoardModel("k9crush.yaml"));

        plan.Document.Plan.ShouldBe("k9crush");
        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.Slice).Select(x => (x.Id, x.Pattern))
            .ShouldBe([("swipe-on-dog", SlicePatternKind.Command), ("detect-mutual-match", SlicePatternKind.Automation), ("match-list", SlicePatternKind.View)]);

        node(plan, "swipe-on-dog").Specs.ShouldBe(["SwipeOnDog/a like is recorded"]);
        node(plan, "match-list").Specs.ShouldBe(["MatchList/matches show"]);
        // The board names the automation's trigger only as "Dog Liked"
        node(plan, "detect-mutual-match").DependsOn.ShouldBe(["swipe-on-dog"]);
        node(plan, "match-list").DependsOn.ShouldBe(["swipe-on-dog", "detect-mutual-match"]);

        // Every slice is in chapter TheSwiper, and only one names a module
        plan.GroupedBy.ShouldBe("chapter");
        node(plan, "gate-the-swiper").DependsOn.ShouldBe(["swipe-on-dog", "detect-mutual-match", "match-list"]);
        node(plan, "review").DependsOn.ShouldBe(["gate-the-swiper"]);
    }

    /// <summary>A board imported the way <c>critterstack import-event-model --url</c> pushes it: the model the server receives.</summary>
    internal static async Task<EventModelDescriptor> BoardModel(string board)
    {
        var json = await BoardModelJson(board);
        return System.Text.Json.JsonSerializer.Deserialize<EventModelDescriptor>(json, Bobcat.Ui.EventModel.EventModelStore.Wire)!;
    }

    internal static async Task<string> BoardModelJson(string board)
    {
        var directory = Directory.CreateTempSubdirectory("critterstack-plan-model-").FullName;
        try
        {
            var pushed = new Pushed();
            var input = new ImportEventModelInput
            {
                FilePath = ImportEventModelCommandTests.Board(board), OutFlag = Path.Combine(directory, "App"), UrlFlag = "http://console.test"
            };
            (await BoardImport.RunAsync(input, TextWriter.Null, TextWriter.Null, new HttpClient(pushed))).Succeeded.ShouldBeTrue();
            return pushed.Body.ShouldNotBeNull();
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class Pushed : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    // ------------------------------------------------------------------------------------------
    // Merge
    // ------------------------------------------------------------------------------------------

    private static PlanDocument stored(DerivedPlan plan, Func<IReadOnlyList<PlanNode>, IEnumerable<PlanNode>>? edit = null)
    {
        var parsed = PlanParser.Parse(plan.Yaml).Document!;
        var nodes = (edit?.Invoke(parsed.Nodes) ?? parsed.Nodes).ToList();
        return parsed with { Color = "#0ea5e9", Nodes = nodes, InDependencyOrder = nodes };
    }

    private static readonly Func<string, string?> nobodyWorked = _ => null;

    private static EventModelDescriptor without(EventModelDescriptor model, string slice)
        => model with { Slices = model.Slices.Where(x => x.Name != slice).ToList() };

    [Fact]
    public void a_model_with_no_plan_yet_creates_the_plan_whole()
    {
        var plan = PlanFromModel.Derive(shop());
        var merge = PlanFromModel.Merge(plan, null, nobodyWorked);

        merge.Creates.ShouldBeTrue();
        merge.Yaml.ShouldBe(plan.Yaml);
        merge.Added.Count.ShouldBe(plan.Document.Nodes.Count);
    }

    [Fact]
    public void an_unchanged_model_changes_nothing()
    {
        var plan = PlanFromModel.Derive(shop());
        var merge = PlanFromModel.Merge(plan, stored(plan), nobodyWorked);

        merge.Refusal.ShouldBeNull();
        merge.Creates.ShouldBeFalse();
        merge.Added.ShouldBeEmpty();
        merge.Changed.ShouldBeEmpty();
        merge.Removed.ShouldBeEmpty();
        merge.Kept.ShouldBeEmpty();
        // The stored colour is written back as it is, so the import sees no header change either
        merge.Yaml!.ShouldContain("#0ea5e9");
    }

    [Fact]
    public void a_slice_added_on_the_board_adds_its_node_and_its_gate_takes_it()
    {
        var before = PlanFromModel.Derive(without(shop(), "CancelOrder"));
        var after = PlanFromModel.Derive(shop());

        var merge = PlanFromModel.Merge(after, stored(before), nobodyWorked);

        merge.Added.ShouldBe(["cancel-order"]);
        merge.Changed.ShouldBe(["order-summary", "gate-ordering"]);
        merge.Removed.ShouldBeEmpty();

        var document = PlanParser.Parse(merge.Yaml!).Document!;
        document.FindNode("order-summary")!.DependsOn.ShouldBe(["place-order", "cancel-order"]);
        // The stored order first, then what the model adds
        document.Nodes.Last().Id.ShouldBe("cancel-order");
    }

    [Fact]
    public void a_slice_dropped_from_the_board_is_removed_when_nobody_worked_on_it()
    {
        var before = PlanFromModel.Derive(shop());
        var merge = PlanFromModel.Merge(PlanFromModel.Derive(without(shop(), "CancelOrder")), stored(before), nobodyWorked);

        merge.Removed.ShouldBe(["cancel-order"]);
        merge.Kept.ShouldBeEmpty();
        merge.Changed.ShouldBe(["order-summary", "gate-ordering"]);
        PlanParser.Parse(merge.Yaml!).Document!.FindNode("cancel-order").ShouldBeNull();
    }

    [Fact]
    public void a_slice_dropped_from_the_board_is_never_removed_once_someone_worked_on_it()
    {
        var before = PlanFromModel.Derive(shop());
        var merge = PlanFromModel.Merge(PlanFromModel.Derive(without(shop(), "CancelOrder")), stored(before),
            id => id == "cancel-order" ? "claimed by worker-1" : null);

        merge.Removed.ShouldBeEmpty();
        merge.Kept.ShouldHaveSingleItem().ShouldBe(new KeptNode("cancel-order",
            "claimed by worker-1, so it stays though the model no longer derives it"));

        var document = PlanParser.Parse(merge.Yaml!).Document!;
        document.FindNode("cancel-order").ShouldNotBeNull().Specs.ShouldBe(["Ordering/cancelling an order"]);
        // The model's own nodes no longer depend on it
        document.FindNode("order-summary")!.DependsOn.ShouldBe(["place-order"]);
        document.FindNode("gate-ordering")!.DependsOn.ShouldNotContain("cancel-order");
    }

    [Fact]
    public void a_node_kept_because_it_was_worked_on_never_keeps_the_leftovers_it_depends_on()
    {
        var before = PlanFromModel.Derive(shop());
        var after = PlanFromModel.Derive(without(without(shop(), "CancelOrder"), "OrderSummary"));

        var merge = PlanFromModel.Merge(after, stored(before), id => id == "order-summary" ? "claimed by worker-1" : null);

        merge.Kept.Select(x => x.Id).ShouldBe(["order-summary"]);
        merge.Removed.ShouldBe(["cancel-order"]);
        PlanParser.Parse(merge.Yaml!).Document!.FindNode("order-summary")!.DependsOn.ShouldBe(["place-order"]);
    }

    [Fact]
    public void a_dropped_slice_a_persons_node_depends_on_stays()
    {
        var before = PlanFromModel.Derive(shop());
        var issue = new PlanNode { Id = "docs", Kind = PlanNodeKind.Issue, Title = "docs", Repo = "JasperFx/shop", Merge = MergePolicy.ManualReview, DependsOn = ["cancel-order"] };

        var merge = PlanFromModel.Merge(PlanFromModel.Derive(without(shop(), "CancelOrder")), stored(before, nodes => [.. nodes, issue]), nobodyWorked);

        merge.Removed.ShouldBeEmpty();
        merge.Kept.ShouldHaveSingleItem().Why.ShouldStartWith("'docs' depends on it");
        PlanParser.Parse(merge.Yaml!).Document!.FindNode("docs")!.DependsOn.ShouldBe(["cancel-order"]);
    }

    [Fact]
    public void what_a_person_set_on_the_models_nodes_survives_a_re_run()
    {
        var plan = PlanFromModel.Derive(shop());
        var steps = new List<GateStep> { new("specs", null, "dotnet test --project src/Shop.Specs") };

        var edited = stored(plan, nodes => nodes.Select(x => x.Id switch
        {
            "gate-ordering" => x with { Steps = steps, Brief = "Run the Ordering specs.", Uses = [] },
            "place-order" => x with { Brief = "Mind the empty basket.", Model = "opus", Assignee = "person" },
            _ => x
        }));

        var merge = PlanFromModel.Merge(plan, edited, nobodyWorked);

        merge.Changed.ShouldBeEmpty();
        var document = PlanParser.Parse(merge.Yaml!).Document!;
        document.FindNode("gate-ordering")!.Steps.ShouldBe(steps);
        document.FindNode("gate-ordering")!.Brief.ShouldBe("Run the Ordering specs.");
        document.FindNode("place-order")!.Brief.ShouldBe("Mind the empty basket.");
        document.FindNode("place-order")!.Model.ShouldBe("opus");
        document.FindNode("place-order")!.Assignee.ShouldBe("person");
    }

    [Fact]
    public void a_persons_own_nodes_and_their_edges_stay_and_edges_between_the_models_nodes_are_the_models()
    {
        var plan = PlanFromModel.Derive(shop());
        var pr = new PlanNode { Id = "the-pr", Kind = PlanNodeKind.PullRequest, Title = "the-pr", Repo = "JasperFx/shop", Merge = MergePolicy.ManualReview, DependsOn = ["review"] };
        var issue = new PlanNode { Id = "schema", Kind = PlanNodeKind.Issue, Title = "schema", Repo = "JasperFx/shop", Merge = MergePolicy.ManualReview, DependsOn = [] };

        var edited = stored(plan, nodes => nodes.Select(x => x.Id switch
            {
                // A person's edge to their own node, and a slice-to-slice edge the model does not imply
                "place-order" => x with { DependsOn = ["schema"] },
                "cancel-order" => x with { DependsOn = ["place-order"] },
                _ => x
            })
            .Prepend(issue).Append(pr));

        var merge = PlanFromModel.Merge(plan, edited, nobodyWorked);

        var document = PlanParser.Parse(merge.Yaml!).Document!;
        document.FindNode("the-pr")!.DependsOn.ShouldBe(["review"]);
        document.FindNode("schema").ShouldNotBeNull();
        document.FindNode("place-order")!.DependsOn.ShouldBe(["schema"]);
        document.FindNode("cancel-order")!.DependsOn.ShouldBeEmpty();
        merge.Changed.ShouldBe(["cancel-order"]);
    }

    [Fact]
    public void the_stored_title_and_branch_stand_unless_new_ones_are_given()
    {
        var plan = PlanFromModel.Derive(shop());
        var kept = stored(plan) with { Title = "Our shop", Branch = "shop-train" };

        var document = PlanParser.Parse(PlanFromModel.Merge(plan, kept, nobodyWorked).Yaml!).Document!;
        document.Title.ShouldBe("Our shop");
        document.Branch.ShouldBe("shop-train");

        var renamed = PlanParser.Parse(PlanFromModel.Merge(plan, kept, nobodyWorked, new PlanFromModelOptions(Title: "Shop v2", Branch: "v2")).Yaml!).Document!;
        renamed.Title.ShouldBe("Shop v2");
        renamed.Branch.ShouldBe("v2");
    }

    [Fact]
    public void a_node_of_another_kind_holding_an_id_the_model_wants_is_never_overwritten()
    {
        var plan = PlanFromModel.Derive(shop());
        var review = new PlanNode { Id = "review", Kind = PlanNodeKind.Person, Title = "review", DependsOn = [] };

        var merge = PlanFromModel.Merge(plan, stored(plan, nodes => nodes.Where(x => x.Id != "review").Append(review)), nobodyWorked);

        merge.Refusal.ShouldNotBeNull().ShouldContain("already has a person node 'review'");
        merge.Yaml.ShouldBeNull();
    }

    [Fact]
    public void a_plan_sharing_no_slice_with_the_model_is_never_emptied_into_it()
    {
        var other = PlanFromModel.Derive(model("Shop", slice("Checkout", SlicePattern.Command)));
        var merge = PlanFromModel.Merge(PlanFromModel.Derive(shop()), stored(other), nobodyWorked);

        merge.Refusal.ShouldNotBeNull().ShouldContain("shares no slice with the model");
    }
}
