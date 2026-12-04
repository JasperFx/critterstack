using JasperFx.Events;

namespace CritterStack.Coordination.Observations;

/// <summary>How far compaction has reached on one observation stream: every event at or below
/// <see cref="Through"/> is gone, replaced by the one <c>Compacted&lt;T&gt;</c> event at that
/// version. Kept so the next pass starts there instead of walking up from version 1.</summary>
public class ObservationCompactionMark
{
    public string Id { get; set; } = null!;
    public long Through { get; set; }
}

/// <summary>One stream's compaction: its version, how far it was compacted, and in how many steps.</summary>
public sealed record StreamCompaction(string StreamKey, long Version, long Through, int Steps);

/// <summary>
/// Compacts the OBSERVED streams: each one's history becomes a single
/// <c>Compacted&lt;T&gt;</c> event carrying its snapshot, plus its newest <c>keep</c> events.
/// </summary>
/// <remarks>
/// <para>
/// Safe because nothing derives from that history. Status reads the inline snapshots, the
/// snapshots are not touched (compacting rewrites events, never documents), and a rebuild starts
/// from the <c>Compacted&lt;T&gt;</c> event, which JasperFx's aggregator fast-forwards from. Asserted
/// streams (plans, claims, memories, declarations, repositories) are never compacted: their history
/// is the record, and <c>PlanHistory</c> and <c>MemoryHistory</c> read it.
/// </para>
/// <para>
/// ⚠️ <b>In batches, and that is not tuning.</b> A compaction fetches every event it replaces. On
/// the box this was written for, <c>bobcat/specs</c> held 9,542 events averaging 2.3 MB: one
/// compaction to the latest version would have loaded 22 GB. Each step here compacts at most
/// <c>batch</c> events past the last <c>Compacted</c> one, which the
/// <see cref="ObservationCompactionMark"/> records.
/// </para>
/// <para>
/// Written to the JasperFx.Events seam (<c>IEventStoreOperations.CompactStreamAsync&lt;T&gt;</c>), so
/// it names no store. Reclaiming the file's free pages is SQLite's business and
/// lives in <c>Persistence/</c>.
/// </para>
/// </remarks>
public sealed class ObservationCompactor
{
    public const int DefaultBatch = 25;

    private readonly IDocumentSessionFactory _store;
    private readonly SpecEvidenceMemory? _specs;

    /// <param name="specs">The server's spec evidence in memory, told to read the document again when this adopts it
    /// (critterstack#18). Absent offline (<c>db-compact</c>), where no server holds one.</param>
    public ObservationCompactor(IDocumentSessionFactory store, SpecEvidenceMemory? specs = null)
    {
        _store = store;
        _specs = specs;
    }

    /// <summary>
    /// Compact every observed stream down to its snapshot plus its newest <paramref name="keep"/>
    /// events. <paramref name="progress"/> hears a line per stream that moved.
    /// </summary>
    public async Task<IReadOnlyList<StreamCompaction>> CompactAsync(
        int keep, int batch = DefaultBatch, Action<StreamCompaction>? progress = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keep);
        ArgumentOutOfRangeException.ThrowIfLessThan(batch, 1);

        var compacted = new List<StreamCompaction>();

        async Task all<T>(Func<T, string> keyOf) where T : class
        {
            foreach (var key in await keysOf(keyOf, ct))
            {
                if (await compactStreamAsync<T>(key, keep, batch, ct) is { } result)
                {
                    compacted.Add(result);
                    progress?.Invoke(result);
                }
            }
        }

        await all<BobcatRunsState>(x => x.Id);
        await all<SpecEvidenceState>(x => x.Id);
        await all<AgentSessionState>(x => x.Id);
        await all<GitHubIssueState>(x => x.Id);
        await all<PackageFeedState>(x => x.Id);
        await all<PackagePinState>(x => x.Id);

