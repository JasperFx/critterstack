using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using Wolverine.Http;

namespace Stoat.Coordination.EventModel;

/// <summary>One producer's half of the Event Model, as the page lists it.</summary>
/// <param name="Slices">How many slices this half carries on its own (Bobcat.Ui's per-source count, bobcat#878).</param>
/// <param name="Merged">It names the model the canvas serves, so the bare <c>GET /api/event-model</c> folds it in.</param>
/// <param name="Stale">Why it looks stale, or null: not pushed for a week while another half of the same model was, or
/// pushed from another repository or checkout than the newest half.</param>
/// <param name="Root">The checkout the producer pushed from, when it said.</param>
/// <param name="Repository">That checkout's <c>owner/name</c>, as the producer said or as resolved from its root.</param>
/// <param name="Branch">The branch it pushed from, when it said.</param>
public record EventModelHalf(string Source, string Model, DateTimeOffset PublishedAt, int Slices, bool Merged, string? Stale,
    string? Root = null, string? Repository = null, string? Branch = null);

/// <summary>
/// critterstack's layer over the composed console's Event Model store: every producer's half, which model it names,
/// when it was pushed and from where, and whether it looks stale. The store and the push are Bobcat.Ui's
/// (<c>PUT /api/event-model[/{source}]</c>, which records the push time and the <c>root</c> / <c>repository</c> /
/// <c>branch</c> a producer sends); this only reads <see cref="EventModelStore.Models"/> and judges.
/// </summary>
/// <remarks>
/// ⚠️ Stale is a FLAG, never a drop (<c>a_stale_half_is_flagged_and_still_merged</c>). Halves keep different rhythms: a
/// spec half is pushed on every run, the host's export when someone runs it, perhaps weekly, and is still the most
/// authoritative half there is. Taking a half out is a person's call, through Bobcat.Ui's own
/// <c>DELETE /api/event-model/{source}?name={model}</c>; its producer's next push brings it back.
/// </remarks>
public static class EventModelHalves
{
    /// <summary>The setting that moves the age rule, in days.</summary>
    public const string StaleAfterSetting = "Stoat:EventModelStaleAfterDays";

    /// <summary>How far behind a sibling half a half may fall before it is flagged: a week.</summary>
    public static readonly TimeSpan DefaultStaleAfter = TimeSpan.FromDays(7);

    /// <summary>Every half the console holds, newest first.</summary>
    [WolverineGet("/api/event-model/halves")]
    public static IReadOnlyList<EventModelHalf> Get([NotBody] EventModelStore store, [NotBody] IRepositoryIdentity identity,
        [NotBody] IConfiguration configuration)
        => For(store.Models(), store.Name,
            configuration.GetValue<double?>(StaleAfterSetting) is { } days ? TimeSpan.FromDays(days) : DefaultStaleAfter,
            identity.SlugFor);

    /// <summary>
    /// The halves of <paramref name="models"/>, judged against the newest half of each: older than
    /// <paramref name="staleAfter"/> behind it, or pushed from another repository or checkout. Only halves of the model
    /// the bare read serves (<paramref name="current"/>) are merged, and only those are judged.
    /// </summary>
    public static IReadOnlyList<EventModelHalf> For(IReadOnlyList<EventModelSummary> models, string? current, TimeSpan staleAfter,
        Func<string, string?>? repositoryOf = null)
    {
        var halves = new List<EventModelHalf>();

        foreach (var model in models)
        {
            var merged = string.Equals(model.Name, current, StringComparison.Ordinal);
            var sources = model.Sources.OrderByDescending(x => x.PushedAt).ToList();
            var newest = sources.FirstOrDefault();
            var newestFrom = newest is null ? null : originOf(newest, repositoryOf);

            foreach (var source in sources)
            {
                var from = originOf(source, repositoryOf);
                var behind = newest is null ? TimeSpan.Zero : newest.PushedAt - source.PushedAt;

                var reasons = new List<string>();
                if (merged && behind > staleAfter) reasons.Add($"last pushed {wholeDays(behind)} before the newest half of {model.Name}");
                if (merged && !ReferenceEquals(source, newest) && elsewhere(from, newestFrom) is { } where) reasons.Add(where);

                halves.Add(new EventModelHalf(source.Source, model.Name, source.PushedAt, source.Slices, merged,
                    reasons.Count == 0 ? null : string.Join(", and ", reasons),
                    from?.Root, from?.Repository, from?.Branch));
            }
        }

        return halves.OrderByDescending(x => x.PublishedAt).ToList();
    }

    private record Origin(string? Root, string? Repository, string? Branch);

    // The repository a root names when the producer sent only the root.
    private static Origin? originOf(EventModelSourceSummary source, Func<string, string?>? repositoryOf)
    {
        var root = source.Root?.TrimEnd('/', '\\');
        var repository = source.Repository ?? (root is null || repositoryOf is null ? null : repositoryOf(root));
        return root is null && repository is null && source.Branch is null ? null : new Origin(root, repository, source.Branch);
    }

    /// <summary>
    /// Why a half looks pushed from somewhere the model's newest half was not: another repository, or another checkout
    /// of the same one. Each side is judged only on what both pushes said, so a half that names no provenance, or a
    /// model whose newest half names none, is never judged by it.
    /// </summary>
    private static string? elsewhere(Origin? half, Origin? newest)
    {
        if (half is null || newest is null) return null;

        if (half.Repository is { } repository && newest.Repository is { } newestRepository
            && !string.Equals(repository, newestRepository, StringComparison.OrdinalIgnoreCase))
        {
            return $"pushed from {repository}, not {newestRepository} like the newest half";
        }

        return half.Root is { } root && newest.Root is { } newestRoot && !string.Equals(root, newestRoot, StringComparison.Ordinal)
            ? $"pushed from the checkout at {root}, not {newestRoot} like the newest half"
            : null;
    }

    private static string wholeDays(TimeSpan span)
        => span.TotalDays >= 2 ? $"{(int)span.TotalDays} days" : $"{(int)span.TotalHours} hours";
}
