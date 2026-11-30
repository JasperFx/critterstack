using System.Linq.Expressions;
using System.Reflection;
using JasperFx.Events.Vectors;
using Marten;
using Marten.PgVector;
using Stoat.Coordination.Memories;

namespace Stoat.Marten;

/// <summary>
///     One memory as the Postgres tier stores it: the record itself, plus the embedding of its text.
/// </summary>
/// <remarks>
///     <para>
///         <b>Both halves live on ONE document, and they have to.</b>
///         <see cref="PgVectorExtensions" />' hybrid search fuses a <c>ts_rank</c> leg and a vector leg
///         over the same row — the text comes from the document's JSONB and the embedding from a member
///         of it. Splitting them the way the Fisher tier does, with embeddings in a companion document,
///         would leave the two legs unable to meet.
///     </para>
///     <para>
///         The record is nested rather than flattened so Marten's default full-text index, which is over
///         the whole <c>data</c> column, covers its title, body and tags with nothing declared per field.
///     </para>
/// </remarks>
public class MemorySearchDocument
{
    /// <summary>The memory's own id, so the two tiers agree on identity.</summary>
    public string Id { get; set; } = null!;

    public MemoryRecord Memory { get; set; } = null!;

    /// <summary>Null until an embedding provider has seen it; the lexical leg works regardless.</summary>
    public float[]? Embedding { get; set; }
}

/// <summary>
///     <see cref="IMemorySearch" /> over Marten — Postgres full text fused with pgvector.
/// </summary>
/// <remarks>
///     <para>
///         <b>The fusion is Marten.PgVector's, not Stoat's.</b> The Fisher tier fuses in Stoat because
///         Fisher's two legs are two separate calls; Marten.PgVector has <c>HybridSearchAsync</c>, which
///         does reciprocal rank fusion over <c>ts_rank</c> and the vector distance inside one store. Using
///         it means this tier cannot drift from the fusion every other Marten consumer gets.
///     </para>
///     <para>
///         ⚠️ <b>One visible consequence: <see cref="MemoryHit.MatchedBy" /> reads <c>hybrid</c> here
///         where the Fisher tier reads <c>lexical</c> and <c>vector</c>.</b> The store fuses before Stoat
///         sees the result, so per-leg attribution is not recoverable without running the legs again.
///         That field reaches an agent through <c>MemoryTools</c>, so the difference is deliberate and
///         recorded rather than quietly dropped.
///     </para>
///     <para>
///         <b>Scope, tag and archive narrowing is applied IN the search</b> (stoat#45). It used to run
///         after it: the old <c>HybridSearchAsync</c> took no predicate, so this tier read five times
///         the requested limit and filtered what came back — which comes back short when a query's
///         nearest matches are mostly outside its scope, and comes back EMPTY when all of them are.
///         jasperfx#843 put a <c>filter</c> in the signature, contractually applied before the limit
///         and before each leg's candidate depth, so the over-read and the failure it papered over are
///         both gone and this tier narrows the way the Fisher one always did.
///     </para>
/// </remarks>
public sealed class MartenMemorySearch: IMemorySearch
{
    private readonly IEmbeddingProvider? _embeddings;
    private readonly IDocumentStore _store;

    public MartenMemorySearch(IDocumentStore store, IEmbeddingProvider? embeddings = null)
    {
        _store = store;
        _embeddings = embeddings;
    }

