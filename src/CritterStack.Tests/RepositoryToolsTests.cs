using System.Text.Json;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Repositories;

namespace CritterStack.Tests;

/// <summary>
/// The repository MCP surface over the real coordination store: every assertion a command through
/// Wolverine to <see cref="RepositoryHandler"/>, every read from the snapshot, the tools only
/// relaying. The decisions themselves are pinned in <c>RepositoryHandlerTests</c>; this pins what
/// an agent reads back — <c>changed</c> / <c>eventsRecorded</c> on every assertion, the refusal
/// envelope, and the shapes of the two reads.
/// </summary>
public class RepositoryToolsTests : IAsyncLifetime
{
    private const string Slug = "JasperFx/wolverine";

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("repository-tools");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private async Task<JsonElement> register(string slug = Slug, string? description = "Messaging", string? host = null)
        => parse(await RepositoryTools.RegisterRepository(_host.Bus, slug, "agent-a", description, host, ct));

    private async Task<JsonElement> get(string slug = Slug)
        => parse(await RepositoryTools.GetRepository(_host.Repositories, slug, ct));

    private static void shouldHaveChanged(JsonElement result, int events = 1)
    {
        result.TryGetProperty("error", out _).ShouldBeFalse(result.ToString());
        result.GetProperty("changed").GetBoolean().ShouldBeTrue();
        result.GetProperty("eventsRecorded").GetInt32().ShouldBe(events);
    }

    private static void shouldBeANoOp(JsonElement result)
    {
        result.TryGetProperty("error", out _).ShouldBeFalse(result.ToString());
        result.GetProperty("changed").GetBoolean().ShouldBeFalse();
        result.GetProperty("eventsRecorded").GetInt32().ShouldBe(0);
    }

    private static void shouldBeRefused(JsonElement result, string containing)
    {
        result.GetProperty("error").GetString().ShouldBe("refused");
        result.GetProperty("errors").EnumerateArray().Select(x => x.GetString()).ShouldContain(x => x!.Contains(containing));
    }

    private static void shouldBeNoSuchRepository(JsonElement result)
    {
        result.GetProperty("error").GetString().ShouldBe("no such repository");
        result.GetProperty("errors")[0].GetString().ShouldContain("list_repositories shows what exists");
    }

    private static string[] strings(JsonElement array) => array.EnumerateArray().Select(x => x.GetString()!).ToArray();

    private async Task<int> eventCount(string slug = Slug)
    {
        await using var session = _host.Store.QuerySession();
        return (await session.Events.FetchStreamAsync(RepositoryRecord.KeyFor(slug), token: ct)).Count;
    }

