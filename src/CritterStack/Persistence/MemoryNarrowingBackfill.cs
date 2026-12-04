using Fisher;
using Fisher.Linq;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CritterStack.Coordination.Memories;

namespace CritterStack.Persistence;

/// <summary>
/// Fills <see cref="MemoryEmbedding.ScopePath"/> and <see cref="MemoryEmbedding.Archived"/> in for
/// embeddings written before those fields existed.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>This exists because nothing else would ever do it.</b> The obvious assumption — that adding
/// a field to a projection's document makes the store fill it in — is false, and quietly so:
/// <see cref="MemoryVectorProjection"/> is Async, the daemon resumes from its stored progression,
/// and nothing replays on upgrade. So an embedding is only ever rewritten when an EVENT touches its
/// memory, and a memory nobody touches again keeps a null scope for ever. Without this, scoped
/// semantic recall would silently return nothing for exactly the oldest memories — the ones recall
/// is most useful for.
/// </para>
/// <para>
/// <b>It makes no model call.</b> The vector is already correct and the text has not moved; only the
/// two fields the search filters on are missing. So this is a read and a write, and costs nothing at
/// an embedding endpoint no matter how large the corpus.
/// </para>
/// <para>
/// <b>Idempotent and self-limiting.</b> It claims only the embeddings whose <c>ScopePath</c> is
/// null, so a second boot finds none and does nothing. An embedding whose memory has been deleted is
/// left alone rather than invented for — the same rule the search's join follows.
/// </para>
/// <para>
/// It is not a migration framework and should not become one. When the last store predating
/// Is gone, this can be deleted outright and the null-tolerance in
/// <c>FisherMemorySearch</c>'s filter with it.
/// </para>
/// </remarks>
public sealed class MemoryNarrowingBackfill : BackgroundService
{
    private readonly ILogger<MemoryNarrowingBackfill> _logger;
    private readonly IDocumentSessionFactory _store;

    public MemoryNarrowingBackfill(IDocumentSessionFactory store, ILogger<MemoryNarrowingBackfill> logger)
    {
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var filled = await BackfillAsync(stoppingToken).ConfigureAwait(false);
            if (filled > 0)
            {
                _logger.LogInformation(
                    "Backfilled scope and archived state onto {Count} memory embedding(s) written before embeddings carried them.",
                    filled);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down mid-sweep. The next boot picks up exactly where this left off, because
            // what is left to do is defined by the data rather than by a progress mark.
        }
        catch (Exception e)
        {
            // Deliberately not fatal. A recall whose embeddings are un-narrowed is the behaviour
            // that shipped before the narrowing fields — degraded, not wrong, because the search still filters
            // what it joins. Taking the host down over it would be the worse failure.
            _logger.LogError(e, "Could not backfill memory embedding narrowing; recall stays degraded for older memories.");
        }
    }

    /// <summary>Returns how many embeddings it filled in. Separated so a test can call it directly.</summary>
    internal async Task<int> BackfillAsync(CancellationToken ct)
    {
        await using var session = _store.LightweightSession();

        var pending = await DocumentQueryableExtensions.ToListAsync(
            session.Query<MemoryEmbedding>().Where(x => x.ScopePath == null), ct);

        if (pending.Count == 0) return 0;

        var ids = pending.Select(x => x.Id).ToList();
        var memories = (await DocumentQueryableExtensions.ToListAsync(
                session.Query<MemoryRecord>().Where(x => x.Id.IsOneOf(ids)), ct))
            .ToDictionary(x => x.Id);

        var filled = 0;
        foreach (var embedding in pending)
        {
            // An embedding whose memory is gone: leave it, the way the search's join does.
            if (!memories.TryGetValue(embedding.Id, out var memory)) continue;

            embedding.ScopePath = memory.ScopePath;
            embedding.Archived = memory.Archived;
            session.Store(embedding);
            filled++;
        }

        if (filled > 0) await session.SaveChangesAsync(ct);

        return filled;
    }
}
