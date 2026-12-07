using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Shouldly;
using Bobcat.Ui.Repositories;

namespace CritterStack.Tests;

/// <summary>
/// The MCP tool reference lists every tool, and says how many there are. It drifted silently once:
/// <c>export_plan</c> shipped without a row, under a page still claiming 59 when there
/// were 60 — found by hand on 2026-10-02. The other pages that state a count drifted too (87 and 86 beside a
/// reference saying 91, the 1.0 docs audit), so every count in the docs is checked against the code.
/// </summary>
public class McpToolReferenceTests
{
    private static IReadOnlyList<string> tools()
        => typeof(CritterStack.Coordination.PlanTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToList();

    private static string root() => GitRemotes.FindRoot(AppContext.BaseDirectory)!;

    private static string reference()
        => File.ReadAllText(Path.Combine(root(), "docs", "reference", "mcp-tools.md"));

    // Every page the docs publish (docs/index.md, guide/, reference/) and the README, by path from the repository root.
    private static IEnumerable<(string Page, string Text)> pages()
    {
        var docs = Path.Combine(root(), "docs");
        var files = new[] { Path.Combine(docs, "index.md"), Path.Combine(root(), "README.md") }
            .Concat(Directory.GetFiles(Path.Combine(docs, "guide"), "*.md"))
            .Concat(Directory.GetFiles(Path.Combine(docs, "reference"), "*.md"));
        return files.Select(f => (Path.GetRelativePath(root(), f), File.ReadAllText(f)));
    }

    // "## Plans — 30 tools {#plans}" and the rows under it, up to the next heading.
    private static IReadOnlyList<(string Section, int Stated, int Rows)> sections()
    {
        var found = new List<(string, int, int)>();
        string? section = null;
        int stated = 0, rows = 0;
        foreach (var line in reference().Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (section != null) found.Add((section, stated, rows));
                var heading = Regex.Match(line, @"^## (.+?) — (\d+) tools?\b");
                section = heading.Success ? heading.Groups[1].Value : null;
                stated = heading.Success ? int.Parse(heading.Groups[2].Value) : 0;
                rows = 0;
            }
            else if (section != null && Regex.IsMatch(line, @"^\| `[a-z_]+` \|"))
            {
                rows++;
            }
        }

        if (section != null) found.Add((section, stated, rows));
        return found;
    }

    [Fact]
    public void every_tool_has_a_row_in_the_reference()
    {
        var page = reference();
        tools().Where(name => !page.Contains($"| `{name}` |", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public void the_reference_states_the_real_count()
    {
        Regex.Match(reference(), @"critterstack serves \*\*(\d+) tools\*\*").Groups[1].Value.ShouldBe(tools().Count.ToString());
    }

    [Fact]
    public void every_section_of_the_reference_states_the_tools_it_lists()
    {
        sections().ShouldNotBeEmpty();
        sections().Where(s => s.Stated != s.Rows).Select(s => $"{s.Section}: says {s.Stated}, lists {s.Rows}").ShouldBeEmpty();
        sections().Sum(s => s.Rows).ShouldBe(tools().Count);
    }

    [Fact]
    public void every_count_of_the_tools_on_any_page_is_the_real_count()
    {
        var total = tools().Count;
        var plans = sections().Single(s => s.Section == "Plans").Rows;
        var wrong = new List<string>();

        foreach (var (page, text) in pages())
        {
            foreach (var line in text.Split('\n'))
            {
                // The reference's own section headings are the test above.
                if (page.EndsWith("mcp-tools.md", StringComparison.Ordinal) && line.StartsWith("## ", StringComparison.Ordinal)) continue;

                // "All 95 tools", "**95 MCP tools**", "carrying all 95 tools".
                foreach (Match count in Regex.Matches(line, @"(?i)\b(\d+)\*{0,2} (?:MCP )?tools\b"))
                {
                    if (count.Groups[1].Value != total.ToString()) wrong.Add($"{page}: \"{count.Value}\" (the code has {total})");
                }

                // "[MCP tool reference](/reference/mcp-tools) — all 95".
                foreach (Match count in Regex.Matches(line, @"\(/reference/mcp-tools\)\s*—\s*all (\d+)\b"))
                {
                    if (count.Groups[1].Value != total.ToString()) wrong.Add($"{page}: \"{count.Value}\" (the code has {total})");
                }

                // "all 30 plan tools".
                foreach (Match count in Regex.Matches(line, @"(?i)\ball (\d+) plan tools\b"))
                {
                    if (count.Groups[1].Value != plans.ToString()) wrong.Add($"{page}: \"{count.Value}\" (the Plans section lists {plans})");
                }
            }
        }

        wrong.ShouldBeEmpty();
    }
}
