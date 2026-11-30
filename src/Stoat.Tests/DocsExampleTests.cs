using Shouldly;
using Stoat.Coordination;

namespace Stoat.Tests;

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

    private static string repositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "stoat.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("no stoat.slnx above the test assembly");
    }
}
