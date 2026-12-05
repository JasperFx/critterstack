using CritterStack.Coordination.Sessions;
using Shouldly;

namespace CritterStack.Tests;

/// <summary>critterstack#74: an agent's last line reads as plain text, never its raw markdown.</summary>
public class TranscriptPlainTextTests
{
    [Theory]
    [InlineData("Batch 13 is pushed: **a7c552d** on main.", "Batch 13 is pushed: a7c552d on main.")]
    [InlineData("See [PR #1178](https://github.com/JasperFx/wolverine/pull/1178) for it", "See PR #1178 for it")]
    [InlineData("`dotnet test` passed, *all* of it", "dotnet test passed, all of it")]
    [InlineData("## Done", "Done")]
    [InlineData("- a_tool_class_is_never_left_off_the_mcp_server passes", "a_tool_class_is_never_left_off_the_mcp_server passes")]
    [InlineData("3 * 4 = 12", "3 * 4 = 12")]
    public void a_last_line_reads_as_plain_text(string markdown, string plain)
        => TranscriptTail.PlainText(markdown).ShouldBe(plain);
}
