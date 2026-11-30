using Fisher;
using Fisher.Linq;
using Fisher.Projections;
using Fisher.Projections.Vectors;
using JasperFx.Events;
using JasperFx.Events.Vectors;
using Stoat.Coordination.Memories;

namespace Stoat.Persistence;

/// <summary>
/// The embedding of a memory, keyed by the same id as its <see cref="MemoryRecord"/>.
/// </summary>
/// <remarks>
/// <para>
/// A document of its own rather than four more members on <see cref="MemoryRecord"/>, and that is
/// forced rather than chosen. Fisher's <see cref="VectorProjection{TDoc,TId}"/> writes its document
/// with <c>Store(new TDoc { Id, Content, ContentHash, Embedding })</c> — a whole-document replace
/// with only those four set — so pointed at the record it would blank every memory's title, body,
/// tags and scope on the next event. The <c>new()</c> constraint on that base says the same thing
/// in the type system.
/// </para>
/// <para>
/// It lives under <c>Persistence/</c> for the reason <see cref="FisherMemorySearch"/> does: it
/// names a store type, and the memory model outside this folder does not.
/// </para>
/// </remarks>
public class MemoryEmbedding: IVectorized<string>
{
    /// <summary>The <see cref="MemoryRecord.Id"/> this embeds, so the two join by identity.</summary>
    public string Id { get; set; } = null!;

    /// <summary>The text that was embedded, kept so the next batch can tell whether it changed.</summary>
    public string? Content { get; set; }

    /// <summary>A hash of <see cref="Content"/>; an unchanged hash skips the model call.</summary>
    public string? ContentHash { get; set; }

    public float[]? Embedding { get; set; }

    /// <summary>
    ///     The scope of the memory this embeds, copied from its <see cref="MemoryRecord"/>.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Denormalised so a scoped recall can narrow INSIDE the vector search rather than over what
    ///         it returns (stoat#52). It duplicates state <see cref="MemoryRecord"/> owns, which is a
    ///         real cost, and the alternative was measured rather than argued: filtering by the in-scope
    ///         ids instead (<c>x.Id.IsOneOf(...)</c>) is flat to about a thousand ids and then falls
    ///         off a cliff — 204ms at 5k, 690ms at 10k, 2.6s at 20k — where this scalar equality is
    ///         19ms over the same 20k documents, indistinguishable from no filter at all.
    ///     </para>
    ///     <para>
    ///         ⚠️ <b>Null means "written before this field existed", and that is load-bearing.</b>
    ///         Nothing backfills an async projection's documents on upgrade — see the remarks on
    ///         <see cref="MemoryVectorProjection"/> — so an untouched memory keeps a null here until
    ///         <see cref="MemoryNarrowingBackfill"/> reaches it. Both the filter and the projection
    ///         read null as unknown rather than as a scope.
    ///     </para>
    /// </remarks>
    public string? ScopePath { get; set; }

    /// <summary>Whether the memory this embeds is archived, copied from its record for the same
    /// reason <see cref="ScopePath"/> is.</summary>
    public bool Archived { get; set; }
}

/// <summary>
/// Produces a <see cref="MemoryEmbedding"/> for every memory whose text has changed.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>This deliberately does NOT derive from Fisher's <see cref="VectorProjection{TDoc,TId}"/>,
/// and the reason is a real mismatch rather than a preference.</b> That base composes its content
/// from a single event through a pure <c>Func&lt;IEvent&lt;TEvent&gt;, string?&gt;</c>, which is
/// right for an event that carries the whole text. <see cref="MemoryRevised"/> is a <i>merge</i> —
/// its Title, Body and Tags are null where unchanged — so no function of that event alone can
/// produce the memory's current text. Mapping it anyway would embed a fragment; returning null
/// means "no content", which the base reads as skip and which leaves the old embedding in place.
/// Either way a revised memory would be recalled semantically by its pre-revision text, silently.
/// </para>
/// <para>
/// So the content comes from the <see cref="MemoryRecord"/> snapshot instead, which is the merged
/// state and is written <b>inline</b> — committed before this projection's batch ever runs. That
/// is the case <see cref="VectorProjectionMap{TId}.MapFromAggregate{TAggregate}"/> exists for, and
/// since stoat#45 it is what this class declares rather than hand-rolls: the per-page fold, the
/// content hashing, the skipping of unchanged text and the one batched model call are all
/// <see cref="VectorEmbeddingPlan{TId}"/>'s. What is left here is the two halves no shared type can
/// supply — read the stored hashes, write the rows — plus the text itself.
/// </para>
/// <para>
/// ⚠️ <b>The inline-ness of that snapshot is load-bearing and is NOT a detail of this class.</b> An
/// <i>async</i> snapshot would be the wrong source however the reading was spelled, because the
/// daemon does not order shards against each other — this projection could run its batch before the
/// snapshot shard had folded the events it is reacting to, and embed the memory's previous text.
/// The shared map's own docs say the same thing, which is why the reasoning moved rather than being
/// re-derived.
/// </para>
/// <para>
/// ⚠️ <b>The move costs one extra model call per memory, spread out rather than in one sweep.</b>
/// This hashed with <c>Convert.ToHexString</c>, which is UPPER-case hex; the shared plan's
/// <see cref="VectorEmbeddingPlan{TId}.HashOf"/> is lower-case. No stored hash can equal the hash
/// of the same unchanged text any more, so the skip misses exactly once per memory.
/// </para>
/// <para>
/// It is <b>not</b> a bulk re-embedding of the corpus, which is what this note claimed when it was
/// written (corrected in stoat#52). This projection is <c>Async</c> and the daemon resumes from its
/// stored progression — nothing replays on upgrade — so a memory is re-embedded the next time an
/// EVENT touches it, and a memory nothing touches again is never re-embedded at all. A deliberate
/// rebuild is the only thing that would turn this into a bulk cost, and nothing here asks for one.
/// </para>
/// <para>
/// ⚠️ The same fact bites anything that tries to add a FIELD to <see cref="MemoryEmbedding"/> and
/// expects the store to fill it in: it will not. An untouched memory keeps whatever its embedding
/// document was written with, indefinitely. Any new field needs a backfill of its own — see
/// stoat#52, which is where that was found.
/// </para>
/// <para>
/// <b>Every memory event triggers a re-read, not just the two that carry text.</b> The triggers are
/// <see cref="MemoryEventTypes.Relayed"/> itself, so a memory event added there cannot quietly stop
/// re-embedding. The cost of the events that change no text — a refiling, a link, an archival — is
/// one hash comparison each, because the plan drops every document whose content has not moved.
/// </para>
/// <para>
/// <b>Asynchronous, as Fisher's base also insists.</b> Embedding is a network call, and an inline
/// projection runs inside <c>SaveChangesAsync</c> — holding SQLite's single write lock open across
/// an HTTP round trip would block every other writer in the process. The consequence is worth
/// stating rather than discovering: a memory is recallable <i>lexically</i> the instant it commits
/// and <i>semantically</i> once the daemon catches up. Recall degrades to one leg for that window
/// rather than losing the memory.
/// </para>
/// <para>
/// <b>The embedded text is title, body and tags together</b>, the same material the FTS5 index
/// covers, so a hit in one leg is comparable to a hit in the other.
/// </para>
/// </remarks>
public class MemoryVectorProjection: IProjection
{
    /// <summary>
    ///     What to embed and what makes it stale. Static because it is a declaration, not state.
    /// </summary>
    private static readonly VectorProjectionMap<string> map =
        new VectorProjectionMap<string>()
            .MapFromAggregate<MemoryRecord>(
                ContentFor,
                MemoryEventTypes.Relayed
                    .Select(type => (type, (Func<IEvent, string>)(e => e.StreamKey!)))
                    .ToArray());