    /// <summary>
    ///     Write a memory into the Postgres tier, embedding its text when a provider is configured.
    /// </summary>
    /// <remarks>
    ///     Deliberately an explicit call rather than a projection. The Fisher tier is the store of record
    ///     and owns the event stream; this tier is a search index over it, so what feeds it is the
    ///     caller's decision rather than a second daemon competing for the same events.
    /// </remarks>
    public async Task IndexAsync(IReadOnlyList<MemoryRecord> memories, CancellationToken ct = default)
    {
        if (memories.Count == 0) return;

        var vectors = _embeddings is null
            ? null
            : await _embeddings
                .GenerateEmbeddingsAsync(memories.Select(TextOf).ToArray(), ct)
                .ConfigureAwait(false);

        await using var session = _store.LightweightSession();

        for (var i = 0; i < memories.Count; i++)
        {
            session.Store(new MemorySearchDocument
            {
                Id = memories[i].Id,
                Memory = memories[i],
                Embedding = vectors?[i].ToArray()
            });
        }

        await session.SaveChangesAsync(ct).ConfigureAwait(false);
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

        var narrowing = NarrowingFor(query, wanted);

        await using var session = _store.QuerySession();

        // Deep enough that fusion sees past the page, as the store's own hybrid default is.
        var depth = Math.Max(limit * 4, 50);

        // The prefix leg (stoat#82): a word finds its longer forms, "wolverine" → "WolverineFx". It
        // always runs and is fused, never a fallback for an empty plain search — see the Fisher tier,
        // which carries the same rule and the reasoning for it. Words only: Marten's PrefixSearch
        // builds a to_tsquery from what it is given, so raw text is a syntax error (MemorySearchText).
        var terms = MemorySearchText.PrefixTerms(text);
        var prefixed = terms.Length >= 2
            ? await lexicalLeg(x => x.PrefixSearch(terms)).ConfigureAwait(false)
            : [];

        IReadOnlyList<MemorySearchDocument> primary;
        string leg;

        if (_embeddings is null)
        {
            // No provider: the lexical half alone. Marten has no relevance ordering for full-text
            // search, so these come back in whatever order the scan produced — which is why the rank
            // below is positional and why a hybrid search is the shape this tier is built for.
            primary = await lexicalLeg(x => x.PlainTextSearch(text)).ConfigureAwait(false);
            leg = "lexical";
        }
        else
        {
            var vector = await _embeddings.GenerateEmbeddingAsync(text, ct).ConfigureAwait(false);

            // No options: the filter runs before each leg's candidate depth, so every row this reads is
            // a row it can return and the store's own default depth is the one that applies.
            var matches = await session.Search
                .HybridSearchWithScoresAsync(x => x.Embedding, text, vector, depth,
                    filter: narrowing, token: ct)
                .ConfigureAwait(false);

            primary = matches.Select(x => x.Document).ToList();
            leg = "hybrid";
        }

        // A whole word is a prefix of itself, so a whole-word hit is in both lists and outscores a
        // memory only the prefix leg found — whole words first, with no rule saying so.
        var fused = ReciprocalRankFusion.Fuse(primary, prefixed, x => x.Id, limit);
        var inPrimary = primary.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);

        // A memory the store's search found keeps that search's attribution; one only the prefix leg
        // found reads "lexical", which is what the prefix leg is.
        return fused
            .Select((match, i) => new MemoryHit(match.Document.Memory, i + 1,
                [inPrimary.Contains(match.Document.Id) ? leg : "lexical"]))
            .ToList();

        async Task<IReadOnlyList<MemorySearchDocument>> lexicalLeg(
            Expression<Func<MemorySearchDocument, bool>> match)
        {
            var q = session.Query<MemorySearchDocument>().Where(match);
            if (narrowing is not null) q = q.Where(narrowing);
            return await q.Take(depth).ToListAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     The scope, archive and tag narrowing as one predicate for the search to apply, or null when
    ///     the recall narrows nothing.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Built as an expression tree rather than written as a lambda because the clauses are
    ///         decided at runtime: a lambda would have to test the captured locals inside the predicate
    ///         (<c>scope == null || x.Memory.ScopePath == scope</c>), which leaves the store to fold a
    ///         constant it is under no obligation to fold. Composing only the clauses that apply asks
    ///         nothing of the translator that a hand-written <c>Where</c> would not.
    ///     </para>
    ///     <para>
    ///         ⚠️ <b>Tags are AND-ed in the predicate here, where the Fisher tier AND-s them after the
    ///         fact.</b> That is not drift: a per-tag <c>Contains</c> over a JSON array is the one shape
    ///         the two stores' LINQ does not translate alike, so each tier does what its own store can.
    ///         Pushing them down is what lets this one read exactly <c>limit</c> rows.
    ///     </para>
    /// </remarks>
    internal static Expression<Func<MemorySearchDocument, bool>>? NarrowingFor(
        MemoryQuery query, string[] tags)
    {
        var x = Expression.Parameter(typeof(MemorySearchDocument), "x");
        var memory = Expression.Property(x, nameof(MemorySearchDocument.Memory));

        Expression? body = null;

        void and(Expression clause) => body = body is null ? clause : Expression.AndAlso(body, clause);

        if (!query.IncludeArchived)
        {
            and(Expression.Not(Expression.Property(memory, nameof(MemoryRecord.Archived))));
        }

        if (query.Scope is { } scope)
        {
            and(Expression.Equal(
                Expression.Property(memory, nameof(MemoryRecord.ScopePath)),
                Expression.Constant(scope.Path)));
        }

        foreach (var tag in tags)
        {
            and(Expression.Call(
                Expression.Property(memory, nameof(MemoryRecord.Tags)),
                tagsContains, Expression.Constant(tag)));
        }

        return body is null ? null : Expression.Lambda<Func<MemorySearchDocument, bool>>(body, x);
    }

    private static readonly MethodInfo tagsContains =
        typeof(List<string>).GetMethod(nameof(List<string>.Contains), [typeof(string)])!;

    /// <summary>
    ///     What gets embedded — the same text the lexical leg matches on, so the two legs are ranking the
    ///     same thing rather than two different views of a memory.
    /// </summary>
    private static string TextOf(MemoryRecord memory)
        => string.Join("\n", new[] { memory.Title, memory.Body, memory.TagsText }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
}