        return compacted;
    }

    /// <summary>
    /// Every observed stream that does NOT rebuild to the snapshot document it backs. Empty is the
    /// answer that makes compacting safe to have done: the next projection rebuild starts from the
    /// <c>Compacted</c> event, so a stream whose fold disagrees with its document would change
    /// status on that rebuild, long after anyone remembers compacting.
    /// </summary>
    /// <remarks>
    /// Compacting cannot cause a disagreement (the <c>Compacted</c> snapshot IS the fold of the
    /// events it replaced), but it can reveal one that was already there. The first store this ran
    /// on had one: <c>bobcat/specs</c>, whose document had dropped 89 verdicts while its
    /// <c>Apply</c> still replaced rather than merged (before #33), and which today's fold keeps.
    /// Every observed stream is checked, not just this pass's, so a second run still sees it.
    /// </remarks>
    public async Task<IReadOnlyList<string>> MismatchesAsync(CancellationToken ct = default)
    {
        var mismatched = new List<string>();

        async Task check<T>(Func<T, string> keyOf) where T : class
        {
            foreach (var key in await keysOf(keyOf, ct))
            {
                if (await rebuiltUnlessMatchingAsync<T>(key, ct) is not null) mismatched.Add(key);
            }
        }

        await check<BobcatRunsState>(x => x.Id);
        await check<SpecEvidenceState>(x => x.Id);
        await check<AgentSessionState>(x => x.Id);
        await check<GitHubIssueState>(x => x.Id);
        await check<PackageFeedState>(x => x.Id);
        await check<PackagePinState>(x => x.Id);

        return mismatched;
    }

    /// <summary>
    /// Store what each of these streams rebuilds to as its snapshot document: exactly what a
    /// projection rebuild would do, done now, while someone is looking. Returns how many it rewrote.
    /// </summary>
    public async Task<int> AdoptRebuiltAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        var adopted = 0;
        foreach (var key in keys)
        {
            var stored = key switch
            {
                BobcatRunsState.Key => await adoptAsync<BobcatRunsState>(key, ct),
                SpecEvidenceState.Key => await adoptAsync<SpecEvidenceState>(key, ct) && forgetSpecs(),
                _ when key.StartsWith("session/", StringComparison.Ordinal) => await adoptAsync<AgentSessionState>(key, ct),
                _ when key.StartsWith("github/", StringComparison.Ordinal) => await adoptAsync<GitHubIssueState>(key, ct),
                _ when key.StartsWith("nuget/", StringComparison.Ordinal) => await adoptAsync<PackageFeedState>(key, ct),
                _ when key.StartsWith("pin/", StringComparison.Ordinal) => await adoptAsync<PackagePinState>(key, ct),
                _ => false
            };

            if (stored) adopted++;
        }

        return adopted;
    }

    // An adopted document is written with no event, so the memory the status reads take it from cannot see it in the stream.
    private bool forgetSpecs()
    {
        _specs?.Forget();
        return true;
    }

    // Generic all the way to Store<T>: a store infers the document type from the argument, and an
    // object has no identity member to find.
    private async Task<bool> adoptAsync<T>(string key, CancellationToken ct) where T : class
    {
        if (await rebuiltUnlessMatchingAsync<T>(key, ct) is not { } rebuilt) return false;

        await using var session = _store.LightweightSession();
        session.Store(rebuilt);
        await session.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The stream's fold when it differs from the stored document, else null.</summary>
    private async Task<T?> rebuiltUnlessMatchingAsync<T>(string key, CancellationToken ct) where T : class
    {
        await using var session = _store.QuerySession();
        var stored = await session.LoadAsync<T>(key, ct);
        var rebuilt = await session.Events.AggregateStreamAsync<T>(key, token: ct);

        // A spec-evidence document written before critterstack#18 still holds forwarded plain tests the fold now leaves
        // out; it sheds them at the next change it folds, so it is compared as it will be.
        object? compared = stored is SpecEvidenceState evidence ? evidence.Pruned() : stored;
        return System.Text.Json.JsonSerializer.Serialize(compared) == System.Text.Json.JsonSerializer.Serialize(rebuilt)
            ? null
            : rebuilt;
    }

    /// <summary>The snapshot's id IS the stream key (each handler appends to its command's
    /// <c>Id</c>, and each snapshot's <c>Apply</c> sets the same key).</summary>
    private async Task<IReadOnlyList<string>> keysOf<T>(Func<T, string> keyOf, CancellationToken ct) where T : class
    {
        await using var session = _store.QuerySession();
        return (await session.Query<T>().ToListAsync(ct)).Select(keyOf).ToList();
    }

    private async Task<StreamCompaction?> compactStreamAsync<T>(string key, int keep, int batch, CancellationToken ct)
        where T : class
    {
        long version;
        long mark;
        await using (var query = _store.QuerySession())
        {
            version = (await query.Events.FetchStreamStateAsync(key, ct))?.Version ?? 0;
            mark = (await query.LoadAsync<ObservationCompactionMark>(markKey(key), ct))?.Through ?? 0;
        }

        // Compacting through `target` leaves the Compacted event at `target` and keeps everything
        // above it. Nothing to do unless that would replace at least two events.
        var target = version - keep;
        if (target - mark < 2) return null;

        var through = mark;
        var steps = 0;
        while (through < target)
        {
            through = Math.Min(through + batch, target);

            await using var session = _store.LightweightSession();
            var step = through;
            await session.Events.CompactStreamAsync<T>(key, request =>
            {
                request.Version = step;
                request.CancellationToken = ct;
            });

            // CompactStreamAsync commits on its own, so the mark is a second commit. A crash between
            // the two leaves the mark behind the stream, and the next pass recompacts that one batch.
            session.Store(new ObservationCompactionMark { Id = markKey(key), Through = through });
            await session.SaveChangesAsync(ct);
            steps++;
        }

        return new StreamCompaction(key, version, through, steps);
    }

    private static string markKey(string streamKey) => $"compaction/{streamKey}";
}
