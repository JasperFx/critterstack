using System.Globalization;
using System.Text.RegularExpressions;

namespace Stoat.Coordination.Runner;

/// <summary>An agent stopped by its account's usage limit (stoat#144): what the tool said, and when the limit resets, if it said.</summary>
public record UsageLimit(string Message, DateTimeOffset? ResetsAt);

/// <summary>
/// A launched agent stopped by its usage limit, recognised (stoat#144). On 2026-10-16 the bobcat-1-0 runner's agents hit Claude's
/// limit together; five became "questions" for a person (their closing words were the limit message) and one hung alive with
/// the limit as its last turn, read as "its agent is fixing it". A limit is not a failure, not a question and not a stall: it
/// is time. So the runner records it, pauses new launches until the reset, and resumes each limited agent in its own session
/// then, spending no attempt. Pure: the text in, the limit out.
/// </summary>
/// <remarks>
/// ⚠️ Recognised only in the forms the tools print, never guessed: Claude Code's "You've hit your session limit · resets 4pm
/// (America/Chicago)" (and its older "usage limit reached|&lt;epoch&gt;"), an API 429 <c>rate_limit_error</c>, and the codex and
/// gemini equivalents ("You've hit your usage limit … try again in 1h 5m", "Quota exceeded … retry in 34s",
/// <c>RESOURCE_EXHAUSTED</c>). A reset it cannot read waits <see cref="DefaultWait"/> and tries again.
/// </remarks>
public static partial class UsageLimits
{
    /// <summary>After the reset, before a resume: the quota is not always back on the minute.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait when the limit named no reset.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(30);

    /// <summary>The usage limit in what an agent printed or ended with, or null when there is none.</summary>
    /// <param name="now">When it was seen: a reset said as a time of day is the next one after this.</param>
    public static UsageLimit? Find(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var said = LimitRegex().Match(text);
        if (!said.Success) return null;

        var line = text[..said.Index].LastIndexOf('\n') is var start and >= 0 ? start + 1 : 0;
        var end = text.IndexOf('\n', said.Index) is var stop and >= 0 ? stop : text.Length;
        var message = text[line..end].Trim();
        if (message.Length > 300) message = message[..299] + "…";

        return new UsageLimit(message, resetOf(text[line..], now));
    }

    /// <summary>When to resume an agent stopped on <paramref name="limit"/>: its reset plus <see cref="Margin"/>, or, with none
    /// said, <see cref="DefaultWait"/> from when it was seen.</summary>
    public static DateTimeOffset ResumeAt(UsageLimit limit, DateTimeOffset seenAt) => (limit.ResetsAt ?? seenAt + DefaultWait) + Margin;

    /// <summary>The nodes whose limit has reset by <paramref name="now"/>, earliest first.</summary>
    public static IReadOnlyList<string> Due(IReadOnlyDictionary<string, DateTimeOffset> resumeAt, DateTimeOffset now)
        => resumeAt.Where(x => x.Value <= now).OrderBy(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).ToList();

    /// <summary>"16:00 CDT" in the box's own zone: what the runner bar and the callout say.</summary>
    public static string Describe(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return $"{local:HH:mm} {(TimeZoneInfo.Local.IsDaylightSavingTime(local) ? TimeZoneInfo.Local.DaylightName : TimeZoneInfo.Local.StandardName)}";
    }

    /// <summary>What a limited agent is told when it is resumed at the reset (stoat#144).</summary>
    public const string ContinuePrompt =
        """
        You were stopped by the account's usage limit, which has now reset. Nothing about your task has changed: continue exactly
        where you stopped, in this same worktree and on this same branch, under the same claim. Re-read what you were doing (git
        status, git log, your last steps) before going on, and finish the work as your original instructions said.
        """;

    private static DateTimeOffset? resetOf(string text, DateTimeOffset now)
    {
        if (EpochRegex().Match(text) is { Success: true } epoch && long.TryParse(epoch.Groups["epoch"].Value, out var seconds))
            return DateTimeOffset.FromUnixTimeSeconds(seconds);

        if (ClockRegex().Match(text) is { Success: true } clock)
        {
            var hour = int.Parse(clock.Groups["h"].Value, CultureInfo.InvariantCulture) % 12;
            if (clock.Groups["ap"].Value.Equals("pm", StringComparison.OrdinalIgnoreCase)) hour += 12;
            var minute = clock.Groups["m"].Success ? int.Parse(clock.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            var zone = clock.Groups["tz"].Success && TimeZoneInfo.TryFindSystemTimeZoneById(clock.Groups["tz"].Value.Trim(), out var named)
                ? named
                : TimeZoneInfo.Local;

            var there = TimeZoneInfo.ConvertTime(now, zone);
            var candidate = new DateTime(there.Year, there.Month, there.Day, hour, minute, 0, DateTimeKind.Unspecified);
            if (candidate <= there.DateTime) candidate = candidate.AddDays(1);
            return new DateTimeOffset(candidate, zone.GetUtcOffset(candidate));
        }

        if (DurationRegex().Match(text) is { Success: true } wait)
        {
            var total = TimeSpan.Zero;
            foreach (Match part in PartRegex().Matches(wait.Groups["dur"].Value))
            {
                var amount = double.Parse(part.Groups["n"].Value, CultureInfo.InvariantCulture);
                total += part.Groups["u"].Value.ToLowerInvariant()[0] switch
                {
                    'h' => TimeSpan.FromHours(amount),
                    'm' => TimeSpan.FromMinutes(amount),
                    _ => TimeSpan.FromSeconds(amount)
                };
            }

            return total > TimeSpan.Zero ? now + total : null;
        }

        return null;
    }

    [GeneratedRegex(@"you'?ve hit your (?:\w+[- ])*?limit|usage limit reached|(?:5-hour|weekly|session|daily) limit reached|rate_limit_error|""type""\s*:\s*""rate_limit""|quota exceeded|RESOURCE_EXHAUSTED|rate limit reached", RegexOptions.IgnoreCase)]
    private static partial Regex LimitRegex();

    [GeneratedRegex(@"limit reached\|(?<epoch>\d{10})", RegexOptions.IgnoreCase)]
    private static partial Regex EpochRegex();

    [GeneratedRegex(@"resets?\s+(?:at\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>am|pm)(?:\s*\((?<tz>[^)]+)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex ClockRegex();

    [GeneratedRegex(@"(?:try again|retry)\s+(?:in|after)\s+(?<dur>(?:\d+(?:\.\d+)?\s*(?:hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\b[\s,]*(?:and\s+)?)+)", RegexOptions.IgnoreCase)]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"(?<n>\d+(?:\.\d+)?)\s*(?<u>hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartRegex();
}
