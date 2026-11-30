using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using JasperFx.Events.EventModeling;

namespace Stoat.Console.EventModel;

/// <summary>
/// The console's copy of the current Event Model descriptor (issue #108) — design-time truth,
/// persisted beside the run archives so it survives a restart. Deliberately not per-run state:
/// run evidence joins onto it by spec identity, so it lives on its own files rather than in any
/// <c>RunProjection</c>.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>One model, several PRODUCERS.</b> This used to be a single document with latest-push-wins,
/// and that quietly made the model unjoinable. The two halves of a model are compiled into
/// different assemblies: Wolverine's <c>event-model</c> export runs against the HOST and carries
/// slices with no <c>Specifications</c>, while a spec assembly's generated
/// <c>IEventModelDefinitionSource</c> carries the specs and is not visible to the host. Latest-wins
/// meant whichever pushed last erased the other, so <c>Specifications</c> was empty for every
/// consumer and no run outcome could ever be attributed to a slice. See CritterWatch#1212.
/// </para>
/// <para>
/// So a push names its SOURCE and replaces only that source's contribution;
/// <see cref="Read" /> merges them with <see cref="EventModelDescriptor.Merge" />, which folds
/// slices by name — exactly the join this needs.
/// </para>
/// <para>
/// ⚠️ <b>Why per-source rather than merging on push.</b> Merging into one stored document can only
/// ever ADD. A producer that renames or removes a slice would leave the old one behind forever,
/// and the model would drift further from the code with every push. Replacing one source's
/// contribution is what makes a re-push idempotent.
/// </para>
/// </remarks>
public sealed class EventModelStore
{
    /// <summary>
    /// How far behind a sibling half a half may fall before it is flagged as stale (stoat#92): not pushed for this long
    /// while another half of the same model was. A flag, never a drop.
    /// </summary>
    public static readonly TimeSpan DefaultStaleAfter = TimeSpan.FromDays(7);

