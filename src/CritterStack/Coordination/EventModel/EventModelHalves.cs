using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using Wolverine.Http;

namespace CritterStack.Coordination.EventModel;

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

/// <summary>One model the console holds, as the Event Model page's picker lists it (critterstack#58).</summary>
/// <param name="Name">The model's stored name. critterstack's own is still <c>critterstack</c> (an identity a store keys on); the page shows it as critterstack.</param>
/// <param name="Slices">The merged model's slice count.</param>
/// <param name="Halves">How many producers' halves it is merged from.</param>
/// <param name="LastPushedAt">The newest push of any of its halves.</param>
/// <param name="Repositories">The repositories its halves were pushed from, when they said.</param>
/// <param name="Current">It is the model the bare <c>GET /api/event-model</c> serves: the one pushed last.</param>
/// <param name="Stale">How many of its halves are flagged stale.</param>
public record EventModelChoice(string Name, int Slices, int Halves, DateTimeOffset LastPushedAt, IReadOnlyList<string> Repositories,
    bool Current, int Stale);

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
    public const string StaleAfterSetting = "CritterStack:EventModelStaleAfterDays";

    /// <summary>How far behind a sibling half a half may fall before it is flagged: a week.</summary>
    public static readonly TimeSpan DefaultStaleAfter = TimeSpan.FromDays(7);

    /// <summary>Every half the console holds, newest first.</summary>
    [WolverineGet("/api/event-model/halves")]
    public static IReadOnlyList<EventModelHalf> Get(EventModelStore store, IRepositoryIdentity identity, EventModelStaleness staleness)
        => For(store.Models(), store.Name, staleness.After, identity.SlugFor, RootIsHere);

    /// <summary>Every model the console holds, for the page's picker (critterstack#58): newest push first.</summary>
    [WolverineGet("/api/event-model/models")]
    public static IReadOnlyList<EventModelChoice> GetModels(EventModelStore store, IRepositoryIdentity identity, EventModelStaleness staleness)
        => Choices(store.Models(), store.Name, For(store.Models(), store.Name, staleness.After, identity.SlugFor, RootIsHere));

    /// <summary>The models, each with its slices, its halves, its newest push, where its halves came from and how many are stale.</summary>
    public static IReadOnlyList<EventModelChoice> Choices(IReadOnlyList<EventModelSummary> models, string? current, IReadOnlyList<EventModelHalf> halves)
        => models.Select(model =>
            {
                var own = halves.Where(x => x.Model == model.Name).ToList();
                return new EventModelChoice(model.Name, model.Slices, model.Sources.Count,
                    model.Sources.Count == 0 ? DateTimeOffset.MinValue : model.Sources.Max(x => x.PushedAt),
                    own.Select(x => x.Repository).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                    string.Equals(model.Name, current, StringComparison.Ordinal), own.Count(x => x.Stale is not null));
            })
            .OrderByDescending(x => x.LastPushedAt)
            .ToList();

    /// <summary>
    /// Whether a half's checkout is still on this machine. Only a rooted path is asked: a half pushed from another machine names
    /// a path this one cannot judge, and a root that is not rooted is no path at all.
    /// </summary>
    public static bool RootIsHere(string root) => !Path.IsPathRooted(root) || Directory.Exists(root);

    /// <summary>
    /// The halves of <paramref name="models"/>, each judged against the newest half of its own model: older than
    /// <paramref name="staleAfter"/> behind it, pushed from another repository or checkout, or (with <paramref name="rootIsHere"/>)
    /// pushed from a checkout no longer on this machine (critterstack#58: a temp folder, a deleted worktree). Only halves of the
    /// model the bare read serves (<paramref name="current"/>) are <c>Merged</c>; every model is judged, since the page shows any.
    /// </summary>
    public static IReadOnlyList<EventModelHalf> For(IReadOnlyList<EventModelSummary> models, string? current, TimeSpan staleAfter,
        Func<string, string?>? repositoryOf = null, Func<string, bool>? rootIsHere = null)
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
                if (behind > staleAfter) reasons.Add($"last pushed {wholeDays(behind)} before the newest half of {model.Name}");
                if (!ReferenceEquals(source, newest) && elsewhere(from, newestFrom) is { } where) reasons.Add(where);
                if (from?.Root is { } root && rootIsHere is not null && !rootIsHere(root)) reasons.Add($"pushed from {root}, which is no longer on this machine");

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

        return half.Root is { } root && newest.Root is { } newestRoot && !SameRoot(root, newestRoot)
            ? $"pushed from the checkout at {root}, not {newestRoot} like the newest half"
            : null;
    }

    /// <summary>
    /// Whether two pushes' roots name one checkout (critterstack#87). Two Windows paths are compared as Windows compares them:
    /// ignoring case and taking <c>/</c> for <c>\</c>, since <c>C:\…</c> and <c>c:\…</c> are one folder and which spelling a producer
    /// sends depends on what started it (PowerShell or an editor), not on the checkout. Any other root keeps the exact comparison,
    /// because POSIX paths are case-sensitive: <c>/code/Shop</c> and <c>/code/shop</c> are two checkouts. The server cannot ask the
    /// producer's file system, so the path's own form decides: a drive letter or a <c>\\</c> share is a Windows path.
    /// </summary>
    public static bool SameRoot(string root, string other)
        => IsWindowsPath(root) && IsWindowsPath(other)
            ? string.Equals(root.Replace('/', '\\'), other.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)
            : string.Equals(root, other, StringComparison.Ordinal);

    /// <summary>A drive-letter path (<c>C:\…</c>, <c>c:/…</c>) or a UNC share (<c>\\server\share\…</c>).</summary>
    public static bool IsWindowsPath(string path)
        => (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0])) || path.StartsWith(@"\\", StringComparison.Ordinal);

    private static string wholeDays(TimeSpan span)
        => span.TotalDays >= 2 ? $"{(int)span.TotalDays} days" : $"{(int)span.TotalHours} hours";
}

/// <summary>
/// How far behind its model's newest half a half reads stale (<see cref="EventModelHalves.StaleAfterSetting"/>, default
/// <see cref="EventModelHalves.DefaultStaleAfter"/>): read from configuration once at start-up and registered as a singleton
/// (critterstack#89), where the halves routes re-read <c>IConfiguration</c> on every request before.
/// </summary>
public record EventModelStaleness(TimeSpan After)
{
    public static EventModelStaleness Default { get; } = new(EventModelHalves.DefaultStaleAfter);

    public static EventModelStaleness From(IConfiguration configuration)
        => configuration.GetValue<double?>(EventModelHalves.StaleAfterSetting) is { } days ? new(TimeSpan.FromDays(days)) : Default;
}
