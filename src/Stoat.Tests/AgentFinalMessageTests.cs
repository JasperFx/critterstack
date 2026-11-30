using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#115: a launched agent's final message read as data, and the question it leaves for a person.
/// Each refusal has a test named for the wrong answer it refuses.
/// </summary>
public class AgentFinalMessageTests
{
    private static string json(string result, bool isError = false, string subtype = "success")
        => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "result", ["subtype"] = subtype, ["is_error"] = isError, ["num_turns"] = 42,
            ["result"] = result, ["session_id"] = "0d7c6a3e", ["total_cost_usd"] = 1.234,
        });

    private static AgentReport report(string? result, bool isError = false, string subtype = "success")
        => new(result, isError, subtype, 1.2, 40, "s");

    // ------------------------------------------------------------------- the result as data

    [Fact]
    public void claudes_json_result_is_read_as_data()
    {
        var parsed = AgentFinalMessage.Parse(json("Built the slice. All four specs pass."))!;

        parsed.Result.ShouldBe("Built the slice. All four specs pass.");
        parsed.IsError.ShouldBeFalse();
        parsed.CostUsd.ShouldBe(1.234);
        parsed.Turns.ShouldBe(42);
        parsed.Session.ShouldBe("0d7c6a3e");
        AgentFinalMessage.Summary(parsed).ShouldBe("$1.23, 42 turns");
    }

    [Fact]
    public void a_warning_printed_ahead_of_the_result_is_passed_over()
    {
        AgentFinalMessage.Parse("warning: something about your config\n" + json("done"))!.Result.ShouldBe("done");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Built the slice.")]               // text mode: nothing to read as data
    [InlineData("{\"type\":\"system\"}")]           // JSON, but not a result
    [InlineData("{ not json")]
    public void output_that_is_not_a_result_is_no_report(string stdout)
    {
        AgentFinalMessage.Parse(stdout).ShouldBeNull();
    }

    // ------------------------------------------------------------------- the words for a person

    [Fact]
    public void an_asked_question_is_kept_from_the_marker_on_even_in_bold()
    {
        var words = AgentFinalMessage.WordsFor("""
            Built the outbox purge and ran CoreTests: 3,628 green.

            **Question for a person:** should InboxStaleTime default to 5 minutes or 15?

            I left it at 5 minutes until you say.
            """)!;

        words.Flagged.ShouldBeTrue();
        words.Words.ShouldBe("**Question for a person:** should InboxStaleTime default to 5 minutes or 15?\n\nI left it at 5 minutes until you say.");
    }

    [Fact]
    public void without_a_question_the_closing_paragraphs_fit_the_limit()
    {
        var words = AgentFinalMessage.WordsFor(string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"Paragraph {i} of a long report.")))!;

        words.Flagged.ShouldBeFalse();
        words.Words.Length.ShouldBeLessThanOrEqualTo(AgentFinalMessage.ClosingLimit);
        words.Words.ShouldEndWith("Paragraph 40 of a long report.");
        words.Words.ShouldNotContain("Paragraph 1 of");
    }

    [Fact]
    public void one_paragraph_longer_than_the_limit_keeps_its_end()
    {
        var words = AgentFinalMessage.WordsFor(new string('x', 2000) + " Your call.")!;

        words.Words.Length.ShouldBe(AgentFinalMessage.ClosingLimit);
        words.Words.ShouldStartWith("…");
        words.Words.ShouldEndWith("Your call.");
    }

    [Fact]
    public void the_instruction_the_prompt_gives_is_the_form_that_is_recognised()
    {
        AgentFinalMessage.AskInstruction.ShouldContain(AgentFinalMessage.Marker);
        AgentFinalMessage.WordsFor($"Done.\n\n{AgentFinalMessage.Marker} which one?")!.Flagged.ShouldBeTrue();
    }

    // ------------------------------------------------------------------- the question an attempt leaves

    [Fact]
    public void an_attempt_whose_node_went_done_with_nothing_asked_raises_no_question()
    {
        // No noise on the strip: a finished node's report is the runner's output, not a person's work.
        AgentFinalMessage.QuestionFrom(report("Built it. Decision for you: none really."), nodeSucceeded: true).ShouldBeNull();
    }

    [Fact]
    public void an_asked_question_is_raised_even_when_the_node_went_done()
    {
        var question = AgentFinalMessage.QuestionFrom(report("PR open.\n\nQuestion for a person: one broker round trip per envelope — acceptable?"), true)!;

        question.Flagged.ShouldBeTrue();
        question.Words.ShouldStartWith("Question for a person:");
    }

    [Fact]
    public void a_node_that_did_not_go_done_raises_its_agents_closing_words()
    {
        var question = AgentFinalMessage.QuestionFrom(report("I could not make the RavenDB store work.\n\nYour call: skip it or change the policy?"), false)!;

        question.Flagged.ShouldBeFalse();
        question.Words.ShouldContain("Your call: skip it or change the policy?");
    }

    [Fact]
    public void a_run_that_ended_in_error_with_no_message_still_says_how_it_ended()
    {
        AgentFinalMessage.QuestionFrom(report(null, true, "error_max_budget_usd"), false)!.Words
            .ShouldBe("the agent's run ended with error_max_budget_usd and no final message");
    }

    [Fact]
    public void a_launcher_that_reports_no_result_raises_nothing_from_its_text()
    {
        // Codex and Gemini print text: nothing is parsed, so nothing is guessed. Today's behaviour exactly.
        AgentFinalMessage.QuestionFrom(AgentFinalMessage.Parse("Your call: skip it or change the policy?"), false).ShouldBeNull();
    }
}

