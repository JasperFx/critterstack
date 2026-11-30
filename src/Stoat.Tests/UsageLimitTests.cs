using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#144: on 2026-10-16 the bobcat-1-0 runner's agents hit Claude's usage limit at 15:45 CT. Five became "questions" whose
/// words were the limit message, one hung alive on it, and nothing happened at 16:00. A limit is time, not a failure: each test
/// refuses one way it could be read as something else.
/// </summary>
public class UsageLimitTests
{
    // 15:45 CDT on the day it happened.
    private static readonly DateTimeOffset QuarterTo = DateTimeOffset.Parse("2026-10-16T20:45:00Z");

    [Fact]
    public void claudes_session_limit_is_recognised_with_its_reset_in_the_zone_it_names()
    {
        var limit = UsageLimits.Find("Working on the retry table…\nYou've hit your session limit · resets 4pm (America/Chicago)\n", QuarterTo)
            .ShouldNotBeNull();

        limit.Message.ShouldBe("You've hit your session limit · resets 4pm (America/Chicago)");
        limit.ResetsAt.ShouldBe(DateTimeOffset.Parse("2026-10-16T21:00:00Z"));
        UsageLimits.ResumeAt(limit, QuarterTo).ShouldBe(DateTimeOffset.Parse("2026-10-16T21:00:00Z") + UsageLimits.Margin);
    }

    [Fact]
    public void a_reset_time_already_past_today_is_tomorrows()
    {
        var limit = UsageLimits.Find("You've hit your weekly limit · resets 9:30am (America/Chicago)", QuarterTo).ShouldNotBeNull();

        limit.ResetsAt.ShouldBe(DateTimeOffset.Parse("2026-10-17T14:30:00Z"));
    }

    [Fact]
    public void the_older_epoch_form_and_the_other_tools_waits_are_read_too()
    {
        UsageLimits.Find("Claude AI usage limit reached|1760648400", QuarterTo).ShouldNotBeNull()
            .ResetsAt.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1760648400));

        UsageLimits.Find("■ You've hit your usage limit. Upgrade to Pro or try again in 1h 5m.", QuarterTo).ShouldNotBeNull()
            .ResetsAt.ShouldBe(QuarterTo.AddMinutes(65));

        UsageLimits.Find("[API Error: Quota exceeded for quota metric 'Generate Content'. Please retry in 34s.]", QuarterTo).ShouldNotBeNull()
            .ResetsAt.ShouldBe(QuarterTo.AddSeconds(34));

        UsageLimits.Find("""{"type":"error","error":{"type":"rate_limit_error","message":"Number of requests has exceeded your rate limit"}}""", QuarterTo)
            .ShouldNotBeNull().ResetsAt.ShouldBeNull();
    }

    [Fact]
    public void a_limit_with_no_reset_waits_the_default_and_tries_again()
    {
        var limit = UsageLimits.Find("RESOURCE_EXHAUSTED", QuarterTo).ShouldNotBeNull();

        UsageLimits.ResumeAt(limit, QuarterTo).ShouldBe(QuarterTo + UsageLimits.DefaultWait + UsageLimits.Margin);
    }

    [Fact]
    public void ordinary_words_about_limits_are_never_a_usage_limit()
    {
        UsageLimits.Find("Added a rate limiter to the outbox; the limit tests pass.", QuarterTo).ShouldBeNull();
        UsageLimits.Find("Question for a person: should the retry limit be 3 or 5?", QuarterTo).ShouldBeNull();
        UsageLimits.Find(null, QuarterTo).ShouldBeNull();
    }

    [Fact]
    public void the_limited_agents_are_resumed_once_their_reset_has_passed_earliest_first()
    {
        var resumeAt = new Dictionary<string, DateTimeOffset>
        {
            ["dogfood-623"] = QuarterTo.AddMinutes(17),
            ["dogfood-622"] = QuarterTo.AddMinutes(17),
            ["docs-refresh"] = QuarterTo.AddMinutes(10),
            ["later"] = QuarterTo.AddHours(5),
        };

        UsageLimits.Due(resumeAt, QuarterTo.AddMinutes(20)).ShouldBe(["docs-refresh", "dogfood-622", "dogfood-623"]);
        UsageLimits.Due(resumeAt, QuarterTo).ShouldBeEmpty();
    }

    [Fact]
    public void the_runner_says_it_once_for_every_limited_agent_as_information()
    {
        var limited = new Dictionary<string, DateTimeOffset> { ["dogfood-622"] = QuarterTo.AddMinutes(17), ["docs-refresh"] = QuarterTo.AddMinutes(17) };

        var callout = RunnerCallouts.UsageLimit(limited, QuarterTo).ShouldNotBeNull();

        callout.Kind.ShouldBe("usage-limit");
        callout.Node.ShouldBeNull();
        callout.Detail.ShouldStartWith("2 agents stopped on a usage limit (docs-refresh, dogfood-622)");
        callout.Detail.ShouldContain("Nothing to do");
        RunnerCallouts.UsageLimit(limited, QuarterTo.AddHours(1)).ShouldBeNull();
    }

    [Fact]
    public void a_limited_agent_is_told_to_carry_on_where_it_stopped()
    {
        UsageLimits.ContinuePrompt.ShouldContain("usage limit, which has now reset");
        UsageLimits.ContinuePrompt.ShouldContain("continue exactly");
    }
}
