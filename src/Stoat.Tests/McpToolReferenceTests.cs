using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Shouldly;
using Stoat.Console.Repositories;

namespace Stoat.Tests;

/// <summary>
/// The MCP tool reference lists every tool, and says how many there are. It drifted silently once:
/// <c>export_plan</c> shipped (stoat#65) without a row, under a page still claiming 59 when there
/// were 60 — found by hand on 2026-10-02.
/// </summary>
public class McpToolReferenceTests
{
    private static IReadOnlyList<string> tools()
        => typeof(Stoat.Coordination.PlanTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToList();

    private static string reference()
        => File.ReadAllText(Path.Combine(GitRemotes.FindRoot(AppContext.BaseDirectory)!, "docs", "reference", "mcp-tools.md"));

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
}