/// <summary>stoat#115 against a real process: the runner's pipe keeps the JSON back and the log reads as it always did.</summary>
public class AgentPipeTests
{
    private static async Task<(AgentReport? Report, string Log)> runAsync(string script, bool reportsResult)
    {
        var log = Path.Combine(Path.GetTempPath(), $"stoat-agent-{Guid.NewGuid():N}.log");
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("/bin/sh", ["-c", script])
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var process = System.Diagnostics.Process.Start(start)!;
            var report = await RunPlanCommand.pipe(process, log, reportsResult).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            return (report, await File.ReadAllTextAsync(log, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(log);
        }
    }

    private const string Result =
        """{"type":"result","subtype":"success","is_error":false,"num_turns":12,"result":"Built it.\n\nQuestion for a person: 5 or 15?","session_id":"s-1","total_cost_usd":0.5}""";

    [Fact]
    public async Task a_json_result_is_kept_back_and_the_log_gets_the_message_as_text()
    {
        var (report, log) = await runAsync($"echo 'warming up' >&2; printf '%s\\n' '{Result}'", reportsResult: true);

        report!.Result.ShouldBe("Built it.\n\nQuestion for a person: 5 or 15?");
        log.ShouldContain("warming up");
        log.ShouldContain("Question for a person: 5 or 15?");
        log.ShouldContain("— $0.50, 12 turns, session s-1");
        log.ShouldNotContain("\"type\":\"result\"");
    }

    [Fact]
    public async Task output_that_is_no_result_goes_into_the_log_as_printed()
    {
        var (report, log) = await runAsync("echo 'not json at all'", reportsResult: true);

        report.ShouldBeNull();
        log.ShouldContain("not json at all");
    }

    [Fact]
    public async Task a_launcher_with_no_result_writes_its_log_as_before_and_reports_nothing()
    {
        var (report, log) = await runAsync($"printf '%s\\n' '{Result}'", reportsResult: false);

        report.ShouldBeNull();
        log.ShouldContain("\"type\":\"result\"");
    }

    // stoat#183: the shape Claude Code 2.1.314 printed, trimmed. modelUsage is camelCase where usage is snake_case.
    private const string ResultWithUsage =
        """{"type":"result","subtype":"success","is_error":false,"num_turns":3,"result":"ok","session_id":"s-1","total_cost_usd":0.5,"usage":{"input_tokens":4},"modelUsage":{"claude-haiku-5-5":{"inputTokens":4,"outputTokens":302,"cacheReadInputTokens":71557,"cacheCreationInputTokens":5154,"thinkingTokens":153,"costUSD":0.25},"claude-opus-5-5":{"inputTokens":9,"outputTokens":1000,"cacheReadInputTokens":900000,"cacheCreationInputTokens":2000,"thinkingTokens":0,"costUSD":0.25}}}""";

    [Fact]
    public void a_result_says_what_each_model_used_biggest_first()
    {
        var usage = AgentFinalMessage.Parse(ResultWithUsage)!.Usage!;

        usage.Select(x => x.Model).ShouldBe(["claude-opus-5-5", "claude-haiku-5-5"]);
        var haiku = usage.Single(x => x.Model == "claude-haiku-5-5");
        (haiku.Input, haiku.Output, haiku.CacheRead, haiku.CacheWrite, haiku.Thinking).ShouldBe((4L, 302L, 71557L, 5154L, 153L));
        haiku.CostUsd.ShouldBe(0.25);
    }

    [Fact]
    public void a_result_with_no_model_usage_reports_none()
    {
        AgentFinalMessage.Parse("""{"type":"result","result":"ok","total_cost_usd":0.5}""")!.Usage.ShouldBeNull();
    }

    // stoat#187: the record shape Claude Code 2.1.314 writes, trimmed. Bookkeeping lines come first, and a subagent's record is not the worker's.
    [Fact]
    public void the_first_call_is_read_off_the_transcripts_first_assistant_record()
    {
        var transcript = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(transcript,
            [
                """{"type":"permission-mode"}""",
                """{"type":"user","message":{"content":"the assistant word appears here"}}""",
                """{"type":"assistant","isSidechain":true,"message":{"usage":{"input_tokens":1,"cache_read_input_tokens":1,"cache_creation_input_tokens":1}}}""",
                """{"type":"assistant","message":{"usage":{"input_tokens":2,"cache_read_input_tokens":81981,"cache_creation_input_tokens":12980}}}""",
                """{"type":"assistant","message":{"usage":{"input_tokens":9,"cache_read_input_tokens":999999,"cache_creation_input_tokens":9}}}""",
            ]);

            AgentFinalMessage.FirstCallTokens(transcript).ShouldBe(94963);
        }
        finally
        {
            File.Delete(transcript);
        }
    }

    [Fact]
    public void a_transcript_with_nothing_to_read_has_no_first_call()
    {
        AgentFinalMessage.FirstCallTokens("/no/such/transcript.jsonl").ShouldBeNull();
    }
}
