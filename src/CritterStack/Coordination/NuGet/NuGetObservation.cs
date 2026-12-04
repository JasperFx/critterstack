namespace CritterStack.Coordination.NuGet;

/// <summary>
/// What a feed last said about one package — or, when Error is set, why the watcher couldn't
/// ask (an unconfigured feed name is the wiring fault a plan must surface). Same observed-
/// never-asserted stance as <see cref="GitHub.GitHubObservation"/>.
/// </summary>
public record NuGetObservation(
    string Feed,
    string Package,
    IReadOnlyList<string> Versions,
    string? Error,
    DateTimeOffset ObservedAt)
{
    public static string KeyFor(string feed, string package) => $"{feed}/{package.ToLowerInvariant()}";

    /// <summary>Same versions and same (absence of) error — timestamp ignored.</summary>
    public bool SameAs(NuGetObservation other)
        => Error == other.Error && Versions.SequenceEqual(other.Versions);
}

/// <summary>
/// Snapshot keyed by feed + package — the read-time view of the <c>PackageFeedState</c>
/// documents, same shape and same change detection as <see cref="GitHub.GitHubStatusCache"/>.
/// </summary>
public sealed class NuGetStatusCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, NuGetObservation> _observations = new();

    public bool Upsert(NuGetObservation observation)
    {
        var key = NuGetObservation.KeyFor(observation.Feed, observation.Package);
        lock (_gate)
        {
            var changed = !_observations.TryGetValue(key, out var last)
                          || !last.SameAs(observation);
            _observations[key] = observation;
            return changed;
        }
    }

    public NuGetObservation? Find(string feed, string package)
    {
        lock (_gate) return _observations.GetValueOrDefault(NuGetObservation.KeyFor(feed, package));
    }

    /// <summary>A copy to lay asserted versions over without touching what was observed.</summary>
    public NuGetStatusCache Copy()
    {
        var copy = new NuGetStatusCache();
        lock (_gate)
        {
            foreach (var observation in _observations.Values) copy.Upsert(observation);
        }

        return copy;
    }

    public IReadOnlyList<NuGetObservation> All()
    {
        lock (_gate) return _observations.Values.ToList();
    }
}
