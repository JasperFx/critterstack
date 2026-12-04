using Shouldly;
using CritterStack.Coordination;

namespace CritterStack.Tests;

/// <summary>A listing's excerpt reads as a sentence, not as markdown.</summary>
public class MemoryExcerptTests
{
    [Fact]
    public void headings_code_and_table_rules_are_skipped_and_syntax_is_dropped()
    {
        const string body =
            """
            # Why

            Only **Dynamic** codegen sees `Static` miss it — see [the docs](https://x.y).

            ```bash
            dotnet test
            ```

            - first
            1. second
            > quoted

            | a | b |
            |---|---|
            """;

        MemorySummaryView.ExcerptOf(body)
            .ShouldBe("Only Dynamic codegen sees Static miss it — see the docs. first second quoted a b");
    }

    [Fact]
    public void a_long_body_is_cut_at_two_hundred_characters()
    {
        var excerpt = MemorySummaryView.ExcerptOf(new string('x', 300));
        excerpt.Length.ShouldBe(201);
        excerpt.ShouldEndWith("…");
    }
}
