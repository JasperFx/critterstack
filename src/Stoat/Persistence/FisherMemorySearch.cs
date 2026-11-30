using System.Linq.Expressions;
using Fisher;
using Fisher.Linq;
using JasperFx.Events.Vectors;
using Stoat.Coordination.Memories;

namespace Stoat.Persistence;

/// <summary>
/// Hybrid recall over memories: the FTS5 index <see cref="StoatStorage.ConfigureProjections"/>
/// declares on <see cref="MemoryRecord"/> (title, body, tags), fused with the vector leg over
/// <see cref="MemoryEmbedding"/>. This is the Fisher half of <see cref="IMemorySearch"/>.
/// </summary>
/// <remarks>
/// <para>
/// It still names the store — but no longer for the reason it was written. This class said "the
/// document contract has no search", and that was the use case jasperfx#842 was written from;
/// since stoat#45 the vector leg goes through <see cref="IDocumentSearchOperations"/> on the
/// contract's own <c>Search</c> accessor and names nothing. What is left store-named is the
/// LEXICAL leg: bm25 column weights, a <c>PrefixSearch</c> fallback and an <c>IsOneOf</c> the
/// translator insists on have no spelling on the contract. That, and not vector search, is what
/// keeps this class under <c>Persistence/</c>.
/// </para>
/// <para>
/// The lexical leg is two searches fused: <c>PlainTextSearch</c>, safe for raw agent input — every
/// word required, nothing reinterpreted as query syntax — and <c>PrefixSearch</c>, so a word finds
/// its longer forms ("wolverine" → "WolverineFx", "corros" → "corrosion") and type-ahead-shaped
/// queries land. Both are ranked by FTS5's <c>bm25()</c> with the title weighted over the body and
/// the tags over both: a term in the title is the memory being ABOUT the thing; a tag is a
/// deliberate label; a body mention is just a mention.
/// </para>
/// <para>
/// ⚠️ <b>The prefix search always runs</b> (stoat#82). It used to be a fallback for when the plain
/// search found NOTHING, so one whole-word hit anywhere — a memory mentioning "Wolverine docs" —
/// hid every memory that only said "WolverineFx". Fusing the two keeps whole-word hits first
/// without a rule saying so: a whole word is also a prefix of itself, so it is found by both
/// searches and outscores what only the prefix found. They are fused into ONE lexical ranking
/// before the vector leg joins, so running a second keyword search does not double the keyword
/// side's weight against the semantic one.
/// <c>MemoryHandlerTests.a_word_finds_its_longer_forms_even_when_it_is_also_a_whole_word_somewhere</c>
/// is named for the miss.
/// </para>
/// <para>
/// Scope, archived and tag narrowing are ordinary predicates on the same query, so the index does
/// the work and the limit is applied in SQL. Tags are AND-ed after the fact for the same reason
/// the reader does it: a per-tag Contains over a JSON array is the one shape not every store's
/// LINQ translates alike, and the set is small.
/// </para>
/// <para>
/// <b>The fusion is <see cref="ReciprocalRankFusion"/>'s, not this class's</b> (stoat#45). This
/// held a fourth copy of <c>1/(k + rank)</c> alongside the three the stores each had; the shared
/// one fuses BY KEY, which is the shape here — the FTS5 index is on the record and the vector on
/// <see cref="MemoryEmbedding"/>, so the two legs meet on the memory id rather than on a document.
/// Its reasoning is upstream now and worth keeping in view: rank rather than score, because a
/// bm25 relevance and a cosine distance are not on a comparable scale and normalising them means
/// choosing constants that are wrong for somebody; and the union rather than the intersection,
/// because keyword recall misses a paraphrase and semantic recall misses an exact identifier, so
/// a memory one leg alone found still scores. Ties break on the key in both, so a recall stays
/// reproducible rather than dictionary-ordered.
/// </para>
/// </remarks>
public sealed class FisherMemorySearch : IMemorySearch
{
    /// <summary>Weights in index declaration order: Title, Body, TagsText.</summary>
    private static readonly double[] weights = [3.0, 1.0, 2.0];

    private readonly IEmbeddingProvider? _embeddings;

    private readonly IDocumentSessionFactory _store;

