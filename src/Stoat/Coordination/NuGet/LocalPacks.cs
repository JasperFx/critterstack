namespace Stoat.Coordination.NuGet;

/// <summary>
/// The version arithmetic of a local pack (stoat#217, #220), pure. A local pack is <c>{base}-local.N</c>: the release it stands
/// in for, and a counter one past the highest already on the feed for that base. A fresh N every pack is also what keeps a
/// stale copy in <c>~/.nuget/packages</c> out of every restore: a version the cache has never seen cannot be served from it.
/// </summary>
public static class LocalPacks
{
    public const string Label = "local";

    /// <summary>
    /// The release a publish node is for: its exact version, or its bump over the baseline the feed watcher captured. Null when
    /// neither says (no baseline yet, or a first publish with only a bump, which names no number).
    /// </summary>
    public static PackageVersion? BaseOf(PlanNode node, string? baseline)
    {
        if (node.Version is not null) return PackageVersion.TryParse(node.Version) is { } exact ? Core(exact) : null;
        if (node.Bump is not { } bump || string.IsNullOrEmpty(baseline) || PackageVersion.TryParse(baseline) is not { } from) return null;

        return bump switch
        {
            BumpKind.Major => release(from.Major + 1, 0, 0),
            BumpKind.Minor => release(from.Major, from.Minor + 1, 0),
            // A fix over a prerelease is that release itself: 2.4.0-rc.1 is followed by 2.4.0.
            BumpKind.Fix => from.Prerelease is not null ? Core(from) : release(from.Major, from.Minor, from.Patch + 1),
            _ => null
        };
    }

    /// <summary>The release part of a version, with no prerelease: <c>3.0.0-local.4</c> → <c>3.0.0</c>.</summary>
    public static PackageVersion Core(PackageVersion version)
        => version.Prerelease is null ? version
            : PackageVersion.TryParse(version.Revision > 0
                ? $"{version.Major}.{version.Minor}.{version.Patch}.{version.Revision}"
                : $"{version.Major}.{version.Minor}.{version.Patch}")!;

    /// <summary>Same release, whatever the prerelease.</summary>
    public static bool SameRelease(PackageVersion a, PackageVersion b)
        => a.Major == b.Major && a.Minor == b.Minor && a.Patch == b.Patch && a.Revision == b.Revision;

    /// <summary>The next local pack of <paramref name="release"/>: one past the highest <c>-local.N</c> of it on the feed.</summary>
    public static string Next(PackageVersion release, IEnumerable<PackageVersion> onFeed)
    {
        var highest = onFeed.Where(x => SameRelease(x, release)).Select(CounterOf).DefaultIfEmpty(0).Max();
        return $"{Core(release)}-{Label}.{highest + 1}";
    }

    /// <summary>A local pack's counter: 4 for <c>-local.4</c>, 0 for anything else.</summary>
    public static long CounterOf(PackageVersion version)
        => version.Prerelease?.Split('.') is [Label, var n] && long.TryParse(n, out var counter) ? counter : 0;

    /// <summary>A version a local pack wrote (stoat#219): the one thing a pushed manifest must never carry.</summary>
    public static bool IsLocal(string? version)
        => PackageVersion.TryParse(version)?.Prerelease is { } prerelease
           && (prerelease == Label || prerelease.StartsWith(Label + ".", StringComparison.Ordinal));

    private static PackageVersion release(int major, int minor, int patch) => PackageVersion.TryParse($"{major}.{minor}.{patch}")!;
}

/// <summary>A publish node on a folder feed, as the runner packs it (stoat#217).</summary>
/// <param name="Release">The release it stands in for, e.g. <c>3.0.0</c>; null when nothing names one yet (<see cref="Why"/> says).</param>
/// <param name="Next">The version the next pack writes: <c>{Release}-local.N</c>, one past the feed's highest.</param>
/// <param name="Repository">The checkout that packs it: the node's own <c>repo:</c>, else the one registered repository that publishes the package.</param>
/// <param name="Recipe">That repository's recorded way of packing, with <c>{version}</c> and <c>{feed}</c>; null when nobody has recorded one,
/// and then the runner launches an agent to work it out and record it.</param>
public record LocalPackView(string Feed, string Folder, string? Release, string? Next, string? Why,
    string? Repository, string? Recipe, string? RecipeCwd, TimeSpan? RecipeTimeout);

/// <summary>A consume node's pin as the runner edits it (stoat#218, #220).</summary>
/// <param name="Rehearsal">The rehearsal publish it takes, when it takes one: the opt-in to the replay.</param>
/// <param name="Replay"><c>local</c>, <c>due</c> or <c>replayed</c>; null for a pin no rehearsal feeds.</param>
/// <param name="Real">The version the real publish shipped, once it has.</param>
/// <param name="Checkout">Where the pin was read on this machine (stoat#219), null for a read from GitHub.</param>
/// <param name="BumpedBy">The node of the plan that moves this pin (stoat#226): the runner leaves it alone and no person is asked to bump it.</param>
public record ConsumePinView(string Package, string? Manifest, string? Branch, string? Pinned, string? Rehearsal, string? Replay, string? Real,
    string? Checkout, string? BumpedBy = null);
