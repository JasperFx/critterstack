namespace Stoat.Coordination.NuGet;

/// <summary>
/// Just enough NuGet version semantics for the feed watcher: up to four numeric parts plus a
/// prerelease tag, ordered SemVer-style (a prerelease sorts below its release, and prerelease
/// identifiers follow SemVer 2 precedence — stoat#152). Deliberately not a full SemVer 2
/// implementation — the watcher compares versions and classifies bump tiers, it doesn't validate
/// anyone's versioning scheme.
/// </summary>
public sealed record PackageVersion(
    string Text, int Major, int Minor, int Patch, int Revision, string? Prerelease)
    : IComparable<PackageVersion>
{
    public static PackageVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var value = text.Trim();

        // Build metadata never participates in ordering.
        var plus = value.IndexOf('+');
        if (plus >= 0) value = value[..plus];

        string? prerelease = null;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = value[(dash + 1)..];
            value = value[..dash];
            if (prerelease.Length == 0) return null;
        }

        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4) return null;

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out numbers[i]) || numbers[i] < 0) return null;
        }

        return new PackageVersion(text.Trim(), numbers[0], numbers[1], numbers[2], numbers[3], prerelease);
    }

    public int CompareTo(PackageVersion? other)
    {
        if (other is null) return 1;

        var byNumbers = Major.CompareTo(other.Major);
        if (byNumbers == 0) byNumbers = Minor.CompareTo(other.Minor);
        if (byNumbers == 0) byNumbers = Patch.CompareTo(other.Patch);
        if (byNumbers == 0) byNumbers = Revision.CompareTo(other.Revision);
        if (byNumbers != 0) return byNumbers;

        // Same numbers: a release outranks any prerelease; two prereleases compare by
        // SemVer 2 precedence, identifier by identifier.
        return (Prerelease, other.Prerelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            var (mine, theirs) => ComparePrerelease(mine, theirs)
        };
    }

    /// <summary>
    /// SemVer 2 §11.4 prerelease precedence (stoat#152): dot-separated identifiers compared left
    /// to right, numerically when both are all digits (so <c>local.10</c> outranks
    /// <c>local.9</c>), a numeric identifier always below an alphanumeric one, and when every
    /// shared identifier is equal the shorter list is the lower (<c>alpha</c> &lt; <c>alpha.1</c>).
    /// </summary>
    public static int ComparePrerelease(string mine, string theirs)
    {
        var left = mine.Split('.');
        var right = theirs.Split('.');
        var shared = Math.Min(left.Length, right.Length);

        for (var i = 0; i < shared; i++)
        {
            var byIdentifier = compareIdentifier(left[i], right[i]);
            if (byIdentifier != 0) return byIdentifier;
        }

        return left.Length.CompareTo(right.Length);
    }

    private static int compareIdentifier(string left, string right)
    {
        var leftNumeric = isNumeric(left);
        var rightNumeric = isNumeric(right);

        if (leftNumeric && rightNumeric)
        {
            // Identifiers can exceed int (a build counter, a timestamp), so compare as
            // big integers rather than overflowing.
            return System.Numerics.BigInteger.Parse(left).CompareTo(System.Numerics.BigInteger.Parse(right));
        }

        if (leftNumeric) return -1;
        if (rightNumeric) return 1;

        return string.CompareOrdinal(left, right);
    }

    private static bool isNumeric(string identifier)
    {
        if (identifier.Length == 0) return false;
        foreach (var c in identifier)
        {
            if (c is < '0' or > '9') return false;
        }

        return true;
    }

    /// <summary>
    /// Does moving from <paramref name="baseline"/> to this version match the declared bump
    /// tier? Strict on purpose: a major release does NOT satisfy a declared fix bump — the
    /// plan said what was supposed to happen, and anything else is a mismatch to report,
    /// never silently reconciled (docs/agent-coordination-design.md).
    /// </summary>
    public bool SatisfiesBumpFrom(PackageVersion baseline, BumpKind bump) => bump switch
    {
        BumpKind.Fix => Major == baseline.Major && Minor == baseline.Minor && CompareTo(baseline) > 0,
        BumpKind.Minor => Major == baseline.Major && Minor > baseline.Minor,
        BumpKind.Major => Major > baseline.Major,
        _ => false
    };

    public override string ToString() => Text;
}
