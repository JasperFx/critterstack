using Shouldly;
using CritterStack.Coordination.Gates;

namespace CritterStack.Tests;

/// <summary>The one duration grammar a step's <c>timeout:</c> and <c>critterstack gate exec --timeout</c> share.</summary>
public class DurationsTests
{
    [Theory]
    [InlineData("20m", 20 * 60)]
    [InlineData("90s", 90)]
    [InlineData("1h", 3600)]
    [InlineData("1h30m", 5400)]
    [InlineData("1h 30m 15s", 5415)]
    [InlineData("2d", 2 * 86400)]
    [InlineData("1.5h", 5400)]
    [InlineData("00:20:00", 20 * 60)]
    [InlineData("1.02:00:00", 26 * 3600)]
    [InlineData(" 45S ", 45)]
    public void reads_units_and_the_clock_form(string text, int seconds)
    {
        Durations.Parse(text).ShouldBe(TimeSpan.FromSeconds(seconds));
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("20")]
    [InlineData("m")]
    [InlineData("20m 1h")] // out of order
    [InlineData("")]
    [InlineData(null)]
    public void anything_else_is_not_a_duration(string? text)
    {
        Durations.Parse(text).ShouldBeNull();
    }

    [Theory]
    [InlineData(20 * 60, "20m")]
    [InlineData(5400, "1h30m")]
    [InlineData(90, "1m30s")]
    [InlineData(45, "45s")]
    [InlineData(86400 + 60, "1d1m")]
    [InlineData(0, "0s")]
    public void writes_the_canonical_form_which_reads_back_to_the_same_value(int seconds, string expected)
    {
        var span = TimeSpan.FromSeconds(seconds);
        Durations.Format(span).ShouldBe(expected);
        Durations.Parse(expected).ShouldBe(span);
    }

    [Fact]
    public void a_sub_second_value_falls_back_to_the_clock_form_rather_than_losing_the_fraction()
    {
        var span = TimeSpan.FromMilliseconds(1500);
        Durations.Parse(Durations.Format(span)).ShouldBe(span);
    }
}
