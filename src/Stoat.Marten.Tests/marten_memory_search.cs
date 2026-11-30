using JasperFx.Events.Vectors;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination.Memories;
using Xunit;

namespace Stoat.Marten.Tests;

/// <summary>
///     The Postgres memory tier — <see cref="IMemorySearch" /> over Marten, fusing Postgres full text
///     with pgvector.
/// </summary>
/// <remarks>
///     <para>
///         The discriminating test is <c>a_paraphrase_that_shares_no_tokens_is_still_found</c>. Every
///         other assertion here is satisfied by the lexical leg alone, so only that one says the vector
///         half is doing anything.
///     </para>
/// </remarks>
public class marten_memory_search : IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private bool _available;

    public async ValueTask InitializeAsync()
    {
        _available = await PostgresFixture.IsAvailableAsync();
        if (!_available) return;

        var collection = new ServiceCollection();
        collection.AddStoatMartenMemory(
            PostgresFixture.ConnectionString,
            new TopicEmbeddingProvider(),
            schemaName: "stoat_memory_tests");

        _services = collection.BuildServiceProvider();

        var store = _services.GetRequiredService<IStoatMemoryStore>();
        await store.Advanced.Clean.CompletelyRemoveAllAsync();
        await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();

        var search = (MartenMemorySearch)_services.GetRequiredService<IMemorySearch>();
        await search.IndexAsync(
        [
            Memory("m1", "Fisher is the SQLite store", "an embedded file database", "core"),
            Memory("m2", "Retrieval over relational storage", "how lookup works on Marten", "core"),
            Memory("m3", "An archived note", "about postgres", "core", archived: true),
            Memory("m4", "Scoped elsewhere", "postgres and pgvector", "core", scope: "repo/other")
        ]);
    }

    public ValueTask DisposeAsync()
    {
        _services?.Dispose();
        return default;
    }

    private static MemoryRecord Memory(
        string id, string title, string body, string tag, bool archived = false, string scope = "global")
        => new()
        {
            Id = id, MemoryId = id, Title = title, Body = body,
            Tags = [tag], TagsText = tag, ScopePath = scope, Archived = archived,
            LastChangedBy = "test"
        };

    private IMemorySearch Search => _services.GetRequiredService<IMemorySearch>();

    [Fact]
    public async Task a_keyword_match_is_found()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var hits = await Search.SearchAsync(new MemoryQuery("SQLite"), TestContext.Current.CancellationToken);

        hits.Select(x => x.Memory.Id).ShouldContain("m1");
    }

    /// <summary>
    ///     ⚠️ The one that proves the vector leg runs. "pgvector" appears in no memory the lexical leg
    ///     would rank for this query's other terms, but the topic axes put m2 near it.
    /// </summary>
    [Fact]
    public async Task a_paraphrase_that_shares_no_tokens_is_still_found()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        // "pgvector" and "embedded" appear nowhere in m2's text, so the lexical leg cannot reach it.
        // The topic axes put the query and m2 on the same one.
        var hits = await Search.SearchAsync(
            new MemoryQuery("pgvector"), TestContext.Current.CancellationToken);

        hits.ShouldNotBeEmpty();
        hits.Select(x => x.Memory.Id).ShouldContain("m2");
    }

    /// <summary>The store fuses before Stoat sees it, so the attribution is hybrid rather than per leg.</summary>
    [Fact]
    public async Task the_hit_says_the_store_fused_it()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var hits = await Search.SearchAsync(new MemoryQuery("SQLite"), TestContext.Current.CancellationToken);

        hits[0].MatchedBy.ShouldBe(["hybrid"]);
    }

    [Fact]
    public async Task an_archived_memory_is_left_out_unless_asked_for()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var without = await Search.SearchAsync(
            new MemoryQuery("archived note"), TestContext.Current.CancellationToken);
        without.Select(x => x.Memory.Id).ShouldNotContain("m3");

        var with = await Search.SearchAsync(
            new MemoryQuery("archived note", IncludeArchived: true), TestContext.Current.CancellationToken);
        with.Select(x => x.Memory.Id).ShouldContain("m3");
    }

    [Fact]
    public async Task a_scope_filter_excludes_other_scopes()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var hits = await Search.SearchAsync(
            new MemoryQuery("postgres", Scope: MemoryScope.Global),
            TestContext.Current.CancellationToken);

        hits.Select(x => x.Memory.Id).ShouldNotContain("m4");
    }

    /// <summary>
    ///     ⚠️ The test the candidate multiplier could never have passed (stoat#45).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This tier used to read <c>limit × 5</c> rows and filter them afterwards, so a scoped
    ///         recall could only see a memory that was ALSO among the globally best matches. Here the
    ///         wanted memory is beaten on both legs by twelve memories in another scope — more than the
    ///         five rows a <c>Limit: 1</c> recall used to read — so post-filtering would return nothing
    ///         at all rather than merely a short list. Pushing the predicate into the search is what
    ///         makes it findable.
    ///     </para>
    ///     <para>
    ///         The crowd beats it deterministically rather than by luck: the decoys carry every query
    ///         term twice against the wanted memory's once, which is the higher <c>ts_rank</c>, and they
    ///         sit squarely on one topic axis where the wanted memory's filler drags it onto another,
    ///         which is the nearer vector. Neither leg can reach past them.
    ///     </para>
    /// </remarks>
    private static readonly MemoryScope WantedScope = MemoryScope.Repository("jasperfx/wanted");
    private static readonly MemoryScope CrowdedScope = MemoryScope.Repository("jasperfx/crowded");

    [Fact]
    public async Task a_scoped_recall_finds_its_memory_past_a_crowd_of_better_matches_elsewhere()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        const string onTopic = "postgres marten pgvector relational";

        var search = (MartenMemorySearch)Search;
        await search.IndexAsync(
        [
            .. Enumerable.Range(0, 12).Select(i =>
                Memory($"decoy-{i}", onTopic, onTopic, "core", scope: CrowdedScope.Path)),

            // Every query term, so the lexical leg reaches it — but once each, and with filler that
            // pulls its embedding onto the other axis.
            Memory("wanted", onTopic, "sqlite fisher file embedded sqlite fisher file embedded",
                "core", scope: WantedScope.Path)
        ], TestContext.Current.CancellationToken);

        var hits = await search.SearchAsync(
            new MemoryQuery(onTopic, Scope: WantedScope, Limit: 1),
            TestContext.Current.CancellationToken);

        hits.Select(x => x.Memory.Id).ShouldBe(["wanted"]);
    }

    /// <summary>
    ///     stoat#82 on this tier. Without an embedding provider, because with one the vector leg returns
    ///     its nearest neighbours whatever the words, and would find the longer form on its own — which
    ///     would make this pass against the code it exists to refuse.
    /// </summary>
    [Fact]
    public async Task a_word_finds_its_longer_forms_even_when_it_is_also_a_whole_word_somewhere()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var collection = new ServiceCollection();
        collection.AddStoatMartenMemory(PostgresFixture.ConnectionString, schemaName: "stoat_memory_prefix_tests");
        await using var services = collection.BuildServiceProvider();

        var store = services.GetRequiredService<IStoatMemoryStore>();
        await store.Advanced.Clean.CompletelyRemoveAllAsync();
        await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();

        var search = (MartenMemorySearch)services.GetRequiredService<IMemorySearch>();
        await search.IndexAsync(
        [
            Memory("whole", "Read the docs first", "The Wolverine docs cover this.", "core"),
            Memory("longer", "Never bump one WolverineFx package alone", "Bump them together.", "core"),
            Memory("miss", "Rabbit topology", "Exchanges and queues.", "core")
        ], TestContext.Current.CancellationToken);

        var hits = await search.SearchAsync(new MemoryQuery("wolverine"), TestContext.Current.CancellationToken);

        hits.Select(x => x.Memory.Id).ShouldBe(["whole", "longer"]);
        hits.ShouldAllBe(x => x.MatchedBy.SequenceEqual(new[] { "lexical" }));
    }

    /// <summary>The prefix leg builds a <c>to_tsquery</c>, and an agent's raw text reaches it.</summary>
    [Fact]
    public async Task query_syntax_in_raw_text_is_read_as_text_by_the_prefix_search()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        foreach (var raw in new[] { "sqlite & | ! (", "fisher:*", "'store'", "<-> sqlite" })
        {
            await Should.NotThrowAsync(() =>
                Search.SearchAsync(new MemoryQuery(raw), TestContext.Current.CancellationToken), raw);
        }

        // And the words in it still count.
        (await Search.SearchAsync(new MemoryQuery("sqlite & ("), TestContext.Current.CancellationToken))
            .Select(x => x.Memory.Id).ShouldContain("m1");
    }

    [Fact]
    public async Task an_empty_query_returns_nothing()
    {
        Assert.SkipUnless(_available, "No PostgreSQL with pgvector available.");

        var hits = await Search.SearchAsync(new MemoryQuery("   "), TestContext.Current.CancellationToken);

        hits.ShouldBeEmpty();
    }
}
