using System.Text.Json;

namespace Stoat.Coordination.Runner;

/// <summary>What a launched agent said on its way out, read as data (stoat#115).</summary>
/// <param name="Result">Its final message, or null when the run ended without one (an error, a budget hit).</param>
/// <param name="Subtype">Claude Code's own word for how the run ended: <c>success</c>, <c>error_max_turns</c>, …</param>
/// <param name="Usage">Tokens per model (stoat#183), null when the result carries no <c>modelUsage</c>.</param>
public record AgentReport(string? Result, bool IsError, string? Subtype, double? CostUsd, int? Turns, string? Session,
    IReadOnlyList<Claims.ModelTokens>? Usage = null);

/// <summary>A final message's words for a person. <see cref="Flagged"/>: the agent asked one, in the agreed form.</summary>
public record AgentQuestion(string Words, bool Flagged);

/// <summary>
/// The agent's final message as data rather than a log to scrape (stoat#115): Claude Code's
/// <c>--output-format json</c> result, and the words in it a person needs to read.
/// </summary>
/// <remarks>
/// <para>
/// A headless agent can only reach a person in its last message. On the 2026-10-15 run four did ("Decision
/// for you", "Your call", two trade-offs for review), each only in a log nobody read, and
/// <c>--max-attempts 1</c> turned "needs a decision" into "gave up". So the runner reads that message and
/// raises a <c>question</c> callout from it.
/// </para>
/// <para>
/// ⚠️ <b>Nothing is guessed from free text.</b> A question counts as ASKED only in the form the prompt gives
/// the agent (<see cref="AskInstruction"/>): a paragraph that starts with <see cref="Marker"/>. An agent
/// whose node did not go done gets its closing words shown anyway, since a person must look at that node
/// regardless; a node that went done with nothing asked raises nothing. A launcher with no JSON result
/// (codex, gemini) reports nothing, and the runner behaves exactly as before.
/// </para>
/// </remarks>
public static class AgentFinalMessage
{
    public const string Marker = "Question for a person:";

    /// <summary>The longest closing the callout quotes; a flagged question is kept whole up to <see cref="FlaggedLimit"/>.</summary>
    public const int ClosingLimit = 600;

    public const int FlaggedLimit = 2000;

    /// <summary>What the prompt tells an agent that reports its result, so a question it asks is recognised.</summary>
    public const string AskInstruction =
        "If you need a decision or an answer, call the Stoat ask_person tool for this node: it waits for the answer "
        + "and you carry on in this run (stoat#114). Pass needs: \"agent\" for what the plan's lead agent may answer (a technical "
        + "question, a wrong gate step, whether to retry) and needs: \"person\" for a decision only a person can make (scope, a "
        + "trade-off with a cost, anything a go-ahead or a review guards) (stoat#120), and say what you would do if nobody answers as "
        + "recommended (stoat#141). Each call waits about four minutes; if it comes back pending, call it again with the questionId it gave "
        + "you, as often as it takes: the question is still open and a person may be away for hours. " + PendingInstruction + " If that "
        + "tool is not available, or you truly cannot wait, put the question in your final message as a paragraph that starts with "
        + $"\"{Marker}\" and end your run. The runner then holds this node for that person, spending none of its attempts, and they answer "
        + "you from Stoat, which resumes this session with the answer.";

    /// <summary>
    /// ⚠️ What a worker does while its question is pending (stoat#264): it waits. Workers whose question tool timed out went with their
    /// recommendation, and a person's answer then arrived to work already done the other way.
    /// </summary>
    public const string PendingInstruction =
        "While a question is pending, do not carry on with your recommendation unless the question itself said you would (for example "
        + "\"going ahead with X unless you say otherwise\"): a person asked to decide must get to decide before the work is done.";

    /// <summary>
    /// What a resumed agent is told when a person answered the question it left (stoat#141). It resumes its own session,
    /// so it knows the work; this says what came back and that nothing else changed.
    /// </summary>
    public static string AnswerPrompt(string question, string answer, string by)
        => $"""
            {by} answered the question you left for a person.
            You asked:
            <question>
            {question}
            </question>
            Their answer:
            <answer>
            {answer}
            </answer>
            Carry on from where you stopped, in this same worktree and on this same branch, with that answer. The node is claimed
            for you again, as before. Everything your original instructions said still holds: what done means, what not to touch,
            and how to reach a person if you need one again.
            """;