    private readonly IEmbeddingProvider _provider;

    public MemoryVectorProjection(IEmbeddingProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>The one place the embedded text is composed.</summary>
    internal static string ContentFor(MemoryRecord memory)
        => string.Join("\n",
            new[] { memory.Title, memory.Body, memory.TagsText }
                .Where(x => !string.IsNullOrWhiteSpace(x)));

    public async Task ApplyAsync(IDocumentSession operations, IReadOnlyList<IEvent> events,
        CancellationToken cancellation)
    {
        // Memory streams only, and now by the mapped event types rather than a stream-key prefix.
        // Every other stream in this store is a plan, a repository or a run, and reading their pages
        // would cost a query per batch to write nothing.
        var plan = VectorEmbeddingPlan<string>.Build(map, events);

        var ids = plan.AggregateIds.ToList();
        if (ids.Count == 0) return;

        // IsOneOf rather than ids.Contains(x.Id) — an array receiver binds to the span overload,
        // which Fisher's translator refuses. The marker operator exists for exactly this.
        var memories = await DocumentQueryableExtensions.ToListAsync(
            operations.Query<MemoryRecord>().Where(x => x.Id.IsOneOf(ids)), cancellation);

        if (memories.Count == 0) return;

        // Loaded once and used twice: for the hashes the plan skips on, and to decide which
        // embeddings need their narrowing brought back into step below.
        var stored = await DocumentQueryableExtensions.ToListAsync(
            operations.Query<MemoryEmbedding>().Where(x => x.Id.IsOneOf(ids)), cancellation);
        var storedById = stored.ToDictionary(x => x.Id);

        foreach (var memory in memories) plan.ApplyAggregate(memory.Id, map, memory);

        var hashes = stored
            .Where(x => x.ContentHash is not null)
            .ToDictionary(x => x.Id, x => x.ContentHash!);

        var writes = await plan
            .ResolveAsync(_provider, (_, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(hashes),
                cancellation)
            .ConfigureAwait(false);

        var byId = memories.ToDictionary(x => x.Id);
        var rewritten = new HashSet<string>(StringComparer.Ordinal);

        foreach (var write in writes)
        {
            var memory = byId[write.Id];
            operations.Store(new MemoryEmbedding
            {
                Id = write.Id,
                Content = write.Content,
                ContentHash = write.ContentHash,
                Embedding = write.Embedding.ToArray(),
                ScopePath = memory.ScopePath,
                Archived = memory.Archived
            });

            rewritten.Add(write.Id);
        }

        // ⚠️ The narrowing moves without the text moving, and this is the whole reason that case is
        // handled separately. A refile changes the scope, an archival changes the flag, and NEITHER
        // changes a character of the embedded text — so the plan's hash check skips them, correctly,
        // and the embedding would keep pointing at the memory's old scope for ever. A refiled memory
        // would then be filtered out of the scope it now lives in and into the one it left.
        //
        // No model call: the vector is still right, only the fields the search filters on have moved.
        foreach (var memory in memories)
        {
            if (rewritten.Contains(memory.Id)) continue;
            if (!storedById.TryGetValue(memory.Id, out var embedding)) continue;
            if (embedding.ScopePath == memory.ScopePath && embedding.Archived == memory.Archived) continue;

            embedding.ScopePath = memory.ScopePath;
            embedding.Archived = memory.Archived;
            operations.Store(embedding);
        }
    }
}