    /// <param name="embeddings">
    ///     Optional. With no provider registered this class is exactly what it was before — one
    ///     lexical leg — which is the right default: most deployments have no embedding model, and a
    ///     recall that threw or returned nothing without one would make the memory context useless
    ///     to them. With a provider, the vector leg joins it.
    /// </param>
    public FisherMemorySearch(IDocumentSessionFactory store, IEmbeddingProvider? embeddings = null)
    {
        _store = store;
        _embeddings = embeddings;
    }

    public async Task<IReadOnlyList<MemoryHit>> SearchAsync(MemoryQuery query, CancellationToken ct)
    {
        var text = (query.Text ?? "").Trim();
        if (text.Length == 0) return [];

        var limit = Math.Clamp(query.Limit, 1, 100);
        var wanted = (query.Tags ?? [])
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .ToArray();

        await using var session = _store.QuerySession();

        // Over-fetch each leg. Fusion re-orders, so a memory ranked tenth lexically and first
        // semantically has to be IN the lexical page to be fused at all — taking `limit` from each
        // leg would throw away exactly the agreements fusion exists to find.
        var depth = Math.Min(limit * 5, 200);

        var plain = await run(x => x.PlainTextSearch(text), depth);
        var terms = MemorySearchText.PrefixTerms(text);
        var prefixed = terms.Length >= 2 ? await run(x => x.PrefixSearch(terms), depth) : [];
        var lexical = ReciprocalRankFusion.Fuse(plain, prefixed, x => x.Id, depth)
            .Select(x => x.Document)
            .ToList();

        var semantic = await semanticLeg(depth);

        // Unconditionally, even with no vector leg to fuse. A single leg's ranks are distinct, so
        // its fused scores are distinct and strictly decreasing — fusing one leg returns it in the
        // order it arrived. One path is worth more than the branch it replaces.
        var fused = ReciprocalRankFusion.Fuse(lexical, semantic, x => x.Id, limit);

        var inLexical = lexical.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var inSemantic = semantic.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);

        return fused
            .Select((match, i) => new MemoryHit(match.Document, i + 1, legsFor(match.Document.Id)))
            .ToList();

        // HybridMatch carries the fused score but not which legs produced it, and MemoryHit's
        // MatchedBy reaches an agent through MemoryTools — so recover it by membership rather than
        // drop it. Cheap: two hash sets over a page bounded by `depth`.
        string[] legsFor(string id)
        {
            var legs = new List<string>(2);
            if (inLexical.Contains(id)) legs.Add("lexical");
            if (inSemantic.Contains(id)) legs.Add("vector");
            return legs.ToArray();
        }

        async Task<IReadOnlyList<MemoryRecord>> run(Expression<Func<MemoryRecord, bool>> match, int take)
        {
            var q = session.Query<MemoryRecord>().Where(match);
            if (!query.IncludeArchived) q = q.Where(x => !x.Archived);
            if (query.Scope is { } scope) q = q.Where(x => x.ScopePath == scope.Path);

            // Over-fetch again when tags narrow after the fact, so the depth still means the depth.
            var fetch = wanted.Length == 0 ? take : take * 4;
            // Both the JasperFx document contract and Fisher.Linq offer ToListAsync; either would
            // do, and naming the contract's keeps the one store-specific using to the operators.
            var ranked = await DocumentQueryableExtensions.ToListAsync(q.OrderByRelevance(weights).Take(fetch), ct);

            return wanted.Length > 0
                ? ranked.Where(r => wanted.All(r.Tags.Contains)).Take(take).ToList()
                : ranked;
        }

