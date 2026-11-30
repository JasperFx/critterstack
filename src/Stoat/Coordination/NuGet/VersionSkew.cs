namespace Stoat.Coordination.NuGet;

/// <summary>A consume node as the diamond reads it: whose pin, of what, at which version (its observed pin).</summary>
public record SkewConsume(string Key, string Repository, string Package, string? Pinned);

/// <summary>A publish node as the diamond reads it: the repository that releases the package, and the release's version when it is known.</summary>
/// <param name="Version">What it shipped, else the version the plan declares, else null: the release is named by its node.</param>
public record SkewPublish(string NodeId, string Package, string Repository, string? Version);

/// <summary>
/// A version diamond in one plan (stoat#231), pure. Repository R takes package Q, Q's own repository pins package P at b, and R pins P at a below b:
/// NuGet lifts P to b under R's projects that reference Q, and whatever R built against a (a source generator, on nov-5-releases) is left behind.
/// A warning on R's pin of P, never a status change. Read from the plan's own consume pins and the repository each publish belongs to, so a pin the
/// plan does not model is not seen; a <c>-local.N</c> pin on either side is the package train's to move (stoat#220), so it is left out.
/// </summary>
public static class VersionSkew
{
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> For(IReadOnlyList<SkewConsume> consumes, IReadOnlyList<SkewPublish> publishes)
    {
        var warnings = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        static bool same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static PackageVersion? real(string? pinned) => LocalPacks.IsLocal(pinned) ? null : PackageVersion.TryParse(pinned);

        foreach (var release in publishes)
        {
            // What the release's own repository pins: the floor it puts under every repository that takes it.
            foreach (var needs in consumes.Where(x => same(x.Repository, release.Repository)))
            {
                if (real(needs.Pinned) is not { } floor) continue;

                var takers = consumes.Where(x => same(x.Package, release.Package) && !same(x.Repository, release.Repository))
                    .Select(x => x.Repository).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach (var taker in takers)
                {
                    foreach (var low in consumes.Where(x => same(x.Repository, taker) && same(x.Package, needs.Package)))
                    {
                        if (real(low.Pinned) is not { } pinned || pinned.CompareTo(floor) >= 0) continue;

                        var name = release.Version is { } version ? $"{release.Package} {version}" : $"{release.Package}'s release ('{release.NodeId}')";
                        var warning = $"{name} needs {needs.Package} ≥ {floor}; {low.Repository} pins {pinned}";
                        var list = warnings.TryGetValue(low.Key, out var found) ? found : warnings[low.Key] = [];
                        if (!list.Contains(warning)) list.Add(warning);
                    }
                }
            }
        }

        return warnings.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value, StringComparer.Ordinal);
    }
}
