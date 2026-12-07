using System.Text.Json;
using JasperFx.CommandLine;
using JasperFx.Events.EventModeling;
using Shouldly;
using CritterStack.Coordination.EventModel;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#78: <c>critterstack import-event-model</c> resolves a board's titles by the <c>[EventModelLabel]</c>s of the code
/// under <c>--out</c> (Bobcat 1.3.5, bobcat#935) for all four formats, not only the two <c>EventModelImport.Run</c> scans for on
/// its own. A board drawn in the domain's language lands on the code's own types, fields and enum members; a title that
/// matches no label, or several, is called out in the text report, the <c>--json</c> and so in the warnings drawer; and code
/// without labels imports exactly as it did. One real board per format (<c>Fixtures/boards</c>: Bobcat's <c>shop.yaml</c>,
/// <c>typed.json</c> and <c>tool-lending.dcb.json</c>, and the ESDM guide's model, MIT, with its licence).
/// </summary>
public class ImportLabelTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("critterstack-labels-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private string app => Path.Combine(_directory, "App");

    private static ImportEventModelInput parse(params string[] args)
        => (ImportEventModelInput)new ImportEventModelCommand().Usages.BuildInput(new Queue<string>(args), new ActivatorCommandCreator());

    private static async Task<(BoardImportOutcome Outcome, string Output, string Error)> import(ImportEventModelInput input)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var outcome = await BoardImport.RunAsync(input, output, error);
        return (outcome, output.ToString(), error.ToString());
    }

    /// <summary>The application's code before the import: what it already calls the board's titles.</summary>
    private void code(string directory, string csharp)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Domain.cs"), csharp);
    }

    private static Dictionary<string, string> written(string directory)
        => Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(x => Path.GetFileName(x) != "Domain.cs")
            .Order(StringComparer.Ordinal)
            .ToDictionary(x => Path.GetRelativePath(directory, x), File.ReadAllText);

    private static string all(Dictionary<string, string> files) => string.Join("\n", files.Values);

    private static List<JsonElement> titleCallouts(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("callouts").EnumerateArray()
            .Where(x => x.GetProperty("code").GetString() is EventModelTitleCallouts.NoLabel or EventModelTitleCallouts.Ambiguous)
            .Select(x => x.Clone())
            .ToList();
    }

    private static (string? Code, string? Type, string? Field) describe(JsonElement callout)
        => (callout.GetProperty("code").GetString(),
            callout.TryGetProperty("type", out var type) ? type.GetString() : null,
            callout.TryGetProperty("field", out var field) ? field.GetString() : null);

    [Fact]
    public async Task an_emlang_board_lands_on_the_types_the_code_labels()
    {
        code(app, """
            using JasperFx;

            namespace Shop.Domain;

            [EventModelLabel("Place Order")]
            public record SubmitOrder(Guid OrderId, [property: EventModelLabel("total")] decimal Amount);

            [EventModelLabel("Order Placed")]
            public record OrderSubmitted(Guid OrderId);
            """);

        var (outcome, output, error) = await import(parse(ImportEventModelCommandTests.Board("shop.yaml"), "--out", app));
        outcome.Succeeded.ShouldBeTrue(error);

        var files = written(app);
        var definition = files.Single(x => x.Key.EndsWith("OrderingModel.cs")).Value;
        definition.ShouldContain("model.Command<SubmitOrder>()");
        definition.ShouldContain(".Emits<OrderSubmitted>()");
        definition.ShouldContain(".Field(\"Amount\")");
        all(files).ShouldNotContain("record PlaceOrder");
        all(files).ShouldNotContain("record OrderPlaced");

        // A title the code labels nothing for is inferred as before, and the report says so
        all(files).ShouldContain("record CancelOrder(");
        output.ShouldContain($"⚠ [{EventModelTitleCallouts.NoLabel}]");
    }

    [Fact]
    public async Task an_eventmodelers_ai_export_lands_on_the_types_the_code_labels()
    {
        code(app, """
            namespace Clinic.Scheduling;

            [EventModelLabel("Book Appointment")]
            public record ScheduleVisit(Guid AppointmentId, [property: EventModelLabel("patientEmail")] string Email);

            [EventModelLabel("Appointment Booked")]
            public record VisitScheduled(Guid AppointmentId, [property: EventModelLabel("patientEmail")] string Email);
            """);

        var (outcome, output, error) = await import(parse(ImportEventModelCommandTests.Board("typed.json"), "--out", app, "--json"));
        outcome.Succeeded.ShouldBeTrue(error);

        var files = written(app);
        var definitions = string.Join("\n", files.Where(x => x.Key.EndsWith("Model.cs")).Select(x => x.Value));
        definitions.ShouldContain("model.Command<ScheduleVisit>()");
        definitions.ShouldContain("VisitScheduled");
        all(files).ShouldNotContain("record BookAppointment(");
        all(files).ShouldNotContain("record AppointmentBooked(");

        titleCallouts(output).Select(describe).ShouldContain((EventModelTitleCallouts.NoLabel, "AppointmentList", null));
    }

    [Fact]
    public async Task a_dcb_playground_model_lands_on_the_types_fields_and_enum_members_the_code_labels()
    {
        // The board says RegisterTool and ToolRegistered; the labels match them letter for letter, whatever the spacing
        code(app, """
            namespace ToolLending;

            [EventModelLabel("Register tool")]
            public record AddTool(string ToolId, [property: EventModelLabel("condition")] ToolState State);

            [EventModelLabel("Tool registered")]
            public record ToolAdded(string ToolId, [property: EventModelLabel("condition")] ToolState State);

            public enum ToolState
            {
                [EventModelLabel("Unknown")] Unset,
                [EventModelLabel("Good")] Fine,
                [EventModelLabel("Worn")] Used,
                [EventModelLabel("Broken")] Defective,
            }
            """);

        var (outcome, output, error) = await import(parse(ImportEventModelCommandTests.Board("tool-lending.dcb.json"), "--out", app));
        outcome.Succeeded.ShouldBeTrue(error);

        var files = written(app);
        var definitions = string.Join("\n", files.Where(x => x.Key.EndsWith("Model.cs")).Select(x => x.Value));
        definitions.ShouldContain("model.Command<AddTool>()");
        definitions.ShouldContain(".Emits<ToolAdded>()");
        definitions.ShouldContain(".Field(\"State\")");
        all(files).ShouldNotContain("record RegisterTool(");
        all(files).ShouldNotContain("record ToolRegistered(");

        // The board's example value Good is the code's member Fine
        definitions.ShouldContain("Fine");

        output.ShouldContain($"⚠ [{EventModelTitleCallouts.NoLabel}]");
        output.ShouldContain("BorrowTool");
    }

    [Fact]
    public async Task an_esdm_model_lands_on_the_types_the_code_labels_and_an_ambiguous_title_is_called_out()
    {
        code(app, """
            namespace Library.Cataloging;

            [EventModelLabel("acquire")]
            public record AcquireBook(string Title, string Author, [property: EventModelLabel("isbn")] string Isbn13);

            [EventModelLabel("acquired")]
            public record BookAcquired(string Title, string Author, [property: EventModelLabel("isbn")] string Isbn13);

            [EventModelLabel("book")]
            public class CatalogBook
            {
                [EventModelLabel("isbn")] public string Isbn13 { get; set; } = "";
            }

            // Two read models the domain calls by one name: the board's "books" cannot say which
            [EventModelLabel("books")] public class BookList;
            [EventModelLabel("books")] public class BookShelf;
            """);

        var (outcome, output, error) = await import(parse(ImportEventModelCommandTests.Board("esdm-first-model"), "--out", app, "--json"));
        outcome.Succeeded.ShouldBeTrue(error);

        var files = written(app);
        var definitions = string.Join("\n", files.Where(x => x.Key.EndsWith("Model.cs")).Select(x => x.Value));
        definitions.ShouldContain("model.Command<AcquireBook>()");
        definitions.ShouldContain(".Emits<BookAcquired>()");
        definitions.ShouldContain("CatalogBook");
        all(files).ShouldNotContain("record Acquire(");
        all(files).ShouldNotContain("record Acquired(");

        var callouts = titleCallouts(output);
        callouts.Select(describe).ShouldContain(x => x.Code == EventModelTitleCallouts.Ambiguous);

        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("report").EnumerateArray().Select(x => x.GetString())
            .ShouldContain(x => x!.StartsWith($"⚠ [{EventModelTitleCallouts.Ambiguous}]"));
    }

    [Fact]
    public async Task the_title_callouts_reach_the_warnings_drawer_one_warning_per_field()
    {
        // LendTool labels one member, so the board's other field titles are called out one by one, all on the one type
        code(app, """
            namespace ToolLending;

            [EventModelLabel("Borrow tool")]
            public record LendTool(string ToolId, [property: EventModelLabel("member")] string Borrower, decimal Duration, bool Rush);
            """);

        var (outcome, output, error) = await import(parse(ImportEventModelCommandTests.Board("tool-lending.dcb.json"), "--out", app, "--json"));
        outcome.Succeeded.ShouldBeTrue(error);

        titleCallouts(output).Select(describe).Where(x => x.Type == "LendTool").ShouldBe([
            (EventModelTitleCallouts.NoLabel, "LendTool", "MemberId"),
            (EventModelTitleCallouts.NoLabel, "LendTool", "Hours"),
            (EventModelTitleCallouts.NoLabel, "LendTool", "Express"),
        ], ignoreOrder: true);

        // What `critterstack warnings push` reads: a warning per field, never one standing for all three
        var warnings = ModelWarningParser.Parse(output, out var parseError)!.Value.Warnings;
        parseError.ShouldBeNull();
        foreach (var code in new[] { EventModelTitleCallouts.NoLabel, "field-differs-from-board" })
        {
            using var json = JsonDocument.Parse(output);
            var expected = json.RootElement.GetProperty("callouts").EnumerateArray().Count(x => x.GetProperty("code").GetString() == code);
            var keys = warnings.Where(x => x.Code == code).Select(x => x.Key).ToList();
            keys.Count.ShouldBe(expected, code);
            keys.Distinct().Count().ShouldBe(expected, code);
        }
    }

    public static TheoryData<string> Boards => ["shop.yaml", "typed.json", "tool-lending.dcb.json", "esdm-first-model"];

    [Theory]
    [MemberData(nameof(Boards))]
    public async Task code_without_labels_imports_exactly_as_before(string board)
    {
        // The same import into an empty project and into one whose code carries no label: the same files, the same report
        var plain = Path.Combine(_directory, "Plain");
        var unlabelled = Path.Combine(_directory, "Unlabelled");
        code(unlabelled, """
            namespace Elsewhere;

            public record Unrelated(Guid Id, string Name);
            public enum Shade { Light, Dark }
            """);

        var (first, plainJson, plainError) = await import(parse([ImportEventModelCommandTests.Board(board), "--out", plain, "--json"]));
        first.Succeeded.ShouldBeTrue(plainError);
        var (second, unlabelledJson, unlabelledError) =
            await import(parse([ImportEventModelCommandTests.Board(board), "--out", unlabelled, "--json"]));
        second.Succeeded.ShouldBeTrue(unlabelledError);

        titleCallouts(unlabelledJson).ShouldBeEmpty();
        written(unlabelled).ShouldBe(written(plain));

        using var plainDocument = JsonDocument.Parse(plainJson);
        using var unlabelledDocument = JsonDocument.Parse(unlabelledJson);
        string[] report(JsonDocument document, string root)
            => document.RootElement.GetProperty("report").EnumerateArray().Select(x => x.GetString()!.Replace(root, "<out>")).ToArray();
        report(unlabelledDocument, unlabelled).ShouldBe(report(plainDocument, plain));
    }
}
