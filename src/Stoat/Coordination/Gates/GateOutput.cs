using System.Text;
using System.Text.RegularExpressions;

namespace Stoat.Coordination.Gates;

/// <summary>
/// The last lines a <c>critterstack gate exec</c> command printed (stoat#121), kept so a failure says why:
/// <c>http exited 1 after 7s: error NETSDK1005 …</c> rather than a bare <c>exited 1</c>.
/// </summary>
/// <remarks>
/// <para>
/// Both streams, not only standard error: MSBuild writes its errors to standard output, so a build that
/// failed before any test ran (the motivating case) leaves nothing on standard error at all. Lines are
/// collected per stream and joined only whole, so two streams never splice into one line.
/// </para>
/// <para>
/// ⚠️ <b>A tail is description, never evidence.</b> Nothing derives a status from it; the exit code
/// decides, exactly as before.
/// </para>
/// </remarks>
public sealed class GateOutput
{
    /// <summary>The most a finish carries, in characters. The server bounds it again: the wire is not trusted.</summary>
    public const int TailLimit = 1024;

    private const int keptLines = 200;

    private readonly Lock _lock = new();
    private readonly Queue<string> _lines = new();
    private readonly StringBuilder[] _partial = [new(), new()];

    /// <summary>Text one stream (0 = standard output, 1 = standard error) printed.</summary>
    public void Append(int stream, ReadOnlySpan<char> text)
    {
        lock (_lock)
        {
            var partial = _partial[stream];
            foreach (var c in text)
            {
                if (c == '\n')
                {
                    keep(partial.ToString());
                    partial.Clear();
                }
                else if (partial.Length < 8 * TailLimit)
                {
                    partial.Append(c);
                }
            }
        }
    }

    /// <summary>The last lines both streams printed, within <see cref="TailLimit"/>, or null when there were none.</summary>
    public string? Tail()
    {
        lock (_lock)
        {
            foreach (var partial in _partial)
            {
                if (partial.Length == 0) continue;
                keep(partial.ToString());
                partial.Clear();
            }

            return Bound(string.Join('\n', _lines));
        }
    }

    private void keep(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > keptLines) _lines.Dequeue();
    }

    private static readonly Regex ansi = new(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);

    /// <summary>
    /// The last lines of <paramref name="text"/> that fit in <see cref="TailLimit"/>: colour codes gone, a
    /// carriage-return progress line reduced to what it last said, blank lines dropped. Null when nothing is left.
    /// </summary>
    public static string? Bound(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var lines = ansi.Replace(text, "")
            .Split('\n')
            .Select(x => x.TrimEnd('\r'))
            .Select(x => x.Contains('\r') ? x[(x.LastIndexOf('\r') + 1)..] : x)
            .Select(x => x.TrimEnd())
            .Where(x => x.Length > 0)
            .ToList();
        if (lines.Count == 0) return null;

        var kept = new List<string>();
        var length = 0;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (kept.Count == 0 && line.Length > TailLimit) return line[^TailLimit..];
            if (length + line.Length + (kept.Count > 0 ? 1 : 0) > TailLimit) break;

            length += line.Length + (kept.Count > 0 ? 1 : 0);
            kept.Insert(0, line);
        }

        return string.Join('\n', kept);
    }

    /// <summary>
    /// The one line of a tail that says why: the last compiler or MSBuild error when there is one (the
    /// build summary repeats them, and the last is the one nearest the exit), else the last line printed.
    /// </summary>
    public static string? Reason(string? tail)
    {
        if (string.IsNullOrWhiteSpace(tail)) return null;

        var lines = tail.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        var error = lines.LastOrDefault(x => x.Contains(": error ", StringComparison.Ordinal) || x.StartsWith("error ", StringComparison.Ordinal));
        var line = error ?? lines.LastOrDefault();
        return line is null ? null : line.Length <= 200 ? line : line[..199] + "…";
    }

    // A compiler, MSBuild, NuGet or SDK error by its code. MSB4181 ("the task returned false") and MSB3073 ("the command exited
    // with code N") are left out: they are how MSBuild and an Exec task wrap whatever failed inside them, failing tests included.
    private static readonly Regex buildError = new(@"\berror\s+(?!MSB4181\b|MSB3073\b)(CS|FS|BC|MSB|NU|NETSDK)\d{3,5}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether a tail says the build failed (stoat#269): a line carrying a compiler, MSBuild, NuGet or SDK error code (<c>error
    /// CS0103</c>, <c>error NU1101</c>, <c>error NETSDK1005</c>, <c>error MSB1009</c>). Description only, like the tail itself.
    /// </summary>
    public static bool BuildError(string? tail)
        => !string.IsNullOrWhiteSpace(tail) && tail.Split('\n').Any(x => buildError.IsMatch(x));

    // dotnet test (VSTest) "Failed!  - Failed: 3, Passed: 120", Microsoft.Testing.Platform "Test run summary: Failed!" then
    // "  failed: 3", xUnit's console "Failed: 3". A count of zero is a summary of a run where nothing failed.
    private static readonly Regex testsFailedBanner = new(@"(^|\s)Failed!|Test run summary:\s*Failed", RegexOptions.Compiled);
    private static readonly Regex failedCount = new(@"(?i)(^|[\s,(-])failed:\s*(\d+)", RegexOptions.Compiled);

    /// <summary>
    /// Whether a tail ends on a test summary that says tests failed (stoat#269): the one way a suite reporting to no Bobcat monitor
    /// says its failure was tests, not the build. <paramref name="count"/> is the summary's count when it gives one.
    /// </summary>
    public static bool TestsFailed(string? tail, out int? count)
    {
        count = null;
        if (string.IsNullOrWhiteSpace(tail)) return false;

        var counts = failedCount.Matches(tail).Select(x => int.Parse(x.Groups[2].Value)).ToList();
        if (counts.Count > 0) count = counts[^1] > 0 ? counts[^1] : null;
        return testsFailedBanner.IsMatch(tail) || count is > 0;
    }

    /// <summary><c>7s</c>, <c>1m 32s</c>, <c>1h 4m</c>.</summary>
    public static string Duration(TimeSpan took)
        => took.TotalSeconds < 60 ? $"{Math.Max(0, (int)Math.Round(took.TotalSeconds))}s"
            : took.TotalHours < 1 ? $"{(int)took.TotalMinutes}m {took.Seconds}s"
            : $"{(int)took.TotalHours}h {took.Minutes}m";
}
