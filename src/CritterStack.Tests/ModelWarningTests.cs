using Shouldly;
using CritterStack.Coordination.EventModel;

namespace CritterStack.Tests;

/// <summary>
/// The Event Model tools' --json warnings, read into one shape, kept per source, and dismissed by a person. Each
/// refusal has a test named for it.
/// </summary>
public class ModelWarningTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-model-warnings-{Guid.NewGuid():N}");
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    // What `wolverine scaffold --json` writes (wolverine#4928), trimmed.
    private static string scaffold(string missingIdMessage = "ApproveAdoption decides against Shelter and Animal, and has no ShelterId member for Shelter.")
        => $$"""
        {
          "model": "CritterCrush",
          "output": "src/CritterCrush",
          "dryRun": false,
          "files": [{ "path": "Features/Adoption/ApproveAdoption.cs", "mode": "write" }],
          "notices": [
            { "kind": "Wrote", "code": "file-written", "subject": "ApproveAdoption", "message": "wrote it", "path": "Features/Adoption/ApproveAdoption.cs" },
            { "kind": "Exists", "code": "file-exists", "subject": "Shelter", "message": "left as it is", "path": "Features/Shelter.cs" },
            { "kind": "Warning", "code": "missing-stream-id-member", "subject": "ApproveAdoption", "message": "{{missingIdMessage}}", "path": "Features/Adoption/ApproveAdoption.cs" },
            { "kind": "Edit", "code": "apply-methods-by-hand", "subject": "Animal", "message": "Add Apply(AdoptionApproved) to Animal." }
          ]
        }
        """;

    // What `bobcat import-event-model --json` writes (bobcat#454), trimmed.
    private const string Import =
        """
        {
          "model": "CritterCrush",
          "callouts": [
            {
              "slice": "RequestHomeCheck",
              "code": "stream-start-from-unimported-chapter",
              "aggregates": ["HomeCheck"],
              "message": "RequestHomeCheck decides against HomeCheck only because of ApplicationReviewed, from ShelterReviewsApplication, which was not imported. Does it start the HomeCheck stream?",
              "evidence": { "events": ["ApplicationReviewed"], "examples": ["Requesting a home check"], "chapters": ["ShelterReviewsApplication"] },
              "override": "--starts-stream RequestHomeCheck=HomeCheck"
            },
            {
              "slice": "",
              "code": "spec-project-file-kept",
              "aggregates": [],
              "message": "CritterCrush.Specs.csproj already exists and was kept.",
              "evidence": { "events": [], "examples": [] },
              "file": "CritterCrush.Specs/CritterCrush.Specs.csproj"
            },
            {
              "slice": "",
              "code": "app-program-not-public",
              "aggregates": [],
              "message": "The application declares no public Program.",
              "evidence": { "events": [], "examples": [] },
              "file": "src/CritterCrush/Program.cs",
              "fix": "public partial class Program;"
            }
          ],
          "report": [],
          "files": []
        }
        """;

    private ModelWarningStore store() => new(_dataPath);

    [Fact]
    public void a_report_of_what_went_right_is_never_a_warning()
    {
        var scaffolded = ModelWarningParser.Parse(scaffold(), out _)!.Value;
        scaffolded.Tool.ShouldBe(ModelWarningTools.Scaffold);
        scaffolded.Warnings.Select(x => x.Code).ShouldBe(["missing-stream-id-member", "apply-methods-by-hand"]);

        var imported = ModelWarningParser.Parse(Import, out _)!.Value;
        imported.Tool.ShouldBe(ModelWarningTools.Import);
        imported.Warnings.Select(x => x.Code).ShouldBe(["stream-start-from-unimported-chapter", "app-program-not-public"]);
    }

    [Fact]
    public void an_import_callout_keeps_its_evidence_and_the_flag_that_settles_it()
    {
        var homeCheck = ModelWarningParser.Parse(Import, out _)!.Value.Warnings[0];

        homeCheck.ShouldSatisfyAllConditions(
            x => x.Slice.ShouldBe("RequestHomeCheck"),
            x => x.Fix.ShouldBe("--starts-stream RequestHomeCheck=HomeCheck"),
            x => x.Events.ShouldBe(["ApplicationReviewed"]),
            x => x.Chapters.ShouldBe(["ShelterReviewsApplication"]),
            x => x.Aggregates.ShouldBe(["HomeCheck"]));

        // A project callout's fix is its exact line, and its path the file it is about.
        var program = ModelWarningParser.Parse(Import, out _)!.Value.Warnings[1];
        (program.Fix, program.Path).ShouldBe(("public partial class Program;", "src/CritterCrush/Program.cs"));
    }

    [Fact]
    public void a_body_that_is_neither_tool_is_refused_with_the_reason()
    {
        ModelWarningParser.Parse("""{ "name": "CritterCrush", "slices": [] }""", out var error).ShouldBeNull();
        error.ShouldContain("neither `notices`");
        ModelWarningParser.Parse("not json", out error).ShouldBeNull();
        error.ShouldStartWith("not JSON");
    }

    [Fact]
    public void each_tool_replaces_only_its_own_last_report_and_both_survive_a_restart()
    {
        var warnings = store();
        warnings.Store(scaffold(), null, Noon, out _)!.Source.ShouldBe(ModelWarningTools.Scaffold);
        warnings.Store(Import, null, Noon, out _)!.Source.ShouldBe(ModelWarningTools.Import);

        // The scaffold again, with the warning fixed: the import's stand.
        warnings.Store("""{ "model": "CritterCrush", "notices": [] }""", null, Noon.AddMinutes(5), out _);

        var reopened = store().View();
        reopened.Warnings.Select(x => x.Warning.Code).ShouldBe(["app-program-not-public", "stream-start-from-unimported-chapter"]);
        reopened.Sources.Select(x => (x.Source, x.Warnings)).ShouldBe([(ModelWarningTools.Import, 2), (ModelWarningTools.Scaffold, 0)]);
    }

    [Fact]
    public void a_rewording_never_turns_one_warning_into_a_new_one()
    {
        var warnings = store();
        var key = warnings.Store(scaffold(), null, Noon, out _)!.Warnings.Single(x => x.Code == "missing-stream-id-member").Key;
        warnings.Dismiss(key, "jeremy", "Shelter is read, not decided against", Noon, out _).ShouldNotBeNull();

        // The next Wolverine says the same thing in other words: the same warning, still dismissed.
        warnings.Store(scaffold("ApproveAdoption needs a ShelterId member to load the Shelter stream."), null, Noon.AddMinutes(5), out _);

        var view = warnings.View().Warnings.Single(x => x.Warning.Code == "missing-stream-id-member");
        view.Warning.Key.ShouldBe(key);
        view.Dismissed.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.By.ShouldBe("jeremy"), x => x.Reason.ShouldBe("Shelter is read, not decided against"));
    }

    [Fact]
    public void a_dismissal_never_outlives_the_warning_it_was_about()
    {
        var warnings = store();
        var key = warnings.Store(scaffold(), null, Noon, out _)!.Warnings.Single(x => x.Code == "missing-stream-id-member").Key;
        warnings.Dismiss(key, "jeremy", null, Noon, out _);

        // Fixed, and reported away: the dismissal goes with it.
        warnings.Store("""{ "model": "CritterCrush", "notices": [] }""", null, Noon.AddMinutes(5), out _);

        // When the same warning comes back later, it comes back for a reason nobody has looked at, so it is not hidden.
        warnings.Store(scaffold(), null, Noon.AddMinutes(10), out _);
        warnings.View().Warnings.Single(x => x.Warning.Key == key).Dismissed.ShouldBeNull();
    }

    [Fact]
    public void only_a_reported_warning_can_be_dismissed_and_a_dismissal_can_be_taken_back()
    {
        var warnings = store();
        warnings.Dismiss("0123456789abcdef", "jeremy", null, Noon, out var error).ShouldBeNull();
        error.ShouldContain("no reported warning");

        var key = warnings.Store(Import, null, Noon, out _)!.Warnings[0].Key;
        warnings.Dismiss(key, " ", null, Noon, out error).ShouldBeNull();
        error.ShouldContain("'by'");

        warnings.Dismiss(key, "jeremy", null, Noon, out _).ShouldNotBeNull();
        warnings.Restore(key).ShouldBeTrue();
        warnings.Restore(key).ShouldBeFalse();
        warnings.View().Warnings.ShouldAllBe(x => x.Dismissed == null);
    }

    [Fact]
    public void a_source_name_never_escapes_the_data_directory()
    {
        store().Store(Import, "../elsewhere", Noon, out var error).ShouldBeNull();
        error.ShouldContain("not a usable source name");
    }
}