    // ------------------------------------------------------------------------------------------
    // register_repository / get_repository / list_repositories
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task register_answers_with_the_record_it_made_and_get_reads_it_back()
    {
        var registered = await register();
        shouldHaveChanged(registered);
        var repository = registered.GetProperty("repository");
        repository.GetProperty("slug").GetString().ShouldBe(Slug);
        repository.GetProperty("host").GetString().ShouldBe("github.com");
        repository.GetProperty("lastChangedBy").GetString().ShouldBe("agent-a");

        var read = await get();
        read.GetProperty("slug").GetString().ShouldBe(Slug);
        read.GetProperty("description").GetString().ShouldBe("Messaging");
        read.GetProperty("defaultBranch").ValueKind.ShouldBe(JsonValueKind.Null);
        read.GetProperty("notes").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task register_keeps_a_host_it_is_given()
        => (await register("acme/thing", host: "gitlab.acme.dev"))
            .GetProperty("repository").GetProperty("host").GetString().ShouldBe("gitlab.acme.dev");

    [Fact]
    public async Task registering_twice_is_refused_and_appends_nothing()
    {
        await register();

        shouldBeRefused(await register(description: "Something else"), "already exists");

        (await get()).GetProperty("description").GetString().ShouldBe("Messaging");
        (await eventCount()).ShouldBe(1);
    }

    [Fact]
    public async Task a_slug_that_is_not_owner_name_is_refused_by_the_tool()
    {
        shouldBeRefused(await register("wolverine"), "must look like owner/name");
        shouldBeRefused(await register("JasperFx/wolverine#12"), "must look like owner/name");

        parse(await RepositoryTools.ListRepositories(_host.Repositories, ct)).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task registering_with_no_agent_is_refused()
        => shouldBeRefused(parse(await RepositoryTools.RegisterRepository(_host.Bus, Slug, " ", cancellationToken: ct)),
            "'by' (who is asserting) is required");

    [Fact]
    public async Task get_names_the_tool_that_lists_what_exists_for_an_unknown_slug()
        => (await get("JasperFx/nowhere")).GetProperty("error").GetString()
            .ShouldBe("no repository 'JasperFx/nowhere' — register it with register_repository first; list_repositories shows what exists");

    [Fact]
    public async Task list_summarizes_every_active_repository_in_slug_order_with_a_note_count()
    {
        await register("JasperFx/wolverine");
        await register("JasperFx/marten");
        await RepositoryTools.DeclareRepositoryDependency(_host.Bus, "JasperFx/wolverine", "JasperFx/marten", "agent-a", "the store", ct);
        await RepositoryTools.AddRepositoryNote(_host.Bus, "JasperFx/wolverine", "One.", "agent-a", ct);
        await RepositoryTools.AddRepositoryNote(_host.Bus, "JasperFx/wolverine", "Two.", "agent-a", ct);

        var list = parse(await RepositoryTools.ListRepositories(_host.Repositories, ct));

        list.EnumerateArray().Select(x => x.GetProperty("slug").GetString()).ShouldBe(["JasperFx/marten", "JasperFx/wolverine"]);
        var wolverine = list[1];
        wolverine.GetProperty("notes").GetInt32().ShouldBe(2);
        // The summary names dependencies by slug alone; the reason is get_repository's.
        strings(wolverine.GetProperty("dependsOn")).ShouldBe(["JasperFx/marten"]);
        list[0].GetProperty("notes").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task list_is_an_empty_array_when_nothing_is_registered()
        => parse(await RepositoryTools.ListRepositories(_host.Repositories, ct)).GetArrayLength().ShouldBe(0);

    // ------------------------------------------------------------------------------------------
    // describe_repository
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task describe_merges_and_omitted_values_keep_their_current_value()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-b", defaultBranch: "main", cancellationToken: ct)));
        var read = await get();
        read.GetProperty("description").GetString().ShouldBe("Messaging");
        read.GetProperty("defaultBranch").GetString().ShouldBe("main");
        read.GetProperty("lastChangedBy").GetString().ShouldBe("agent-b");

        shouldHaveChanged(parse(await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-b", description: "The bus", cancellationToken: ct)));
        read = await get();
        read.GetProperty("description").GetString().ShouldBe("The bus");
        read.GetProperty("defaultBranch").GetString().ShouldBe("main");
    }

    [Fact]
    public async Task describing_with_the_values_already_on_record_or_with_nothing_appends_nothing()
    {
        await register();
        await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-a", defaultBranch: "main", cancellationToken: ct);

        shouldBeANoOp(parse(await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-b", "Messaging", "main", ct)));
        shouldBeANoOp(parse(await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-b", cancellationToken: ct)));
        // Blank is "keep it", not "clear it".
        shouldBeANoOp(parse(await RepositoryTools.DescribeRepository(_host.Bus, Slug, "agent-b", "  ", "", ct)));

        (await eventCount()).ShouldBe(2);
        (await get()).GetProperty("lastChangedBy").GetString().ShouldBe("agent-a");
    }

    [Fact]
    public async Task describing_an_unknown_repository_answers_no_such_repository()
        => shouldBeNoSuchRepository(parse(await RepositoryTools.DescribeRepository(_host.Bus, "JasperFx/nowhere", "agent-a", "x", cancellationToken: ct)));

    // ------------------------------------------------------------------------------------------
    // declare_repository_package / retract_repository_package
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task packages_are_declared_once_per_role_and_redeclaring_appends_nothing()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "WolverineFx", "publishes", "agent-a", ct)));
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "Marten", "consumes", "agent-a", ct)));
        shouldBeANoOp(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "WolverineFx", "publishes", "agent-b", ct)));
        shouldBeANoOp(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "Marten", "consumes", "agent-b", ct)));

        var read = await get();
        strings(read.GetProperty("publishes")).ShouldBe(["WolverineFx"]);
        strings(read.GetProperty("consumes")).ShouldBe(["Marten"]);
        (await eventCount()).ShouldBe(3);
    }

    [Fact]
    public async Task a_package_role_that_is_neither_publishes_nor_consumes_is_refused()
    {
        await register();

        shouldBeRefused(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "WolverineFx", "publish", "agent-a", ct)),
            "role 'publish' must be 'publishes' or 'consumes'");
        shouldBeRefused(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, " ", "publishes", "agent-a", ct)),
            "packageId is required");

        (await eventCount()).ShouldBe(1);
    }

    [Fact]
    public async Task retracting_a_package_removes_it_from_both_lists_and_retracting_an_unknown_one_is_a_no_op()
    {
        await register();
        await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "JasperFx", "publishes", "agent-a", ct);
        await RepositoryTools.DeclareRepositoryPackage(_host.Bus, Slug, "JasperFx", "consumes", "agent-a", ct);

        var retracted = parse(await RepositoryTools.RetractRepositoryPackage(_host.Bus, Slug, "JasperFx", "agent-a", ct));
        shouldHaveChanged(retracted);
        retracted.GetProperty("repository").GetProperty("publishes").GetArrayLength().ShouldBe(0);
        retracted.GetProperty("repository").GetProperty("consumes").GetArrayLength().ShouldBe(0);

        shouldBeANoOp(parse(await RepositoryTools.RetractRepositoryPackage(_host.Bus, Slug, "JasperFx", "agent-a", ct)));
        shouldBeANoOp(parse(await RepositoryTools.RetractRepositoryPackage(_host.Bus, Slug, "NeverDeclared", "agent-a", ct)));
    }

    [Fact]
    public async Task package_assertions_against_an_unknown_repository_answer_no_such_repository()
    {
        shouldBeNoSuchRepository(parse(await RepositoryTools.DeclareRepositoryPackage(_host.Bus, "JasperFx/nowhere", "X", "publishes", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.RetractRepositoryPackage(_host.Bus, "JasperFx/nowhere", "X", "agent-a", ct)));
    }

    // ------------------------------------------------------------------------------------------
    // declare_repository_ci / retract_repository_ci
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ci_workflows_accrete_idempotently_and_retract()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, Slug, "build-and-test", "agent-a", ct)));
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, Slug, "docs", "agent-a", ct)));
        shouldBeANoOp(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, Slug, "build-and-test", "agent-b", ct)));
        strings((await get()).GetProperty("ciWorkflows")).ShouldBe(["build-and-test", "docs"]);

        var retracted = parse(await RepositoryTools.RetractRepositoryCi(_host.Bus, Slug, "docs", "agent-a", ct));
        shouldHaveChanged(retracted);
        strings(retracted.GetProperty("repository").GetProperty("ciWorkflows")).ShouldBe(["build-and-test"]);

        shouldBeANoOp(parse(await RepositoryTools.RetractRepositoryCi(_host.Bus, Slug, "docs", "agent-a", ct)));
    }

    [Fact]
    public async Task a_blank_ci_workflow_is_refused_and_an_unknown_repository_is_not_found()
    {
        await register();

        shouldBeRefused(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, Slug, " ", "agent-a", ct)), "workflow is required");
        shouldBeNoSuchRepository(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, "JasperFx/nowhere", "ci", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.RetractRepositoryCi(_host.Bus, "JasperFx/nowhere", "ci", "agent-a", ct)));
    }

    // ------------------------------------------------------------------------------------------
    // declare_repository_gate / retract_repository_gate
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task a_gate_redeclared_exactly_appends_nothing_and_redeclared_differently_replaces_it()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryGate(
            _host.Bus, Slug, "CommitGate", "./build.sh CommitGate", "agent-a", ["unit tests", "codegen drift"], cancellationToken: ct)));
        shouldBeANoOp(parse(await RepositoryTools.DeclareRepositoryGate(
            _host.Bus, Slug, "CommitGate", "./build.sh CommitGate", "agent-b", ["unit tests", "codegen drift"], cancellationToken: ct)));
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryGate(
            _host.Bus, Slug, "CommitGate", "./build.sh CommitGate", "agent-b", ["unit tests"], cancellationToken: ct)));

        var gate = (await _host.Repositories.LoadAsync(ct)).Find(Slug)!.Gates.ShouldHaveSingleItem();
        gate.Composes.ShouldBe(["unit tests"]);
    }

    [Fact]
    public async Task a_gate_with_no_name_or_no_command_is_refused_with_both_reasons()
    {
        await register();

        var refused = parse(await RepositoryTools.DeclareRepositoryGate(_host.Bus, Slug, " ", "", "agent-a", cancellationToken: ct));
        shouldBeRefused(refused, "name is required");
        shouldBeRefused(refused, "command (what an agent runs) is required");
    }

    [Fact]
    public async Task retracting_a_gate_removes_it_and_retracting_an_unknown_gate_is_a_no_op()
    {
        await register();
        await RepositoryTools.DeclareRepositoryGate(_host.Bus, Slug, "CommitGate", "./build.sh CommitGate", "agent-a", cancellationToken: ct);

        shouldHaveChanged(parse(await RepositoryTools.RetractRepositoryGate(_host.Bus, Slug, "CommitGate", "agent-a", ct)));
        (await _host.Repositories.LoadAsync(ct)).Find(Slug)!.Gates.ShouldBeEmpty();

        shouldBeANoOp(parse(await RepositoryTools.RetractRepositoryGate(_host.Bus, Slug, "CommitGate", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.RetractRepositoryGate(_host.Bus, "JasperFx/nowhere", "CommitGate", "agent-a", ct)));
    }

    [Fact]
    public async Task get_repository_shows_the_gates_declare_repository_gate_recorded()
    {
        await register();
        await RepositoryTools.DeclareRepositoryGate(_host.Bus, Slug, "CommitGate", "./build.sh CommitGate", "agent-a", ["unit tests"], cancellationToken: ct);

        var gates = (await get()).GetProperty("gates");
        gates.GetArrayLength().ShouldBe(1);
        gates[0].GetProperty("command").GetString().ShouldBe("./build.sh CommitGate");
    }

    // ------------------------------------------------------------------------------------------
    // declare_repository_dependency / retract_repository_dependency
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task a_dependency_carries_its_reason_and_redeclaring_it_unchanged_appends_nothing()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-a", "the store", ct)));
        shouldBeANoOp(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-b", "the store", ct)));

        // A new reason is news, and replaces the old one.
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-b", "the event store", ct)));

        var dependsOn = (await get()).GetProperty("dependsOn");
        dependsOn.GetArrayLength().ShouldBe(1);
        dependsOn[0].GetProperty("repository").GetString().ShouldBe("JasperFx/marten");
        dependsOn[0].GetProperty("value").GetString().ShouldBe("the event store");
    }

    [Fact]
    public async Task a_dependency_need_not_be_registered_and_a_cycle_is_deliberately_not_refused()
    {
        await register("JasperFx/wolverine");
        await register("JasperFx/marten");

        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, "JasperFx/wolverine", "JasperFx/marten", "agent-a", cancellationToken: ct)));
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, "JasperFx/marten", "JasperFx/wolverine", "agent-a", cancellationToken: ct)));
        // Nobody registered JasperFx/unregistered; it is still a fact critterstack was told.
        shouldHaveChanged(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, "JasperFx/marten", "JasperFx/unregistered", "agent-a", cancellationToken: ct)));

        strings(parse(await RepositoryTools.ListRepositories(_host.Repositories, ct))[0].GetProperty("dependsOn"))
            .ShouldBe(["JasperFx/unregistered", "JasperFx/wolverine"]);
    }

    [Fact]
    public async Task a_dependency_on_itself_or_on_something_that_is_not_owner_name_is_refused()
    {
        await register();

        shouldBeRefused(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, Slug, "agent-a", cancellationToken: ct)),
            "cannot depend on itself");
        shouldBeRefused(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, "marten", "agent-a", cancellationToken: ct)),
            "must look like owner/name");

        (await eventCount()).ShouldBe(1);
    }

    [Fact]
    public async Task retracting_a_dependency_removes_it_and_retracting_an_unknown_one_is_a_no_op()
    {
        await register();
        await RepositoryTools.DeclareRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-a", cancellationToken: ct);

        var retracted = parse(await RepositoryTools.RetractRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-a", ct));
        shouldHaveChanged(retracted);
        retracted.GetProperty("repository").GetProperty("dependsOn").GetArrayLength().ShouldBe(0);

        shouldBeANoOp(parse(await RepositoryTools.RetractRepositoryDependency(_host.Bus, Slug, "JasperFx/marten", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.DeclareRepositoryDependency(_host.Bus, "JasperFx/nowhere", "JasperFx/marten", "agent-a", cancellationToken: ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.RetractRepositoryDependency(_host.Bus, "JasperFx/nowhere", "JasperFx/marten", "agent-a", ct)));
    }

    // ------------------------------------------------------------------------------------------
    // add_repository_note
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task a_note_is_appended_every_time_even_when_its_text_repeats()
    {
        await register();

        shouldHaveChanged(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Static codegen in CI.", "agent-a", ct)));
        shouldHaveChanged(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Static codegen in CI.", "agent-b", ct)));

        var notes = (await get()).GetProperty("notes");
        notes.GetArrayLength().ShouldBe(2);
        notes[0].GetProperty("by").GetString().ShouldBe("agent-a");
        notes[1].GetProperty("by").GetString().ShouldBe("agent-b");
        notes[1].GetProperty("markdown").GetString().ShouldBe("Static codegen in CI.");
    }

    [Fact]
    public async Task a_note_is_also_a_repository_scoped_memory_under_its_deterministic_id_in_the_same_transaction()
    {
        await register();

        await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "## Codegen\nStatic in CI, Dynamic in host tests.", "agent-a", ct);
        await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Second note.", "agent-b", ct);

        RepositoryHandler.MemoryIdForNote(Slug, 1).ShouldBe("note-jasperfx--wolverine-1");

        var first = (await _host.Memories.FindAsync("note-jasperfx--wolverine-1", ct)).ShouldNotBeNull();
        first.Scope.ShouldBe(MemoryScope.Repository(Slug));
        first.ScopePath.ShouldBe("repository/JasperFx/wolverine");
        first.Title.ShouldBe("Codegen");
        first.Body.ShouldBe("## Codegen\nStatic in CI, Dynamic in host tests.");
        first.Source.ShouldBe("repository-note");
        first.Tags.ShouldBe(["repository-note"]);
        first.LastChangedBy.ShouldBe("agent-a");

        var second = (await _host.Memories.FindAsync("note-jasperfx--wolverine-2", ct)).ShouldNotBeNull();
        second.Body.ShouldBe("Second note.");
        second.LastChangedBy.ShouldBe("agent-b");

        (await _host.Memories.ListAsync(new MemoryFilter(Scope: MemoryScope.Repository(Slug)), ct)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task a_refused_note_records_no_memory_either()
    {
        await register();

        shouldBeRefused(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "   ", "agent-a", ct)), "a note needs a body");
        shouldBeRefused(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Body.", " ", ct)), "'by' (who is asserting) is required");
        shouldBeNoSuchRepository(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, "JasperFx/nowhere", "Body.", "agent-a", ct)));

        (await get()).GetProperty("notes").GetArrayLength().ShouldBe(0);
        (await _host.Memories.ListAsync(new MemoryFilter(), ct)).ShouldBeEmpty();
        (await _host.Memories.FindAsync("note-jasperfx--nowhere-1", ct)).ShouldBeNull();
    }

    [Fact]
    public async Task notes_on_two_repositories_mint_distinct_memories()
    {
        await register("JasperFx/wolverine");
        await register("JasperFx/marten");

        await RepositoryTools.AddRepositoryNote(_host.Bus, "JasperFx/wolverine", "Wolverine note.", "agent-a", ct);
        await RepositoryTools.AddRepositoryNote(_host.Bus, "JasperFx/marten", "Marten note.", "agent-a", ct);

        (await _host.Memories.FindAsync("note-jasperfx--wolverine-1", ct))!.Body.ShouldBe("Wolverine note.");
        (await _host.Memories.FindAsync("note-jasperfx--marten-1", ct))!.Body.ShouldBe("Marten note.");
    }

    [Fact]
    public async Task notes_on_two_repositories_whose_slugs_flatten_alike_mint_distinct_memories()
    {
        await register("jasper-fx/marten");
        await register("jasper/fx-marten");

        shouldHaveChanged(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, "jasper-fx/marten", "First repository.", "agent-a", ct)));
        shouldHaveChanged(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, "jasper/fx-marten", "Second repository.", "agent-a", ct)));

        (await get("jasper/fx-marten")).GetProperty("notes").GetArrayLength().ShouldBe(1);
        var memories = await _host.Memories.ListAsync(new MemoryFilter(), ct);
        memories.Select(x => x.Body).ShouldBe(["First repository.", "Second repository."], ignoreOrder: true);
    }

    [Fact]
    public async Task case_never_splits_one_repository_into_two()
    {
        await register("JasperFx/Marten");

        // GitHub's own rule, and the one key everything joins on.
        shouldBeRefused(parse(await RepositoryTools.RegisterRepository(_host.Bus, "jasperfx/marten", "agent-a", cancellationToken: ct)),
            "repository 'JasperFx/Marten' is already registered");
        parse(await RepositoryTools.ListRepositories(_host.Repositories, ct)).GetArrayLength().ShouldBe(1);

        // A read finds it whatever the case.
        (await get("jasperfx/marten")).GetProperty("slug").GetString().ShouldBe("JasperFx/Marten");
    }

    [Fact]
    public async Task an_owner_with_a_double_hyphen_is_refused_because_github_never_allows_one()
    {
        shouldBeRefused(parse(await RepositoryTools.RegisterRepository(_host.Bus, "jasper--fx/marten", "agent-a", cancellationToken: ct)),
            "an owner never contains '--'");
    }

    [Theory]
    [InlineData("jasper-fx/marten", "note-jasper-fx--marten-1")]
    [InlineData("jasper/fx-marten", "note-jasper--fx-marten-1")]
    [InlineData("JasperFx/Marten", "note-jasperfx--marten-1")]
    public void a_notes_memory_id_keeps_owner_and_name_apart(string slug, string id)
    {
        RepositoryHandler.MemoryIdForNote(slug, 1).ShouldBe(id);
    }

    // ------------------------------------------------------------------------------------------
    // archive_repository
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task archiving_takes_a_repository_out_of_every_read_and_keeps_its_stream_and_its_note_memories()
    {
        await register();
        await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Remember me.", "agent-a", ct);

        shouldHaveChanged(parse(await RepositoryTools.ArchiveRepository(_host.Bus, Slug, "agent-b", ct)));

        parse(await RepositoryTools.ListRepositories(_host.Repositories, ct)).GetArrayLength().ShouldBe(0);
        (await get()).GetProperty("error").GetString().ShouldContain("no repository");
        (await eventCount()).ShouldBe(3);

        // The note's memory is its own stream, and archiving the repository does not touch it.
        (await _host.Memories.FindAsync("note-jasperfx--wolverine-1", ct))!.Archived.ShouldBeFalse();
    }

    [Fact]
    public async Task an_archived_repository_takes_no_more_assertions_and_cannot_be_archived_again()
    {
        await register();
        await RepositoryTools.ArchiveRepository(_host.Bus, Slug, "agent-a", ct);

        shouldBeNoSuchRepository(parse(await RepositoryTools.ArchiveRepository(_host.Bus, Slug, "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.DeclareRepositoryCi(_host.Bus, Slug, "ci", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.AddRepositoryNote(_host.Bus, Slug, "Late.", "agent-a", ct)));
        shouldBeNoSuchRepository(parse(await RepositoryTools.ArchiveRepository(_host.Bus, "JasperFx/nowhere", "agent-a", ct)));

        (await eventCount()).ShouldBe(2);
    }
}
