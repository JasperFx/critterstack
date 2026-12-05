using System.Text;
using System.Text.Json;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// What the end of a session transcript says. A transcript is JSONL and runs to megabytes, so only
/// the last <c>bytes</c> are ever read — the questions asked of it are all about the LAST turn, and
/// a session's history is not critterstack's to keep (issue #4 is the channel for what an agent chooses to
/// record).
///
/// <para>
/// Three facts come out, and between them they carry the whole stopped-with-cause derivation:
/// when the session last did anything, whether a human interrupted it, and whether it was
/// mid-turn. The last of those is the difference between an agent that finished and an agent that
/// was killed holding something — the distinction the 2026-08-10 supervision failures turned on.
/// </para>
/// </summary>
public sealed record TranscriptTail(
    DateTimeOffset? LastActivityAt,
    string? Branch,
    bool Interrupted,
    bool MidTurn,
    bool CleanExit = false,
    SessionLine? LastSaid = null)
{
    /// <summary>The longest last line a session's row carries (critterstack#66): its first line, cut to this.</summary>
    public const int SaidLength = 160;

    /// <summary>The record Claude Code writes on its way out of a graceful exit, last in the file. Checked on 2.1.314: a
    /// <c>/exit</c> leaves it last, and a session killed by SIGKILL, SIGTERM or SIGHUP, idle or mid-turn, leaves none, so it is
    /// never a turn's end being mistaken for an exit.</summary>
    public const string ExitRecord = "cost-state";

    /// <summary>The marker Claude Code writes into the transcript when a human stops a turn. This
    /// string IS the evidence for <see cref="StopCauses.UserInterrupted"/> — the "silent user-stop
    /// casualty" turns out not to be silent at all, just unread.</summary>
    public const string InterruptMarker = "[Request interrupted by user";

    public static readonly TranscriptTail Empty = new(null, null, false, false);

    public bool IsEmpty => !CleanExit && LastActivityAt is null && Branch is null && !Interrupted && !MidTurn;

    private static readonly JsonDocumentOptions jsonOptions = new() { AllowTrailingCommas = true };

    /// <summary>Read and fold the last <paramref name="bytes"/> of a transcript.</summary>
    public static TranscriptTail Read(string path, int bytes)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var length = stream.Length;
        var take = (int)Math.Min(bytes, length);
        var partial = take < length;

        stream.Seek(length - take, SeekOrigin.Begin);

        var buffer = new byte[take];
        var read = stream.Read(buffer, 0, take);

        return Parse(Encoding.UTF8.GetString(buffer, 0, read), dropFirstLine: partial);
    }

    /// <summary>
    /// Fold a run of JSONL. <paramref name="dropFirstLine"/> when the text began mid-file, where
    /// the first line is a fragment of a record rather than a record. Anything that does not parse
    /// is skipped rather than thrown on: a transcript is being appended to while we read it, so the
    /// last line is routinely half-written, and one torn line must not cost the whole tail.
    /// </summary>
    public static TranscriptTail Parse(string jsonl, bool dropFirstLine)
    {
        var lines = jsonl.Split('\n');
        DateTimeOffset? lastActivity = null;
        string? branch = null;

        // The last entry that is part of the CONVERSATION. The transcript also carries bookkeeping
        // lines (mode, titles, file-history snapshots) with no timestamp and no bearing on whether
        // a turn was in flight, and folding those in would call every session mid-turn.
        var interrupted = false;
        var midTurn = false;
        var sawConversation = false;
        string? lastRecord = null;
        SessionLine? said = null;
        DateTimeOffset? recordAt = null;

        for (var i = dropFirstLine ? 1 : 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;

            JsonElement root;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line, jsonOptions);
                root = document.RootElement;
            }
            catch
            {
                continue;
            }

            using (document)
            {
                if (root.ValueKind != JsonValueKind.Object) continue;

                recordAt = null;
                if (text(root, "timestamp") is { Length: > 0 } stamp
                    && DateTimeOffset.TryParse(stamp, out var parsed))
                {
                    lastActivity = parsed;
                    recordAt = parsed;
                }

                if (text(root, "gitBranch") is { Length: > 0 } observedBranch) branch = observedBranch;

                var kind = text(root, "type");
                lastRecord = kind;
                if (kind is not ("user" or "assistant")) continue;

                sawConversation = true;
                var content = message(root);

                if (kind == "assistant")
                {
                    // An assistant turn that ends in a tool call is not finished — the tool result
                    // would have followed. One that ends in text is the end of the turn.
                    interrupted = false;
                    midTurn = hasBlock(content, "tool_use");
                    // The agent's own words, never a tool call: its last text, first line (critterstack#66).
                    if (lastText(content) is { } words && recordAt is { } at) said = new SessionLine(words, at);
                    continue;
                }

                interrupted = carriesInterrupt(content);

                // A user entry is either a prompt or a tool result, and both leave the assistant
                // owing an answer — unless it is the interrupt marker, which is where a turn ends.
                midTurn = !interrupted;
            }
        }

        return sawConversation || lastActivity is not null || branch is not null
            ? new TranscriptTail(lastActivity, branch, interrupted, midTurn, lastRecord == ExitRecord, said)
            : lastRecord == ExitRecord ? Empty with { CleanExit = true } : Empty;
    }

    private static JsonElement? message(JsonElement root)
        => root.TryGetProperty("message", out var value) && value.ValueKind == JsonValueKind.Object
            ? value.TryGetProperty("content", out var content) ? content : null
            : null;

    private static bool hasBlock(JsonElement? content, string type)
    {
        if (content is not { ValueKind: JsonValueKind.Array } blocks) return false;

        foreach (var block in blocks.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object && text(block, "type") == type) return true;
        }

        return false;
    }

    /// <summary>An assistant record's last text block, its first non-blank line, cut to <see cref="SaidLength"/>; null with no text.</summary>
    private static string? lastText(JsonElement? content)
    {
        string? last = null;
        if (content is { ValueKind: JsonValueKind.String } plain) last = plain.GetString();
        else if (content is { ValueKind: JsonValueKind.Array } blocks)
        {
            foreach (var block in blocks.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object && text(block, "type") == "text" && text(block, "text") is { Length: > 0 } words) last = words;
            }
        }

        var line = last?.Split('\n').Select(x => PlainText(x).Trim()).FirstOrDefault(x => x.Length > 0);
        return line is null ? null : line.Length <= SaidLength ? line : line[..(SaidLength - 1)] + "…";
    }

    /// <summary>
    /// A line of the agent's markdown as plain text (critterstack#74): a link keeps its text, code loses its backticks, emphasis its
    /// marks, a heading or a list item its leading marker. An identifier's underscores are left alone.
    /// </summary>
    public static string PlainText(string line)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(line, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
        text = text.Replace("`", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(\*\*|__)(.+?)\1", "$2");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])", "$1");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"^\s{0,3}(#{1,6}\s+|[-*+]\s+|>\s?)", "");
        return text;
    }

    private static bool carriesInterrupt(JsonElement? content)
    {
        if (content is not { } value) return false;

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString()?.Contains(InterruptMarker, StringComparison.Ordinal) == true;
        }

        if (value.ValueKind != JsonValueKind.Array) return false;

        foreach (var block in value.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            if (text(block, "text")?.Contains(InterruptMarker, StringComparison.Ordinal) == true) return true;
        }

        return false;
    }

    private static string? text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>What a session last said and when (critterstack#66): the agent's last line of text from its transcript tail. Memory only.</summary>
public sealed record SessionLine(string Text, DateTimeOffset At);