    /// <summary>
    /// The wire shape both viewers agree on: camelCase members, PascalCase enum values —
    /// exactly what <c>@jasperfx/event-model-vue</c>'s hand-written TypeScript mirror types
    /// (its contract spec pins the enum members), and what JasperFx's own wire round-trip
    /// tests exercise. Reading is enum-case-insensitive, so a producer serializing camelCase
    /// enum values is normalized rather than rejected. A slice pattern this build does not name
    /// reads as underived rather than refusing the descriptor (<see cref="TolerantSlicePatternConverter"/>),
    /// so the next pattern JasperFx appends cannot blank the canvas before Stoat catches up.
    /// </summary>
    public static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new TolerantSlicePatternConverter(), new JsonStringEnumConverter(namingPolicy: null) }
    };

    /// <summary>The source name a bare <c>PUT /api/event-model</c> writes to.</summary>
    public const string DefaultSource = "default";

    private readonly string _dataPath;
    private readonly object _gate = new();
    private readonly Dictionary<string, EventModelDescriptor> _bySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _publishedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HalfProvenance> _provenance = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _staleAfter;
    private readonly Func<string, string?> _repositoryOf;
    private string? _name;

    /// <param name="repositoryOf">The <c>owner/name</c> of the checkout at a root, for a push that names its root and not its
    /// repository (stoat#126). Defaults to reading the checkout's git remote, the way a run's path is resolved (stoat#64).</param>
    public EventModelStore(string dataPath, TimeSpan? staleAfter = null, Func<string, string?>? repositoryOf = null)
    {
        Directory.CreateDirectory(dataPath);
        _dataPath = dataPath;
        _staleAfter = staleAfter ?? DefaultStaleAfter;
        _repositoryOf = repositoryOf ?? new Stoat.Console.Repositories.GitRepositoryIdentity().SlugFor;

        try
        {
            if (File.Exists(provenanceFile)
                && JsonSerializer.Deserialize<Dictionary<string, HalfProvenance>>(File.ReadAllText(provenanceFile)) is { } provenance)
            {
                foreach (var (source, where) in provenance) _provenance[source] = where;
            }
        }
        catch (JsonException)
        {
        }

        // When each half was pushed (stoat#92). Kept beside the halves, NOT as event-model*.json, or the
        // loop below would read it as a descriptor.
        try
        {
            if (File.Exists(publishedFile)
                && JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(publishedFile)) is { } published)
            {
                foreach (var (source, at) in published) _publishedAt[source] = at;
            }
        }
        catch (JsonException)
        {
        }

        // Every source on disk, plus the pre-#1212 single file read as the default source so an
        // existing console keeps serving what it served before the split.
        foreach (var file in Directory.EnumerateFiles(dataPath, "event-model*.json"))
        {
            var source = sourceOf(Path.GetFileNameWithoutExtension(file));
            try
            {
                if (JsonSerializer.Deserialize<EventModelDescriptor>(File.ReadAllText(file), Wire) is { } d)
                {
                    _bySource[source] = d;
                    // A half pushed before stoat#92 has no recorded time: its file's is the best there is.
                    if (!_publishedAt.ContainsKey(source)) _publishedAt[source] = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                    // #169 — recover the name across a restart, so the first broadcast after one is
                    // not anonymous.
                    _name ??= d.Name;
                }
            }
            catch (JsonException)
            {
                // A corrupt file must not stop the console booting. Skip it; the others still serve.
            }
        }
    }

    /// <summary>"event-model" is the legacy single document; "event-model.specs" is source "specs".</summary>
    private static string sourceOf(string fileStem)
    {
        var dot = fileStem.IndexOf('.');
        return dot < 0 ? DefaultSource : fileStem[(dot + 1)..];
    }

    private string fileFor(string source)
        => Path.Combine(_dataPath,
            source.Equals(DefaultSource, StringComparison.OrdinalIgnoreCase)
                ? "event-model.json"
                : $"event-model.{source}.json");

    /// <summary>
    /// The stored descriptor's JSON, or null when none has been published — the MERGE of every
    /// source contributing to the current model.
    /// </summary>
    /// <remarks>
    /// ⚠️ Only sources whose descriptor carries the current <see cref="Name" /> are merged. Two
    /// producers pushing DIFFERENT model names are two models, not two halves of one, and folding
    /// them would invent a model nobody wrote. The others stay on disk, so a later push of their
    /// name brings them back rather than losing them.
    /// </remarks>
    public string? Read()
    {
        lock (_gate)
        {
            if (_name is null) return null;

            var parts = _bySource.Values
                .Where(d => string.Equals(d.Name, _name, StringComparison.Ordinal))
                .ToArray();

            if (parts.Length == 0) return null;

            var merged = parts.Length == 1 ? parts[0] : EventModelDescriptor.Merge(_name, parts);
            return JsonSerializer.Serialize(merged, Wire);
        }
    }

    /// <summary>
    /// The stored descriptor's name, or null when none has been published yet. Issue #169 — the
    /// change broadcast names the model it is about, so a console watching two producers can say
    /// which one moved instead of just "something changed".
    /// </summary>
    public string? Name
    {
        get { lock (_gate) return _name; }
    }

    /// <summary>
    /// Validate and store a descriptor. The document is round-tripped through the typed
    /// JasperFx <see cref="EventModelDescriptor"/> so an unparseable push is a 400 at the
    /// endpoint rather than a blank canvas later, and so the stored copy is normalized to the
    /// wire shape whatever casing the producer used. Returns the parse failure, or null on
    /// success.
    /// </summary>
    /// <param name="provenance">Where the producer pushed from (stoat#126): its checkout's root, repository and branch, any of
    /// them. A push naming none clears what the source's last push said, so a half is only ever judged by its own push.</param>
    public string? TryStore(string json, string? source = null, DateTimeOffset? now = null, HalfProvenance? provenance = null)
    {
        source = string.IsNullOrWhiteSpace(source) ? DefaultSource : source.Trim();

        // The source becomes a file name, so it may not escape the data directory.
        if (!source.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return $"'{source}' is not a usable source name: letters, digits, '-' and '_' only";
        }

        EventModelDescriptor? descriptor;
        try
        {
            descriptor = JsonSerializer.Deserialize<EventModelDescriptor>(json, Wire);
        }
        catch (JsonException e)
        {
            return e.Message;
        }

        if (descriptor is null) return "the body was empty";
        if (string.IsNullOrWhiteSpace(descriptor.Name)) return "the descriptor has no name";

        lock (_gate)
        {
            // Replaces THIS source only — see the type's remarks for why merging on push cannot
            // work. Normalized on the way to disk so the stored copy is the wire shape whatever
            // casing the producer used.
            File.WriteAllText(fileFor(source), JsonSerializer.Serialize(descriptor, Wire));
            _bySource[source] = descriptor;
            _name = descriptor.Name;
            _publishedAt[source] = now ?? DateTimeOffset.UtcNow;
            savePublished();

            if (resolve(provenance) is { } where) _provenance[source] = where;
            else _provenance.Remove(source);
            saveProvenance();
        }

        return null;
    }

    // The repository a root names when the producer sent only the root; blanks are nothing.
    private HalfProvenance? resolve(HalfProvenance? provenance)
    {
        static string? text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        if (provenance is null) return null;
        var root = text(provenance.Root)?.TrimEnd('/', '\\');
        var repository = text(provenance.Repository) ?? (root is null ? null : _repositoryOf(root));
        var branch = text(provenance.Branch);
        return root is null && repository is null && branch is null ? null : new HalfProvenance(root, repository, branch);
    }

    private string provenanceFile => Path.Combine(_dataPath, "model-provenance.json");

    private void saveProvenance() => File.WriteAllText(provenanceFile, JsonSerializer.Serialize(_provenance));

    private string publishedFile => Path.Combine(_dataPath, "model-halves.json");

    private void savePublished() => File.WriteAllText(publishedFile, JsonSerializer.Serialize(_publishedAt));

    /// <summary>
    /// Every half on disk, newest first (stoat#92): which source pushed it, the model it names, when, how many slices,
    /// whether it is in the merge <see cref="Read"/> serves, and whether it looks stale.
    /// </summary>
    /// <remarks>
    /// ⚠️ Stale is a FLAG, never a drop (<c>a_stale_half_is_flagged_and_still_merged</c>). Halves keep different rhythms:
    /// a spec half is pushed on every run, the host's export when someone runs it, perhaps weekly, and is still the most
    /// authoritative half there is. Leaving a half out of the model is a person's decision (<see cref="Remove"/>).
    /// </remarks>
    public IReadOnlyList<EventModelHalf> Halves()
    {
        lock (_gate)
        {
            var newestSource = _bySource
                .Where(x => string.Equals(x.Value.Name, _name, StringComparison.Ordinal))
                .OrderByDescending(x => _publishedAt.GetValueOrDefault(x.Key))
                .Select(x => x.Key)
                .FirstOrDefault();
            var newest = newestSource is null ? default : _publishedAt.GetValueOrDefault(newestSource);
            var newestFrom = newestSource is null ? null : _provenance.GetValueOrDefault(newestSource);

            return _bySource
                .Select(x =>
                {
                    var at = _publishedAt.GetValueOrDefault(x.Key);
                    var merged = string.Equals(x.Value.Name, _name, StringComparison.Ordinal);
                    var behind = newest - at;
                    var from = _provenance.GetValueOrDefault(x.Key);

                    var reasons = new List<string>();
                    if (merged && behind > _staleAfter) reasons.Add($"last pushed {wholeDays(behind)} before the newest half of {x.Value.Name}");
                    if (merged && elsewhere(from, newestFrom) is { } where) reasons.Add(where);

                    return new EventModelHalf(x.Key, x.Value.Name, at, x.Value.Slices?.Count ?? 0, merged,
                        reasons.Count == 0 ? null : string.Join(", and ", reasons),
                        from?.Root, from?.Repository, from?.Branch);
                })
                .OrderByDescending(x => x.PublishedAt)
                .ToList();
        }
    }

    /// <summary>
    /// A person takes a half out of the model (stoat#92): its file goes, and the next push from that source brings it back.
    /// True when there was one.
    /// </summary>
    public bool Remove(string source)
    {
        lock (_gate)
        {
            var key = _bySource.Keys.FirstOrDefault(x => string.Equals(x, source, StringComparison.OrdinalIgnoreCase));
            if (key is null) return false;

            File.Delete(fileFor(key));
            _bySource.Remove(key);
            _publishedAt.Remove(key);
            savePublished();
            _provenance.Remove(key);
            saveProvenance();

            // The model is still the one last pushed, unless nothing names it any more: then the newest half left decides.
            if (_bySource.Values.All(x => !string.Equals(x.Name, _name, StringComparison.Ordinal)))
            {
                _name = _bySource.OrderByDescending(x => _publishedAt.GetValueOrDefault(x.Key)).Select(x => x.Value.Name).FirstOrDefault();
            }

            return true;
        }
    }

    /// <summary>
    /// Why a half looks pushed from somewhere the model's newest half was not (stoat#126): another repository, or another
    /// checkout of the same one (a stale worktree, an old clone). Each side is judged only on what both pushes said, so a
    /// half that names no provenance, or a model whose newest half names none, is never judged by it.
    /// </summary>
    private static string? elsewhere(HalfProvenance? half, HalfProvenance? newest)
    {
        if (half is null || newest is null || ReferenceEquals(half, newest)) return null;

        if (half.Repository is { } repository && newest.Repository is { } newestRepository)
        {
            if (!string.Equals(repository, newestRepository, StringComparison.OrdinalIgnoreCase))
                return $"pushed from {repository}, not {newestRepository} like the newest half";
        }

        return half.Root is { } root && newest.Root is { } newestRoot && !string.Equals(root, newestRoot, StringComparison.Ordinal)
            ? $"pushed from the checkout at {root}, not {newestRoot} like the newest half"
            : null;
    }

    private static string wholeDays(TimeSpan span)
        => span.TotalDays >= 2 ? $"{(int)span.TotalDays} days" : $"{(int)span.TotalHours} hours";
}

/// <summary>One producer's half of the Event Model, as the page lists it (stoat#92).</summary>
/// <param name="Merged">It names the current model, so <see cref="EventModelStore.Read"/> folds it in.</param>
/// <param name="Stale">Why it looks stale, or null: not pushed for a week while another half of the same model was, or
/// pushed from another repository or checkout than the newest half (stoat#126).</param>
/// <param name="Root">The checkout the producer pushed from, when it said (stoat#126).</param>
/// <param name="Repository">That checkout's <c>owner/name</c>, as the producer said or as resolved from its root.</param>
/// <param name="Branch">The branch it pushed from, when it said.</param>
public record EventModelHalf(string Source, string Model, DateTimeOffset PublishedAt, int Slices, bool Merged, string? Stale,
    string? Root = null, string? Repository = null, string? Branch = null);

/// <summary>Where a producer pushed its half from (stoat#126): the optional <c>root</c>, <c>repository</c> and <c>branch</c>
/// query parameters on <c>PUT /api/event-model[/{source}]</c>.</summary>
public record HalfProvenance(string? Root, string? Repository, string? Branch);
