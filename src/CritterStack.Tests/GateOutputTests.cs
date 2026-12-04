using Shouldly;
using CritterStack.Coordination.Gates;

namespace CritterStack.Tests;

/// <summary>The last lines a <c>critterstack gate exec</c> command printed, kept so a failure says why.</summary>
public class GateOutputTests
{
    [Fact]
    public void the_tail_is_the_last_lines_within_the_limit()
    {
        var printed = new GateOutput();
        for (var i = 0; i < 500; i++) printed.Append(0, $"line {i:D4} of a long and noisy test run\n");

        var tail = printed.Tail()!;

        tail.Length.ShouldBeLessThanOrEqualTo(GateOutput.TailLimit);
        tail.ShouldEndWith("line 0499 of a long and noisy test run");
        tail.ShouldNotContain("line 0400 ");
    }

    [Fact]
    public void two_streams_never_splice_into_one_line()
    {
        var printed = new GateOutput();
        printed.Append(0, "Build star");
        printed.Append(1, "warning: something\n");
        printed.Append(0, "ted\n");

        printed.Tail()!.Split('\n').ShouldBe(["warning: something", "Build started"]);
    }

    [Fact]
    public void a_last_line_with_no_newline_still_counts()
    {
        var printed = new GateOutput();
        printed.Append(1, "Killed");

        printed.Tail().ShouldBe("Killed");
    }

    [Fact]
    public void colour_codes_progress_redraws_and_blank_lines_are_dropped()
    {
        GateOutput.Bound("\u001b[31merror\u001b[0m here\r\n\r\n  50%\r 75%\r100%\n\n").ShouldBe("error here\n100%");
    }

    [Fact]
    public void one_line_longer_than_the_limit_keeps_its_end()
    {
        var tail = GateOutput.Bound(new string('x', 5000) + "the end")!;

        tail.Length.ShouldBe(GateOutput.TailLimit);
        tail.ShouldEndWith("the end");
    }

    [Fact]
    public void nothing_printed_is_no_tail()
    {
        new GateOutput().Tail().ShouldBeNull();
        GateOutput.Bound(" \n\r\n ").ShouldBeNull();
    }

    [Fact]
    public void the_reason_is_the_last_build_error_when_there_is_one()
    {
        GateOutput.Reason("""
            /src/Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.
            Build FAILED.
                0 Warning(s)
                1 Error(s)
            """).ShouldBe("/src/Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.");
    }

    [Fact]
    public void the_reason_without_a_build_error_is_the_last_line()
    {
        GateOutput.Reason("Passed: 3626\nFailed! - Failed: 2, Passed: 3626").ShouldBe("Failed! - Failed: 2, Passed: 3626");
    }

    [Theory]
    [InlineData(7, "7s")]
    [InlineData(92, "1m 32s")]
    [InlineData(3840, "1h 4m")]
    public void a_duration_reads_at_a_glance(int seconds, string expected)
    {
        GateOutput.Duration(TimeSpan.FromSeconds(seconds)).ShouldBe(expected);
    }
}
