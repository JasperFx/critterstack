using System.Text.Json;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Memories;

namespace CritterStack.Tests;

/// <summary>
/// The memory MCP surface over the real coordination store: the tools only relay, the handler
/// decides, the reader and the FTS5 search answer. Static calls with the host's services, the way
/// <see cref="ClaimToolsTests"/> drives the plan tools.
/// </summary>
public class MemoryToolsTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("memory-tools");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    // Scope goes through as a MemoryScope and is spelled out to the tool's two strings here, so
    // no test line pairs an argument named for a key with a quoted slug — gitleaks' generic-api-key
    // rule flags exactly that shape and fails the history scan on it.
    private async Task<JsonElement> record(
        string title, string body, string? id = null, string? kind = null, string[]? tags = null,
        MemoryScope? scope = null, bool immutable = false)
        => parse(await MemoryTools.RecordMemory(_host.Bus, title, body, "agent-a", id, kind, tags,
            scope?.Kind.ToString().ToLowerInvariant(), scope?.Key, null, immutable, ct));

    [Fact]
    public async Task record_mints_an_id_from_the_title_and_get_reads_it_back()
    {
        var recorded = await record("Codegen is static in CI", "Static on the build agents; Dynamic locally.",
            kind: "convention", tags: ["codegen"], scope: MemoryScope.Repository("jasperfx/wolverine"));

        recorded.GetProperty("changed").GetBoolean().ShouldBeTrue();
        var id = recorded.GetProperty("memory").GetProperty("id").GetString()!;
        id.ShouldStartWith("codegen-is-static-in-ci-");
        id.Length.ShouldBe("codegen-is-static-in-ci-".Length + 4);

        var got = parse(await MemoryTools.GetMemory(_host.Memories, _host.Store, id, cancellationToken: ct));
        got.GetProperty("memory").GetProperty("title").GetString().ShouldBe("Codegen is static in CI");
        got.GetProperty("memory").GetProperty("scope").GetString().ShouldBe("repository/jasperfx/wolverine");
        got.GetProperty("memory").GetProperty("kind").GetString().ShouldBe("convention");
        got.GetProperty("history").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task a_caller_supplied_id_is_kept_and_refusals_come_back_as_errors()
    {
        (await record("t", "b", id: "my-memory")).GetProperty("memory").GetProperty("id").GetString().ShouldBe("my-memory");

        var refused = await record("t", "b", id: "my-memory");
        refused.GetProperty("error").GetString().ShouldBe("refused");
        refused.GetProperty("errors")[0].GetString().ShouldContain("already exists");

        var badScope = parse(await MemoryTools.RecordMemory(_host.Bus, "t", "b", "agent-a", scope: "galaxy", cancellationToken: ct));
        badScope.GetProperty("errors")[0].GetString().ShouldContain("scope 'galaxy'");

        parse(await MemoryTools.GetMemory(_host.Memories, _host.Store, "nope", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("no memory 'nope'");
    }

    [Fact]
    public async Task recall_ranks_and_narrows_and_names_the_leg()
    {
        await record("Solo daemon mode", "Fisher refuses HotCold.", id: "title-hit", tags: ["daemon"]);
        await record("Unrelated", "The daemon runs Solo because SQLite has one writer.", id: "body-hit",
            scope: MemoryScope.Repository("o/r"));
        await record("Rabbit topology", "Exchanges and queues.", id: "miss");

        var hits = parse(await MemoryTools.Recall(_host.MemorySearch, "solo daemon", cancellationToken: ct)).GetProperty("hits");
        hits.GetArrayLength().ShouldBe(2);
        hits[0].GetProperty("memory").GetProperty("id").GetString().ShouldBe("title-hit");
        hits[0].GetProperty("rank").GetInt32().ShouldBe(1);
        hits[0].GetProperty("matchedBy")[0].GetString().ShouldBe("lexical");

        var scoped = parse(await MemoryTools.Recall(_host.MemorySearch, "solo daemon", "repository", "o/r", cancellationToken: ct));
        scoped.GetProperty("scope").GetString().ShouldBe("repository/o/r");
        scoped.GetProperty("hits").GetArrayLength().ShouldBe(1);

        parse(await MemoryTools.Recall(_host.MemorySearch, "solo daemon", tags: ["daemon"], cancellationToken: ct))
            .GetProperty("hits").GetArrayLength().ShouldBe(1);

        parse(await MemoryTools.Recall(_host.MemorySearch, "x", "repository", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("needs a key");
    }

    [Fact]
    public async Task revise_link_and_history_through_the_tools()
    {
        await record("Rule", "the general rule", id: "rule");
        await record("Example", "an example", id: "example");

        var revised = parse(await MemoryTools.ReviseMemory(_host.Bus, "rule", "agent-b", body: "the general rule, restated", reason: "clearer", cancellationToken: ct));
        revised.GetProperty("changed").GetBoolean().ShouldBeTrue();
        revised.GetProperty("memory").GetProperty("version").GetInt32().ShouldBe(2);

        parse(await MemoryTools.LinkMemories(_host.Bus, "example", "rule", "example-of", "agent-a", ct))
            .GetProperty("changed").GetBoolean().ShouldBeTrue();
        parse(await MemoryTools.LinkMemories(_host.Bus, "example", "ghost", "example-of", "agent-a", ct))
            .GetProperty("errors")[0].GetString().ShouldContain("no memory 'ghost'");

        var rule = parse(await MemoryTools.GetMemory(_host.Memories, _host.Store, "rule", includeHistory: true, ct));
        rule.GetProperty("linkedFrom")[0].GetProperty("memoryId").GetString().ShouldBe("example");
        rule.GetProperty("linkedFrom")[0].GetProperty("relationships")[0].GetString().ShouldBe("example-of");
        var history = rule.GetProperty("history");
        history.GetArrayLength().ShouldBe(2);
        history[0].GetProperty("type").GetString().ShouldBe("memory_recorded");
        history[1].GetProperty("type").GetString().ShouldBe("memory_revised");
        history[1].GetProperty("by").GetString().ShouldBe("agent-b");
        history[1].GetProperty("data").GetProperty("reason").GetString().ShouldBe("clearer");
    }

    [Fact]
    public async Task an_immutable_memory_refuses_revision_through_the_tool()
    {
        await record("Incident", "what happened", id: "incident", immutable: true);

        var refused = parse(await MemoryTools.ReviseMemory(_host.Bus, "incident", "agent-a", body: "x", cancellationToken: ct));
        refused.GetProperty("error").GetString().ShouldBe("refused");
        refused.GetProperty("errors")[0].GetString().ShouldContain("is a record, not a document");
    }

    [Fact]
    public async Task refile_archive_restore_and_list_through_the_tools()
    {
        await record("One", "b", id: "one", kind: "gotcha", tags: ["x"]);
        await record("Two", "b", id: "two", kind: "decision", tags: ["x", "y"]);

        parse(await MemoryTools.RefileMemory(_host.Bus, "one", "plan", "agent-a", "search-parity", ct))
            .GetProperty("memory").GetProperty("scope").GetString().ShouldBe("plan/search-parity");

        parse(await MemoryTools.ArchiveMemory(_host.Bus, "two", "agent-a", "stale", ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();

        var listed = parse(await MemoryTools.ListMemories(_host.Memories, cancellationToken: ct)).GetProperty("memories");
        listed.GetArrayLength().ShouldBe(1);
        listed[0].GetProperty("id").GetString().ShouldBe("one");

        parse(await MemoryTools.ListMemories(_host.Memories, includeArchived: true, cancellationToken: ct))
            .GetProperty("memories").GetArrayLength().ShouldBe(2);
        parse(await MemoryTools.ListMemories(_host.Memories, "plan", "search-parity", cancellationToken: ct))
            .GetProperty("memories").GetArrayLength().ShouldBe(1);
        parse(await MemoryTools.ListMemories(_host.Memories, kind: "how-to", cancellationToken: ct))
            .GetProperty("memories").GetArrayLength().ShouldBe(0);
        parse(await MemoryTools.ListMemories(_host.Memories, kind: "poem", cancellationToken: ct))
            .GetProperty("error").GetString().ShouldContain("kind 'poem'");

        parse(await MemoryTools.RestoreMemory(_host.Bus, "two", "agent-a", ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();
        parse(await MemoryTools.ListMemories(_host.Memories, tags: ["x", "y"], cancellationToken: ct))
            .GetProperty("memories")[0].GetProperty("id").GetString().ShouldBe("two");
    }

    [Fact]
    public void minted_ids_are_slugs_with_a_short_suffix()
    {
        var id = MemoryTools.MintId("  Hello, World! Ünicode & such  ");
        id.ShouldStartWith("hello-world-nicode-such-");
        id.Length.ShouldBe("hello-world-nicode-such-".Length + 4);

        MemoryTools.MintId("!!!").ShouldStartWith("memory-");
        MemoryTools.MintId(new string('a', 200)).Length.ShouldBe(60 + 5);
    }
}
