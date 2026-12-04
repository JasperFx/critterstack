using Shouldly;
using CritterStack.Coordination;

namespace CritterStack.Tests;

/// <summary>
/// The Plans guide opens on a whole plan (docs walkthrough, 2026-10-27). A reader copies it first, so it has to be a
/// plan the parser accepts as written: this test reads it out of the page.
/// </summary>
public class DocsExampleTests
{
    [Fact]
    public void the_plans_guides_whole_plan_parses_as_written()
    {
        var page = File.ReadAllText(Path.Combine(repositoryRoot(), "docs", "guide", "plans.md"));
        var start = page.IndexOf("```yaml\nschema: 1", StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0, "the guide's whole plan is gone");
        var body = start + "```yaml\n".Length;
        var yaml = page[body..page.IndexOf("```", body, StringComparison.Ordinal)];

        var parsed = PlanParser.Parse(yaml);

        parsed.Errors.ShouldBeEmpty();
        parsed.Document!.Nodes.Select(x => x.Id).ShouldBe(["fix-codegen", "ship-fisher", "critterstack-takes-fisher", "critterstack-green"]);
    }

    [Fact]
    public void every_whole_plan_in_the_plans_guide_parses_as_written_with_no_warning()
    {
        var page = File.ReadAllText(Path.Combine(repositoryRoot(), "docs", "guide", "plans.md"));
        var plans = 0;
        for (var start = page.IndexOf("```yaml\nschema: 1", StringComparison.Ordinal); start >= 0;
             start = page.IndexOf("```yaml\nschema: 1", start + 1, StringComparison.Ordinal))
        {
            var body = start + "```yaml\n".Length;
            var parsed = PlanParser.Parse(page[body..page.IndexOf("```", body, StringComparison.Ordinal)]);

            parsed.Errors.ShouldBeEmpty();
            parsed.Warnings.ShouldBeEmpty();
            plans++;
        }

        // The whole plan and the pr node's own (critterstack#33).
        plans.ShouldBeGreaterThanOrEqualTo(2);
    }

    private static string repositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "critterstack.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("no critterstack.slnx above the test assembly");
    }
}
