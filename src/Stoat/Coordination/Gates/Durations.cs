using System.Globalization;
using System.Text.RegularExpressions;

namespace Stoat.Coordination.Gates;

/// <summary>
/// A duration as a plan author writes one (stoat#154): <c>20m</c>, <c>90s</c>, <c>1h30m</c>, or the
/// <c>hh:mm:ss</c> form (<c>00:20:00</c>). What a gate step's <c>timeout:</c> and <c>critterstack gate exec --timeout</c> take.
/// </summary>
public static partial class Durations
{
    public const string Shape = "20m, 90s, 1h30m or 00:20:00";

    /// <summary>The duration, or null when the text is not one. Zero and negative durations parse; the caller decides.</summary>
    public static TimeSpan? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();

        if (value.Contains(':') && TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var clock)) return clock;

        var match = UnitsRegex().Match(value);
        if (!match.Success) return null;

        var total = TimeSpan.Zero;
        if (match.Groups["d"].Success) total += TimeSpan.FromDays(double.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture));
        if (match.Groups["h"].Success) total += TimeSpan.FromHours(double.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture));
        if (match.Groups["m"].Success) total += TimeSpan.FromMinutes(double.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture));
        if (match.Groups["s"].Success) total += TimeSpan.FromSeconds(double.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture));
        return total;
    }

    /// <summary>The canonical spelling, which <see cref="Parse"/> reads back to the same value: <c>20m</c>, <c>1h30m</c>, <c>45s</c>.
    /// An export writes this, so a plan that said <c>00:20:00</c> round-trips as <c>20m</c> and imports as no change.</summary>
    public static string Format(TimeSpan span)
    {
        if (span.Ticks % TimeSpan.TicksPerSecond != 0 || span < TimeSpan.Zero) return span.ToString("c", CultureInfo.InvariantCulture);
        if (span == TimeSpan.Zero) return "0s";

        var parts = new List<string>();
        if (span.Days > 0) parts.Add($"{span.Days}d");
        if (span.Hours > 0) parts.Add($"{span.Hours}h");
        if (span.Minutes > 0) parts.Add($"{span.Minutes}m");
        if (span.Seconds > 0) parts.Add($"{span.Seconds}s");
        return string.Concat(parts);
    }

    // At least one unit, each at most once, in d h m s order, optional whitespace between them.
    [GeneratedRegex(@"^(?=.)(?:(?<d>\d+(?:\.\d+)?)\s*d)?\s*(?:(?<h>\d+(?:\.\d+)?)\s*h)?\s*(?:(?<m>\d+(?:\.\d+)?)\s*m)?\s*(?:(?<s>\d+(?:\.\d+)?)\s*s)?$", RegexOptions.IgnoreCase)]
    private static partial Regex UnitsRegex();
}
