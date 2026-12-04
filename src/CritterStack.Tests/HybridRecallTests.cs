using JasperFx.Events.Vectors;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Memories;
using CritterStack.Persistence;

namespace CritterStack.Tests;

/// <summary>
/// A fake model with no network and no vocabulary: a vector per topic word, so two texts sharing a
/// topic embed close together whether or not they share any other term.
/// </summary>
/// <remarks>
/// That is the whole point of the fixture. A fake that hashed the text would make semantically
/// related texts as far apart as unrelated ones, and every test over it would pass with the vector
/// leg returning noise — which is indistinguishable from the leg not being wired up at all.
/// </remarks>
public sealed class TopicEmbeddingProvider: IEmbeddingProvider
{
    private static readonly string[][] topics =
    [
        ["sqlite", "fisher", "file", "wal", "lock"],
        ["postgres", "marten", "jsonb"],
        ["deploy", "release", "publish", "nuget", "shipping", "ship"]
    ];

    public int Dimensions => topics.Length;

    public int Calls { get; private set; }

    public Task<ReadOnlyMemory<float>[]> GenerateEmbeddingsAsync(string[] texts, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(texts.Select(Vector).ToArray());
    }

    public static ReadOnlyMemory<float> Vector(string text)
    {
        var words = text.ToLowerInvariant()
            .Split([' ', '\n', '\t', ',', '.', ';', ':', '-'], StringSplitOptions.RemoveEmptyEntries);

        var values = new float[topics.Length];
        for (var i = 0; i < topics.Length; i++)
        {
            values[i] = words.Count(w => topics[i].Contains(w));
        }

        // A zero vector has no direction, so cosine cannot rank it. Bias the first axis so an
        // off-topic text is merely far from everything rather than undefined.
        if (values.All(v => v == 0f)) values[0] = 0.01f;

        return values;
    }
}

/// <summary>
/// Hybrid recall: the lexical leg is what it always was, the vector leg comes from
/// <see cref="MemoryVectorProjection"/>, and <see cref="FisherMemorySearch"/> fuses them by
/// reciprocal rank.
/// </summary>
public class HybridRecallTests: IAsyncLifetime
{
    private readonly TopicEmbeddingProvider _embeddings = new();
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("hybrid-recall", embeddings: _embeddings);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task record(string id, string title, string body, params string[] tags)
        => await MemoryTools.RecordMemory(_host.Bus, title, body, "agent-a", id, null, tags,
            null, null, null, false, ct);

    private async Task recordIn(string scopeKey, string id, string title, string body)
        => await MemoryTools.RecordMemory(_host.Bus, title, body, "agent-a", id, null, null,
            "repository", scopeKey, null, false, ct);

    /// <summary>
    ///     The embeddings are written by an ASYNC projection, so a test has to let the daemon catch
    ///     up. Polling the document rather than sleeping a fixed time: a fixed wait is either flaky
    ///     or slow, and usually both on a loaded machine.
    /// </summary>
    private async Task waitForEmbeddings(int count)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var session = _host.Store.QuerySession();
            var embedded = await JasperFx.Events.Documents.DocumentQueryableExtensions
                .ToListAsync(session.Query<MemoryEmbedding>(), ct);
            if (embedded.Count >= count) return;