        /// <summary>
        ///     The vector leg, or nothing at all when no embedding provider is registered.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Searches <see cref="MemoryEmbedding"/> and then loads the records, rather than
        ///         Fisher's own <c>HybridSearchAsync</c>, because that method fuses two indexes on ONE
        ///         document and the two live on different ones here — the FTS5 index is on the record,
        ///         the vector on the embedding, and they are separate documents for the reason
        ///         <see cref="MemoryVectorProjection"/> sets out.
        ///     </para>
        ///     <para>
        ///         <b>Scope and archived narrow INSIDE the search</b> (stoat#52). They could not until
        ///         <see cref="MemoryEmbedding"/> carried them: the filter is over the document being
        ///         searched, and those two live on <see cref="MemoryRecord"/>, the document this joins
        ///         to afterwards. So the recall used to lose its ENTIRE semantic leg whenever the
        ///         nearest embeddings all belonged to another scope — silently, because the lexical leg
        ///         narrows in SQL and still answered.
        ///     </para>
        ///     <para>
        ///         ⚠️ <b>Null scope is tolerated on purpose, and is not dead weight.</b> An embedding
        ///         written before stoat#52 has no scope until <see cref="MemoryNarrowingBackfill"/>
        ///         reaches it, and a filter that excluded nulls would drop those memories from every
        ///         scoped recall — turning a degraded leg into a wrong one, which is worse than the bug
        ///         being fixed. Letting them through and leaving them to the post-filter below is
        ///         exactly the old behaviour for exactly those documents, and converges as the backfill
        ///         runs. Drop the clause when no store predating stoat#52 is left.
        ///     </para>
        ///     <para>
        ///         <b>Tags still narrow after the fact</b>, as they do in the lexical leg above and for
        ///         the same reason: a per-tag Contains over a JSON array is the one shape not every
        ///         store's LINQ translates alike. That is why the over-fetch has not gone away.
        ///     </para>
        /// </remarks>
        // Built as an expression tree rather than written as a lambda for the reason the Marten
        // tier's NarrowingFor is: the clauses are decided at runtime, and a lambda would have to test
        // captured locals inside the predicate, leaving the store to fold a constant it need not fold.
        Expression<Func<MemoryEmbedding, bool>>? narrowing()
        {
            var x = Expression.Parameter(typeof(MemoryEmbedding), "x");
            var scopePath = Expression.Property(x, nameof(MemoryEmbedding.ScopePath));

            Expression? body = null;

            void and(Expression clause) => body = body is null ? clause : Expression.AndAlso(body, clause);

            if (!query.IncludeArchived)
            {
                // An un-narrowed embedding reads Archived = false, which is indistinguishable from a
                // memory that simply is not archived — so this clause cannot exclude one wrongly, and
                // needs no null tolerance of its own.
                and(Expression.Not(Expression.Property(x, nameof(MemoryEmbedding.Archived))));
            }

            if (query.Scope is { } scope)
            {
                and(Expression.OrElse(
                    Expression.Equal(scopePath, Expression.Constant(scope.Path, typeof(string))),
                    Expression.Equal(scopePath, Expression.Constant(null, typeof(string)))));
            }

            return body is null ? null : Expression.Lambda<Func<MemoryEmbedding, bool>>(body, x);
        }

        async Task<IReadOnlyList<MemoryRecord>> semanticLeg(int take)
        {
            if (_embeddings is null) return [];

            var vector = await _embeddings.GenerateEmbeddingAsync(text, ct).ConfigureAwait(false);

            // Through the document contract's own Search accessor (stoat#45). This used to cast the
            // session to Fisher's IQuerySession, because vector search hung off each store's session
            // and the contract had none; the accessor is what jasperfx#842 added, and Stoat is the
            // use case it was written from. The lexical leg above still names the store, and says why.
            var nearest = await session.Search
                .VectorSearchWithScoresAsync(x => x.Embedding, vector, take, filter: narrowing(), token: ct)
                .ConfigureAwait(false);
            if (nearest.Count == 0) return [];

            var ids = nearest.Select(x => x.Document.Id).ToList();
            var byId = (await DocumentQueryableExtensions.ToListAsync(
                    session.Query<MemoryRecord>().Where(x => x.Id.IsOneOf(ids)), ct))
                .ToDictionary(x => x.Id);

            var ordered = new List<MemoryRecord>(nearest.Count);
            foreach (var hit in nearest)
            {
                // A memory with no record is one the projection embedded and something later removed;
                // skip rather than invent a hit for it.
                if (!byId.TryGetValue(hit.Document.Id, out var memory)) continue;
                if (!query.IncludeArchived && memory.Archived) continue;
                if (query.Scope is { } scope && memory.ScopePath != scope.Path) continue;
                if (wanted.Length > 0 && !wanted.All(memory.Tags.Contains)) continue;

                ordered.Add(memory);
            }

            return ordered;
        }
    }
}
