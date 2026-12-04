using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.ModelImport;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// <c>critterstack import-event-model --url</c> against the composed console (critterstack#27): the import pushes under a
/// source of its own, so the application's own half (source <c>default</c>) stays whole beside it, and the canvas shows the
/// union. The import runs for real, <see cref="BoardImport"/> with an HTTP client onto the booted host.
/// </summary>
[BobcatFeature("Event Model import"), BobcatScenario]
public class EventModelImportHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private HttpClient client() => Host.Server.CreateClient();

    /// <summary>The board: three slices, PlaceOrder, CancelOrder and OrderSummary (a copy of CritterStack.Tests' <c>shop.yaml</c>).</summary>
    private const string Board = """
        slices:
          Ordering:
            steps:
              - c: Member/Place Order
                props: { orderId: order-123, total: 12.5 }
              - e: Member/Order Placed
                props: { orderId: order-123 }
              - c: Member/Cancel Order
                props: { orderId: order-123 }
              - e: Member/Order Cancelled
              - v: Member/Order Summary
            tests:
              AnOrderIsCancelled:
                given: [{ e: Member/Order Placed }]
                when: [{ c: Member/Cancel Order }]
                then: [{ e: Member/Order Cancelled }]
        """;

    /// <summary>The same board after a redesign: PlaceOrder alone, with no cancel and no summary view.</summary>
    private const string SmallerBoard = """
        slices:
          Ordering:
            steps:
              - c: Member/Place Order
                props: { orderId: order-123, total: 12.5 }
              - e: Member/Order Placed
                props: { orderId: order-123 }
        """;

    private static string BoardFile(string board)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("critterstack-board-spec").FullName, "shop.yaml");
        File.WriteAllText(path, board);
        return path;
    }

    /// <summary>A half as an application's own export would push it: three slices, one of them (PlaceOrder) also on the board.</summary>
    private static string HostHalf(string model) => $$"""
        { "name": "{{model}}", "slices": [
          { "name": "PlaceOrder", "pattern": "Command", "commandType": { "name": "PlaceOrder", "fullName": "{{model}}.Ordering.PlaceOrder", "assemblyName": "{{model}}" },
            "handlerType": { "name": "PlaceOrderHandler", "fullName": "{{model}}.Ordering.PlaceOrderHandler", "assemblyName": "{{model}}" },
            "emittedEvents": [ { "name": "OrderPlaced", "fullName": "{{model}}.Ordering.OrderPlaced", "assemblyName": "{{model}}" } ] },
          { "name": "GetOrder", "pattern": "Query", "triggerLabel": "GET /orders/{id}" },
          { "name": "ListOrders", "pattern": "Query", "triggerLabel": "GET /orders" }
        ] }
        """;

    private async Task pushHost(string model)
    {
        var response = await client().PutAsync("/api/event-model", new StringContent(HostHalf(model), Encoding.UTF8, "application/json"));
        response.IsSuccessStatusCode.ShouldBeTrue();
    }

    private async Task<(bool Pushed, string Output, string Error)> import(string model, string board = Board, string? source = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var input = new ImportEventModelInput
        {
            FilePath = BoardFile(board),
            ModelFlag = model,
            NamespaceFlag = model,
            OutFlag = Directory.CreateTempSubdirectory("critterstack-import-spec").FullName,
            UrlFlag = "http://localhost",
            SourceFlag = source
        };

        var outcome = await BoardImport.RunAsync(input, output, error, client());
        return (outcome.Succeeded, output.ToString(), error.ToString());
    }

    /// <summary>Every half of <paramref name="model"/> the console lists, by source.</summary>
    private async Task<Dictionary<string, JsonNode>> halvesOf(string model)
        => JsonNode.Parse(await client().GetStringAsync("/api/event-model/halves"))!.AsArray()
            .Where(x => x!["model"]!.GetValue<string>() == model)
            .ToDictionary(x => x!["source"]!.GetValue<string>(), x => x!);

    /// <summary>The model as the canvas draws it: every half merged.</summary>
    private async Task<JsonArray> mergedSlices(string model)
        => JsonNode.Parse(await client().GetStringAsync($"/api/event-model?name={model}"))!["slices"]!.AsArray();

    private static string[] namesOf(JsonArray slices) => slices.Select(x => x!["name"]!.GetValue<string>()).Order().ToArray();

    [Fact]
    public async Task An_import_with_a_url_sits_beside_the_applications_own_half_and_the_canvas_shows_the_union()
    {
        var model = $"Shop{Guid.NewGuid():N}";

        // Given the application has pushed its own export: three slices, under the source its `event-model --url` uses
        await pushHost(model);

        // When the board is imported with --url, which has the three slices PlaceOrder, CancelOrder and OrderSummary
        var (pushed, output, error) = await import(model);
        pushed.ShouldBeTrue(error);
        output.ShouldContain("(source 'import')");

        // Then the console lists both halves, the application's untouched at its three slices
        var halves = await halvesOf(model);
        halves.Keys.Order().ShouldBe(["default", "import"]);
        halves["default"]["slices"]!.GetValue<int>().ShouldBe(3);
        halves["import"]["slices"]!.GetValue<int>().ShouldBe(3);
        halves.Values.ShouldAllBe(x => x["merged"]!.GetValue<bool>());

        // And the canvas shows the union: five slices, PlaceOrder (in both halves) once, and nothing flagged on any of them
        var slices = await mergedSlices(model);
        namesOf(slices).ShouldBe(["CancelOrder", "GetOrder", "ListOrders", "OrderSummary", "PlaceOrder"]);
        slices.ShouldAllBe(x => x!["hotspots"]!.AsArray().Count == 0);
    }

    [Fact]
    public async Task A_board_example_reaches_the_canvas_as_the_given_when_then_its_drill_down_previews()
    {
        var model = $"Shop{Guid.NewGuid():N}";

        // When the board is imported with --url, its one example (an order is cancelled) under CancelOrder
        var (pushed, _, error) = await import(model);
        pushed.ShouldBeTrue(error);

        // Then the slice that binds the example carries what it states: the event given, the command received, the event emitted
        var spec = (await mergedSlices(model))
            .SelectMany(x => x!["specifications"]?.AsArray() ?? [])
            .Single(x => x!["identity"]!.GetValue<string>() == "CancelOrder/an order is cancelled")!;
        var body = spec["body"]!;
        body["givenEvents"]!.AsArray().Select(x => x!["event"]!.GetValue<string>()).ShouldBe(["OrderPlaced"]);
        body["act"]!["kind"]!.GetValue<string>().ShouldBe("MessageReceived");
        body["act"]!["subject"]!.GetValue<string>().ShouldBe("CancelOrder");
        body["outcomes"]!.AsArray().Select(x => $"{x!["kind"]} {x["subject"]}").ShouldBe(["EventEmitted OrderCancelled"]);
    }

    [Fact]
    public async Task A_re_import_replaces_only_the_imports_own_half()
    {
        var model = $"Shop{Guid.NewGuid():N}";
        await pushHost(model);
        (await import(model)).Pushed.ShouldBeTrue();
        var before = await halvesOf(model);

        // When the board is redesigned down to PlaceOrder alone and imported again
        var (pushed, _, error) = await import(model, SmallerBoard);
        pushed.ShouldBeTrue(error);

        // Then the import's half is the new one, still one half of its own
        var halves = await halvesOf(model);
        halves.Keys.Order().ShouldBe(["default", "import"]);
        halves["import"]["slices"]!.GetValue<int>().ShouldBe(1);

        // And the application's half is what it was, not pushed again
        halves["default"]["slices"]!.GetValue<int>().ShouldBe(3);
        halves["default"]["publishedAt"]!.GetValue<string>().ShouldBe(before["default"]["publishedAt"]!.GetValue<string>());

        // And the canvas lost what only the old import had, and nothing of the application's
        namesOf(await mergedSlices(model)).ShouldBe(["GetOrder", "ListOrders", "PlaceOrder"]);
    }

    [Fact]
    public async Task Source_names_the_half_the_import_pushes_and_leaves_the_default_name_alone()
    {
        var model = $"Shop{Guid.NewGuid():N}";
        await pushHost(model);

        // When two imports of the model run, one named and one not
        (await import(model, source: "wallet-board")).Pushed.ShouldBeTrue();
        (await import(model, SmallerBoard)).Pushed.ShouldBeTrue();

        // Then the named one is its own half, beside the default name's and the application's
        var halves = await halvesOf(model);
        halves.Keys.Order().ShouldBe(["default", "import", "wallet-board"]);
        halves["wallet-board"]["slices"]!.GetValue<int>().ShouldBe(3);
        halves["import"]["slices"]!.GetValue<int>().ShouldBe(1);
        halves["default"]["slices"]!.GetValue<int>().ShouldBe(3);
    }

    [Fact]
    public async Task Two_models_imported_under_the_default_name_never_replace_each_other()
    {
        var first = $"Shop{Guid.NewGuid():N}";
        var second = $"Shop{Guid.NewGuid():N}";

        // When two applications' boards are imported with no --source
        (await import(first)).Pushed.ShouldBeTrue();
        (await import(second, SmallerBoard)).Pushed.ShouldBeTrue();

        // Then each model keeps its own import half
        (await halvesOf(first))["import"]["slices"]!.GetValue<int>().ShouldBe(3);
        (await halvesOf(second))["import"]["slices"]!.GetValue<int>().ShouldBe(1);
    }
}