    /// <summary>
    /// Claude Code's result object out of what the agent printed: the last line that is a JSON object of
    /// <c>"type": "result"</c>. Null when there is none, which is never an error: it is a run that said nothing.
    /// </summary>
    public static AgentReport? Parse(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;

        // Usually the whole output is one object; with a warning ahead of it, it is the last line that parses.
        foreach (var candidate in new[] { stdout.Trim() }.Concat(stdout.Split('\n').Select(x => x.Trim()).Reverse()))
        {
            if (!candidate.StartsWith('{')) continue;
            try
            {
                using var document = JsonDocument.Parse(candidate);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || text(root, "type") != "result") continue;

                return new AgentReport(
                    text(root, "result"),
                    root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True,
                    text(root, "subtype"),
                    root.TryGetProperty("total_cost_usd", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDouble() : null,
                    root.TryGetProperty("num_turns", out var turns) && turns.ValueKind == JsonValueKind.Number ? turns.GetInt32() : null,
                    text(root, "session_id"),
                    usage(root));
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    /// <summary>
    /// How much a worker carried into its first call (stoat#187), which is what <c>--lean</c> and the worker MCP profile exist to shrink: fresh input
    /// plus cache reads and writes, off the transcript's first assistant record. It has to come from the transcript, because the result's
    /// <c>usage.iterations</c> holds only the last call (checked on 2.1.314). Null with no transcript, or none with a usage yet.
    /// </summary>
    public static int? FirstCallTokens(string transcript)
    {
        if (!File.Exists(transcript)) return null;

        foreach (var line in File.ReadLines(transcript))
        {
            if (!line.Contains("\"assistant\"", StringComparison.Ordinal)) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (text(root, "type") != "assistant") continue;
                if (root.TryGetProperty("isSidechain", out var sidechain) && sidechain.ValueKind == JsonValueKind.True) continue;
                if (!root.TryGetProperty("message", out var message) || !message.TryGetProperty("usage", out var usage)) continue;

                static int count(JsonElement usage, string name) => usage.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
                return count(usage, "input_tokens") + count(usage, "cache_read_input_tokens") + count(usage, "cache_creation_input_tokens");
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    /// <summary>The result's <c>modelUsage</c>, in the names the real CLI prints (checked against 2.1.314): subagents and any
    /// background model are in it, where the top-level <c>usage</c> has no per-model split.</summary>
    private static IReadOnlyList<Claims.ModelTokens>? usage(JsonElement root)
    {
        if (!root.TryGetProperty("modelUsage", out var models) || models.ValueKind != JsonValueKind.Object) return null;

        static long count(JsonElement model, string name)
            => model.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

        var usage = models.EnumerateObject()
            .Select(x => new Claims.ModelTokens(x.Name, count(x.Value, "inputTokens"), count(x.Value, "outputTokens"), count(x.Value, "cacheReadInputTokens"),
                count(x.Value, "cacheCreationInputTokens"), count(x.Value, "thinkingTokens"),
                x.Value.TryGetProperty("costUSD", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDouble() : null))
            .ToList();
        return usage.Count > 0 ? Claims.ModelTokens.Sum(usage) : null;
    }

    /// <summary>
    /// The words a person needs from a final message: everything from the first paragraph that starts with
    /// <see cref="Marker"/> when the agent asked (flagged), else its closing paragraph(s) within
    /// <see cref="ClosingLimit"/>. Null for an empty message.
    /// </summary>
    public static AgentQuestion? WordsFor(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;

        var paragraphs = message.Replace("\r\n", "\n")
            .Split("\n\n")
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();
        if (paragraphs.Count == 0) return null;

        var asked = paragraphs.FindIndex(x => unformatted(x).StartsWith(Marker, StringComparison.OrdinalIgnoreCase));
        // A question is cut at its end, where a closing is cut at its start: what was asked comes first.
        if (asked >= 0)
        {
            var question = string.Join("\n\n", paragraphs.Skip(asked));
            return new AgentQuestion(question.Length <= FlaggedLimit ? question : question[..(FlaggedLimit - 1)] + "…", true);
        }

        var kept = new List<string>();
        var length = 0;
        for (var i = paragraphs.Count - 1; i >= 0; i--)
        {
            if (kept.Count > 0 && length + paragraphs[i].Length + 2 > ClosingLimit) break;
            kept.Insert(0, paragraphs[i]);
            length += paragraphs[i].Length + 2;
        }

        var closing = string.Join("\n\n", kept);
        return new AgentQuestion(closing.Length <= ClosingLimit ? closing : "…" + closing[^(ClosingLimit - 1)..], false);
    }

    /// <summary>
    /// The question an attempt leaves for a person, or null (stoat#115): whatever it ASKED, and otherwise its
    /// closing words when its node did not go done. A node that went done with nothing asked raises nothing.
    /// A run that ended in error with no message still says how it ended.
    /// </summary>
    public static AgentQuestion? QuestionFrom(AgentReport? report, bool nodeSucceeded)
    {
        if (report is null) return null;

        var words = WordsFor(report.Result);
        if (words is { Flagged: true }) return words;
        if (nodeSucceeded) return null;

        return words ?? (report.IsError || report.Subtype is { } and not "success"
            ? new AgentQuestion($"the agent's run ended with {report.Subtype ?? "an error"} and no final message", false)
            : null);
    }

    /// <summary>One line for the runner's output: how much the attempt cost and how long it went on.</summary>
    public static string Summary(AgentReport report)
        => string.Join(", ", new[]
        {
            report.CostUsd is { } cost ? $"${cost:0.00}" : null,
            report.Turns is { } turns ? $"{turns} turn{(turns == 1 ? "" : "s")}" : null,
            report.Subtype is { } subtype and not "success" ? subtype : null,
        }.Where(x => x is not null));

    /// <summary>A paragraph with its markdown emphasis or heading marks off, so <c>**Question for a person:**</c> counts.</summary>
    private static string unformatted(string paragraph) => paragraph.TrimStart('#', '*', '_', '>', ' ');

    private static string? text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
