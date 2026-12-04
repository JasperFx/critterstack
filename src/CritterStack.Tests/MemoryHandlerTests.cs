using Fisher;
using Shouldly;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Repositories;

namespace CritterStack.Tests;

/// <summary>
/// The memory decisions against the REAL coordination store: commands in through Wolverine,
/// asserted events out to the memory's stream, the snapshot read back through the reader, and
/// recall through the FTS5 index — the same end-to-end proof the repository handler gets.
/// </summary>
public class MemoryHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("memories");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<MemoryCommandResult> send<T>(T command) where T : class
        => _host.Bus.InvokeAsync<MemoryCommandResult>(command, ct);

    // Scope goes through as a MemoryScope and is spelled out to the command's two strings here,
    // so no test line pairs a named argument ending in "Key" with a quoted slug — gitleaks'
    // generic-api-key rule flags exactly that shape and fails the history scan on it.
    private Task<MemoryCommandResult> record(
        string id, string title, string body, string? kind = null, string[]? tags = null,
        MemoryScope? scope = null, bool immutable = false, string by = "agent-a")
        => send(new RecordMemory(id, title, body, kind, tags,
            scope?.Kind.ToString().ToLowerInvariant(), scope?.Key, null, null, immutable, by));

    private Task<IReadOnlyList<MemoryHit>> recall(string text, MemoryScope? scope = null, string[]? tags = null)
        => _host.MemorySearch.SearchAsync(new MemoryQuery(text, scope, tags), ct);

    [Fact]
    public async Task recording_lands_as_an_event_and_reads_back()
    {
        var result = await record("codegen-static", "Codegen is static in CI",
            "Wolverine codegen runs in Static mode on the build agents; Dynamic only locally.",
            kind: "convention", tags: ["Wolverine", " codegen "], scope: MemoryScope.Repository("jasperfx/wolverine"));

        result.Succeeded.ShouldBeTrue(string.Join("; ", result.Errors));
        result.EventsAppended.ShouldBe(1);

        var live = await _host.Memories.FindAsync("codegen-static", ct);
        live.ShouldNotBeNull();
        live.Id.ShouldBe("memory/codegen-static");
        live.Kind.ShouldBe(MemoryKind.Convention);
        live.Tags.ShouldBe(["wolverine", "codegen"]);
        live.TagsText.ShouldBe("wolverine codegen");
        live.Scope.ShouldBe(MemoryScope.Repository("jasperfx/wolverine"));
        live.ScopePath.ShouldBe("repository/jasperfx/wolverine");
        live.Source.ShouldBe("agent");
        live.LastChangedBy.ShouldBe("agent-a");
        live.Version.ShouldBe(1);
    }

    [Fact]
    public async Task recording_refuses_by_name()
    {
        (await record("Bad Id", "t", "b")).Errors.ShouldContain(e => e.Contains("must be lower-case"));
        (await record("ok", "", "b")).Errors.ShouldContain("a memory needs a title");
        (await record("ok", "t", "")).Errors.ShouldContain("a memory needs a body");
        (await record("ok", "t", "b", kind: "poem")).Errors.ShouldContain(e => e.StartsWith("kind 'poem'"));
        (await record("ok", "t", "b", scope: new MemoryScope(MemoryScopeKind.Repository, null))).Errors.ShouldContain(e => e.Contains("needs a key"));
        (await record("ok", "t", "b", scope: new MemoryScope(MemoryScopeKind.Global, "x"))).Errors.ShouldContain("a global memory takes no scope key");
        (await record("ok", "t", "b", by: "")).Errors.ShouldContain("'by' (who is asserting) is required");
        (await send(new RecordMemory("ok", "t", "b", null, null, null, null, 1.5, null, false, "a")))
            .Errors.ShouldContain("confidence must be between 0 and 1");

        (await record("ok", "t", "b")).Succeeded.ShouldBeTrue();
        (await record("ok", "t", "b")).Errors.ShouldContain(e => e.Contains("already exists"));
    }

    [Fact]
    public async Task revising_keeps_every_version_on_the_stream()
    {
        await record("m", "Title one", "Body one");

        (await send(new ReviseMemory("m", null, "Body two", null, null, null, "typo", "agent-b"))).EventsAppended.ShouldBe(1);
        // Nothing changed: nothing appended.
        (await send(new ReviseMemory("m", null, "Body two", null, null, null, null, "agent-b"))).EventsAppended.ShouldBe(0);

        var live = await _host.Memories.FindAsync("m", ct);
        live!.Title.ShouldBe("Title one");
        live.Body.ShouldBe("Body two");
        live.LastChangedBy.ShouldBe("agent-b");
        live.Version.ShouldBe(2);

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(MemoryRecord.KeyFor("m"), token: ct);
        events.Count.ShouldBe(2);
        events[0].Data.ShouldBeOfType<MemoryRecorded>().Body.ShouldBe("Body one");
        events[1].Data.ShouldBeOfType<MemoryRevised>().Reason.ShouldBe("typo");
    }

    [Fact]
    public async Task an_immutable_memory_is_a_record_and_refuses_revision()
    {
        await record("incident", "Outage 2026-09-01", "Root cause: the listener held the lock.", immutable: true);

        var result = await send(new ReviseMemory("incident", "x", null, null, null, null, null, "agent-a"));

        result.Succeeded.ShouldBeFalse();
        result.Errors[0].ShouldContain("is a record, not a document");

        (await send(new ArchiveMemory("incident", "superseded", "agent-a"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task refiling_moves_the_scope_and_is_idempotent()
    {
        await record("m", "t", "b");

        (await send(new RefileMemory("m", "plan", "search-parity", "agent-a"))).EventsAppended.ShouldBe(1);
        (await send(new RefileMemory("m", "plan", "search-parity", "agent-a"))).EventsAppended.ShouldBe(0);
        (await send(new RefileMemory("m", "elsewhere", null, "agent-a"))).Succeeded.ShouldBeFalse();

        (await _host.Memories.FindAsync("m", ct))!.Scope.ShouldBe(MemoryScope.Plan("search-parity"));
    }

    [Fact]
    public async Task linking_needs_a_real_target_and_reads_from_both_ends()
    {
        await record("a", "A", "the general rule");
        await record("b", "B", "an example of the rule");

        (await send(new LinkMemories("b", "nope", "example-of", "agent-a"))).Errors.ShouldContain("no memory 'nope' to link to");
        (await send(new LinkMemories("b", "b", "example-of", "agent-a"))).Errors.ShouldContain("a memory cannot link to itself");
        (await send(new LinkMemories("b", "a", "Example-Of", "agent-a"))).EventsAppended.ShouldBe(1);
        (await send(new LinkMemories("b", "a", "example-of", "agent-a"))).EventsAppended.ShouldBe(0);

        var b = await _host.Memories.FindAsync("b", ct);
        b!.Links.ShouldHaveSingleItem().Relationship.ShouldBe("example-of");

        var backlinks = await _host.Memories.LinkedToAsync("a", ct);
        backlinks.ShouldHaveSingleItem().MemoryId.ShouldBe("b");
    }

    [Fact]
    public async Task archiving_hides_from_listing_and_recall_and_restoring_brings_it_back()
    {
        await record("m", "Fisher busy timeout", "Set busy_timeout before anything else takes a lock.");

        (await send(new ArchiveMemory("m", "stale", "agent-a"))).Succeeded.ShouldBeTrue();
        (await _host.Memories.ListAsync(new MemoryFilter(), ct)).ShouldBeEmpty();
        (await _host.Memories.ListAsync(new MemoryFilter(IncludeArchived: true), ct)).ShouldHaveSingleItem();
        (await recall("busy timeout")).ShouldBeEmpty();
        (await send(new ReviseMemory("m", "x", null, null, null, null, null, "agent-a"))).NotFound.ShouldBeTrue();

        (await send(new RestoreMemory("m", "agent-a"))).EventsAppended.ShouldBe(1);
        (await send(new RestoreMemory("m", "agent-a"))).EventsAppended.ShouldBe(0);
        (await recall("busy timeout")).ShouldHaveSingleItem().Memory.MemoryId.ShouldBe("m");
    }

    [Fact]
    public async Task listing_filters_by_scope_kind_and_tags()
    {
        await record("g1", "global", "b", kind: "reference", tags: ["x"]);
        await record("r1", "repo one", "b", kind: "gotcha", tags: ["x", "y"], scope: MemoryScope.Repository("o/r"));
        await record("r2", "repo two", "b", kind: "convention", tags: ["y"], scope: MemoryScope.Repository("o/r"));

        (await _host.Memories.ListAsync(new MemoryFilter(), ct)).Count.ShouldBe(3);
        (await _host.Memories.ListAsync(new MemoryFilter(Scope: MemoryScope.Repository("o/r")), ct)).Count.ShouldBe(2);
        (await _host.Memories.ListAsync(new MemoryFilter(Kind: MemoryKind.Gotcha), ct)).ShouldHaveSingleItem().MemoryId.ShouldBe("r1");
        (await _host.Memories.ListAsync(new MemoryFilter(Tags: ["x", "y"]), ct)).ShouldHaveSingleItem().MemoryId.ShouldBe("r1");
        (await _host.Memories.ListAsync(new MemoryFilter(PageSize: 2), ct)).Count.ShouldBe(2);
        (await _host.Memories.ListAsync(new MemoryFilter(Page: 2, PageSize: 2), ct)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task recall_is_lexical_over_title_body_and_tags_and_ranks_the_title_first()
    {
        await record("body-hit", "Unrelated title", "The daemon uses Solo mode because SQLite takes one writer.");
        await record("title-hit", "Solo daemon mode", "Fisher refuses HotCold.");
        await record("tag-hit", "Something else", "Nothing to see.", tags: ["solo", "daemon"]);
        await record("miss", "Rabbit topology", "Exchanges and queues.");

        var hits = await recall("solo daemon");

        hits.Select(h => h.Memory.MemoryId).ShouldBe(["title-hit", "tag-hit", "body-hit"]);
        hits[0].Rank.ShouldBe(1);
        hits[0].MatchedBy.ShouldBe(["lexical"]);
    }

    [Fact]
    public async Task recall_narrows_by_scope_and_tags_and_matches_prefixes()
    {
        await record("g", "Codegen guidance", "Static codegen in CI.", tags: ["codegen"]);
        await record("r", "Codegen for this repo", "Static codegen here too.", tags: ["codegen", "ci"],
            scope: MemoryScope.Repository("o/r"));

        (await recall("codegen")).Count.ShouldBe(2);
        (await recall("codegen", scope: MemoryScope.Repository("o/r"))).ShouldHaveSingleItem().Memory.MemoryId.ShouldBe("r");
        (await recall("codegen", tags: ["ci"])).ShouldHaveSingleItem().Memory.MemoryId.ShouldBe("r");
        // "codeg" is no whole word; the prefix search still lands it.
        (await recall("codeg")).Count.ShouldBe(2);
        (await recall("   ")).ShouldBeEmpty();
    }

    [Fact]
    public async Task a_word_finds_its_longer_forms_even_when_it_is_also_a_whole_word_somewhere()
    {
        // Seen on the memories screen: "wolverine" missed the WolverineFx memory, because
        // the prefix search only ran when the plain one found nothing — and "Wolverine docs" is a
        // whole-word hit.
        await record("whole", "Read the docs first", "The Wolverine docs cover this.");
        await record("longer", "Never bump one WolverineFx package alone", "Bump them together.");
        await record("miss", "Rabbit topology", "Exchanges and queues.");

        var hits = await recall("wolverine");

        // Both, and the whole word first: it is a prefix of itself, so both searches found it.
        hits.Select(h => h.Memory.MemoryId).ShouldBe(["whole", "longer"]);
        hits.ShouldAllBe(h => h.MatchedBy.SequenceEqual(new[] { "lexical" }));
    }

    [Fact]
    public async Task query_syntax_in_raw_text_is_read_as_text_by_the_prefix_search()
    {
        // The prefix search always runs now, so an agent's raw text always reaches it.
        await record("m", "Fisher is the SQLite store", "An embedded file database.");

        foreach (var raw in new[] { "sqlite & | ! (", "fisher:*", "'store'", "<-> sqlite", "\"sqlite", "NEAR(sqlite", "sqlite OR", "-sqlite", "sql*" })
        {
            await Should.NotThrowAsync(() => recall(raw), raw);
        }

        // And the words in it still count.
        (await recall("sqlite & (")).ShouldHaveSingleItem().Memory.MemoryId.ShouldBe("m");
    }

    [Fact]
    public async Task a_repository_note_is_also_a_memory_with_repository_scope()
    {
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(
            new RegisterRepository("jasperfx/marten", null, "Postgres store", "agent-a"), ct);

        var noted = await _host.Bus.InvokeAsync<RepositoryCommandResult>(
            new AddRepositoryNote("jasperfx/marten", "## Migrations\nAlways run db-assert before db-apply.", "agent-a"), ct);
        noted.Succeeded.ShouldBeTrue();

        // The repository's own stream is unchanged in shape...
        var repo = (await _host.Repositories.LoadAsync(ct)).Find("jasperfx/marten");
        repo!.Notes.ShouldHaveSingleItem().Markdown.ShouldStartWith("## Migrations");

        // ...and the same transaction started a memory recall can find.
        var memory = await _host.Memories.FindAsync(RepositoryHandler.MemoryIdForNote("jasperfx/marten", 1), ct);
        memory.ShouldNotBeNull();
        memory.Title.ShouldBe("Migrations");
        memory.Kind.ShouldBe(MemoryKind.Convention);
        memory.Source.ShouldBe("repository-note");
        memory.Scope.ShouldBe(MemoryScope.Repository("jasperfx/marten"));
        memory.Tags.ShouldBe(["repository-note"]);

        (await recall("db-assert", MemoryScope.Repository("jasperfx/marten"))).ShouldHaveSingleItem();
    }
}
