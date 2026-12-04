using System.Text.RegularExpressions;
using Shouldly;
using CritterStack.Coordination.GitHub;
using Xunit;

namespace CritterStack.Tests;

/// <summary>
/// The sweep's GraphQL query is checked by nothing but GitHub, and GitHub rejects the WHOLE query for one bad field:
/// 0.5.1-local.17 asked for <c>annotations(first: 5) { title … }</c>, a connection read without <c>nodes</c>, and every sweep
/// failed until someone read the log. A paginated connection selects its items through <c>nodes</c> (or <c>edges</c>),
/// beside counts like <c>totalCount</c>; nothing else may sit directly inside one.
/// </summary>
public class GitHubGraphQueryShapeTests
{
    private static readonly string[] ConnectionMembers = ["nodes", "edges", "totalCount", "pageInfo",
        "checkRunCountsByState", "statusContextCountsByState"];

    public static TheoryData<string> Queries() => new()
    {
        GitHubGraph.BuildQuery("JasperFx", "bobcat", [1, 2]),
        // A failing check run's annotations come from their own query.
        GitHubGraph.AnnotationsQuery(["CR_kwDOA1", "CR_kwDOA2"])
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void every_paginated_connection_selects_through_nodes(string query)
    {

        var connections = Regex.Matches(query, @"(\w+)\((?:first|last): \d+\) \{");
        connections.Count.ShouldBeGreaterThan(0);

        foreach (Match connection in connections)
        {
            var body = selectionAt(query, connection.Index + connection.Length - 1);
            foreach (var field in topLevelFields(body))
                ConnectionMembers.ShouldContain(field,
                    $"'{connection.Groups[1].Value}' is a connection: '{field}' must be read inside nodes {{ … }}");
        }
    }

    [Fact]
    public void a_check_runs_annotations_are_read_through_nodes()
        => GitHubGraph.AnnotationsQuery(["CR_kwDOA1"])
            .ShouldContain("annotations(first: 5) { nodes { title message annotationLevel } }");

    /// <summary>The text between the brace at <paramref name="open"/> and its match.</summary>
    private static string selectionAt(string query, int open)
    {
        var depth = 0;
        for (var i = open; i < query.Length; i++)
        {
            if (query[i] == '{') depth++;
            else if (query[i] == '}' && --depth == 0) return query.Substring(open + 1, i - open - 1);
        }

        throw new InvalidOperationException("unbalanced braces in the sweep query");
    }

    /// <summary>The field names at depth zero of a selection set, ignoring arguments, nested selections and fragments.</summary>
    private static IEnumerable<string> topLevelFields(string selection)
    {
        var depth = 0;
        var flat = new System.Text.StringBuilder();
        foreach (var c in selection)
        {
            if (c is '{' or '(') depth++;
            else if (c is '}' or ')') depth--;
            else if (depth == 0) flat.Append(c);
        }

        return flat.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !t.StartsWith("...") && t != "on");
    }
}