            await Task.Delay(100, ct);
        }

        throw new TimeoutException($"only saw fewer than {count} embeddings before the deadline");
    }

    [Fact]
    public async Task a_memory_is_recalled_by_meaning_when_it_shares_no_words_with_the_query()
    {
        // "the write lock" shares no term with either memory's text. Only the topic vector connects
        // the query to the SQLite one, so a hit here cannot come from the lexical leg.
        await record("wal-mode", "Fisher uses WAL", "SQLite takes one writer per file.", "sqlite");
        await record("jsonb-notes", "Marten stores jsonb", "Postgres indexes it well.", "postgres");
        await waitForEmbeddings(2);

        var hits = await _host.MemorySearch.SearchAsync(new MemoryQuery("sqlite lock"), ct);

        hits.ShouldNotBeEmpty();
        hits[0].Memory.MemoryId.ShouldBe("wal-mode");

        // The attribution, which is the assertion the comment above has always implied. It matters
        // twice over since the shared search surface: MatchedBy is no longer carried along by the legs but recovered
        // by membership after ReciprocalRankFusion has fused them, and a bug there would read
        // "lexical" for a hit no keyword found — telling an agent to trust an exact-term match that
        // never happened.
        hits[0].MatchedBy.ShouldBe(["vector"]);
    }

    [Fact]
    public async Task a_memory_both_legs_find_outranks_one_only_a_single_leg_found()
    {
        // "release" is lexical in both. The first points squarely at the release topic; the second
        // leans into the Postgres one, so cosine puts it further from a bare "release" query — the
        // two legs therefore agree about the first and disagree about the second, and fusion is what
        // turns that into an order.
        //
        // Note the two have to differ in DIRECTION, not magnitude: cosine normalises, so a memory
        // that merely says "release" more often is exactly as close as one that says it once.
        await record("release-steps", "Release and publish to nuget", "How we ship a deploy.", "release");
        await record("release-note-style", "Release note wording for marten",
            "Prose conventions for the postgres jsonb changelog.");
        await waitForEmbeddings(2);

        var hits = await _host.MemorySearch.SearchAsync(new MemoryQuery("release"), ct);

        hits.Count.ShouldBe(2);
        hits[0].Memory.MemoryId.ShouldBe("release-steps");
        hits[0].MatchedBy.ShouldContain("lexical");
        hits[0].MatchedBy.ShouldContain("vector");
    }

    [Fact]
    public async Task revising_a_memory_re_embeds_it_rather_than_leaving_the_old_text()
    {
        // The reason this projection reads the snapshot instead of the event: MemoryRevised is a
        // merge, so the event alone cannot say what the memory now says.
        await record("drifting", "Notes on deploy", "Originally about shipping a release.", "release");
        await waitForEmbeddings(1);

        var before = await embeddingFor("memory/drifting");

        await MemoryTools.ReviseMemory(_host.Bus, "drifting", "agent-a",
            body: "Now entirely about SQLite and the WAL file lock.", reason: "rewritten",
            cancellationToken: ct);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var now = await embeddingFor("memory/drifting");
            if (now is not null && now.ContentHash != before!.ContentHash)
            {
                // The title is unchanged and only the body moved, which no function of the revision
                // event could have reconstructed on its own.
                now.Content.ShouldContain("Notes on deploy");
                now.Content.ShouldContain("WAL file lock");
                return;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException("the embedding never caught up with the revision");
    }

    /// <summary>
    ///     ⚠️ The crowd-out test. The vector leg searches
    ///     <see cref="MemoryEmbedding"/> and narrows afterwards, so a scoped recall whose nearest
    ///     embeddings all belong to another scope loses the whole semantic leg — and the loss is
    ///     silent, because the lexical leg still narrows in SQL and still answers.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The wrinkle that makes this test about the VECTOR leg rather than the lexical one: the
    ///         wanted memory shares no token with the query, so lexical recall cannot reach it at all.
    ///         If the vector leg does not return it, nothing does. A test the lexical leg could answer
    ///         would pass on the lexical hit and prove nothing.
    ///     </para>
    ///     <para>
    ///         Eight decoys against a <c>Limit: 1</c> recall, whose vector depth is <c>limit * 5</c>.
    ///         They sit on the query's own topic axis where the wanted memory is pulled off it by its
    ///         second half, so cosine puts every one of them nearer — deterministically, not by luck.
    ///     </para>
    /// </remarks>
    [Fact]
    public async Task a_scoped_recall_keeps_its_vector_leg_when_the_nearest_embeddings_are_elsewhere()
    {
        for (var i = 0; i < 8; i++)
        {
            await recordIn("jasperfx/crowded", $"decoy-{i}",
                "sqlite lock", "sqlite lock file wal fisher");
        }

        // No "sqlite" and no "lock", so PlainTextSearch cannot match it. Half on the query's axis,
        // half on another, so it is genuinely near but never nearest.
        await recordIn("jasperfx/wanted", "wanted", "Fisher WAL notes", "postgres jsonb marten");

        await waitForEmbeddings(9);

        var hits = await _host.MemorySearch.SearchAsync(
            new MemoryQuery("sqlite lock", Scope: MemoryScope.Repository("jasperfx/wanted"), Limit: 1),
            ct);

        hits.Select(x => x.Memory.MemoryId).ShouldBe(["wanted"]);
        hits[0].MatchedBy.ShouldBe(["vector"]);
    }

    /// <summary>
    ///     ⚠️ The trap in the narrowing fix, and the reason the projection handles this case separately.
    /// </summary>
    /// <remarks>
    ///     A refile changes the memory's scope and not one character of its embedded text, so the
    ///     content hash matches and the shared plan skips it — correctly, because no new embedding is
    ///     needed. If the projection only wrote narrowing alongside a new embedding, the refiled
    ///     memory would keep the scope it left: filtered out of the scope it now lives in, and into
    ///     one it does not. The narrowing has to be written on the skip path too, with no model call.
    /// </remarks>
    [Fact]
    public async Task refiling_a_memory_moves_its_embedding_into_the_new_scope_without_re_embedding()
    {
        await recordIn("jasperfx/before", "moving", "Fisher WAL notes", "One writer per file.");
        await waitForEmbeddings(1);

        var before = await embeddingFor("memory/moving");
        before!.ScopePath.ShouldBe("repository/jasperfx/before");
        var callsBefore = _embeddings.Calls;

        await MemoryTools.RefileMemory(_host.Bus, "moving", "repository", "agent-a",
            "jasperfx/after", ct);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var now = await embeddingFor("memory/moving");
            if (now?.ScopePath == "repository/jasperfx/after")
            {
                // The text never moved, so the model was never asked again.
                _embeddings.Calls.ShouldBe(callsBefore);
                now.ContentHash.ShouldBe(before.ContentHash);

                // And the recall agrees: findable where it now lives, not where it was.
                var here = await _host.MemorySearch.SearchAsync(
                    new MemoryQuery("wal", Scope: MemoryScope.Repository("jasperfx/after")), ct);
                here.Select(x => x.Memory.MemoryId).ShouldContain("moving");

                var there = await _host.MemorySearch.SearchAsync(
                    new MemoryQuery("wal", Scope: MemoryScope.Repository("jasperfx/before")), ct);
                there.ShouldBeEmpty();
                return;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException("the embedding never followed the memory into its new scope");
    }

    /// <summary>
    ///     An embedding written before <see cref="MemoryEmbedding.ScopePath"/> existed is repaired by
    ///     <see cref="MemoryNarrowingBackfill"/>, because nothing else ever would — see its remarks.
    /// </summary>
    [Fact]
    public async Task the_backfill_narrows_an_embedding_written_before_the_fields_existed()
    {
        await record("legacy", "Fisher WAL notes", "One writer per file.");
        await waitForEmbeddings(1);

        // Exactly what an upgraded store holds: a correct vector with no narrowing on it.
        await using (var session = _host.Store.LightweightSession())
        {
            var stale = await session.LoadAsync<MemoryEmbedding>("memory/legacy", ct);
            stale!.ScopePath = null;
            stale.Archived = false;
            session.Store(stale);
            await session.SaveChangesAsync(ct);
        }

        var backfill = new MemoryNarrowingBackfill(_host.Store,
            NullLogger<MemoryNarrowingBackfill>.Instance);

        (await backfill.BackfillAsync(ct)).ShouldBe(1);
        (await embeddingFor("memory/legacy"))!.ScopePath.ShouldBe("global");

        // Idempotent: a second boot finds nothing to do.
        (await backfill.BackfillAsync(ct)).ShouldBe(0);
    }

    private async Task<MemoryEmbedding?> embeddingFor(string id)
    {
        await using var session = _host.Store.QuerySession();
        return await session.LoadAsync<MemoryEmbedding>(id, ct);
    }
}
