using Fisher;
using Shouldly;
using CritterStack.Coordination.Repositories;

namespace CritterStack.Tests;

/// <summary>
/// The repository knowledge-base decisions against the REAL coordination store: commands in
/// through Wolverine, asserted events out to the repo's stream, the snapshot read back through
/// the reader — the same end-to-end proof the plan and claim handlers get.
/// </summary>
public class RepositoryHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("repositories");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private Task<RepositoryCommandResult> send<T>(T command) where T : class
        => _host.Bus.InvokeAsync<RepositoryCommandResult>(command, TestContext.Current.CancellationToken);

    private async Task<RepositoryRecord?> find(string slug = "jasperfx/wolverine")
        => (await _host.Repositories.LoadAsync(TestContext.Current.CancellationToken)).Find(slug);

    private Task<RepositoryCommandResult> register(string slug = "jasperfx/wolverine")
        => send(new RegisterRepository(slug, null, "The mediator that isn't", "agent-a"));

    [Fact]
    public async Task registering_lands_as_an_event_and_reads_back()
    {
        var result = await register();

        result.Succeeded.ShouldBeTrue();
        result.Repository!.Host.ShouldBe("github.com");

        var live = await find();
        live.ShouldNotBeNull();
        live.Slug.ShouldBe("jasperfx/wolverine");
        live.Description.ShouldBe("The mediator that isn't");

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(
            RepositoryRecord.KeyFor("jasperfx/wolverine"), token: TestContext.Current.CancellationToken);
        events.Select(x => x.Data.GetType()).ShouldBe([typeof(RepositoryRegistered)]);
    }

    [Fact]
    public async Task a_slug_that_is_not_owner_name_is_refused()
    {
        (await send(new RegisterRepository("wolverine", null, null, "agent-a"))).Succeeded.ShouldBeFalse();
        (await send(new RegisterRepository("a/b#1", null, null, "agent-a"))).Succeeded.ShouldBeFalse();
        (await send(new RegisterRepository("a / b", null, null, "agent-a"))).Succeeded.ShouldBeFalse();
    }

    [Fact]
    public async Task registering_twice_is_refused_and_describe_merges()
    {
        await register();
        (await register()).Succeeded.ShouldBeFalse();

        var described = await send(new DescribeRepository("jasperfx/wolverine", null, "main", "agent-b"));
        described.Succeeded.ShouldBeTrue();

        var live = await find();
        live!.DefaultBranch.ShouldBe("main");
        // Merge, not replace: the description survived a describe that did not mention it.
        live.Description.ShouldBe("The mediator that isn't");

        // Describing what is already true appends nothing.
        (await send(new DescribeRepository("jasperfx/wolverine", null, "main", "agent-b")))
            .EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task package_declarations_accrete_idempotently_and_retract_from_both_sides()
    {
        await register();

        (await send(new DeclareRepositoryPackage("jasperfx/wolverine", "WolverineFx", "publishes", "agent-a")))
            .EventsAppended.ShouldBe(1);
        (await send(new DeclareRepositoryPackage("jasperfx/wolverine", "WolverineFx", "publishes", "agent-a")))
            .EventsAppended.ShouldBe(0);
        (await send(new DeclareRepositoryPackage("jasperfx/wolverine", "JasperFx.Events", "consumes", "agent-a")))
            .EventsAppended.ShouldBe(1);
        (await send(new DeclareRepositoryPackage("jasperfx/wolverine", "X", "published", "agent-a")))
            .Succeeded.ShouldBeFalse();

        var live = await find();
        live!.Publishes.ShouldBe(["WolverineFx"]);
        live.Consumes.ShouldBe(["JasperFx.Events"]);

        (await send(new RetractRepositoryPackage("jasperfx/wolverine", "WolverineFx", "agent-a")))
            .EventsAppended.ShouldBe(1);
        (await find())!.Publishes.ShouldBeEmpty();
    }

    [Fact]
    public async Task ci_and_dependency_declarations_behave_the_same_way()
    {
        await register();

        (await send(new DeclareRepositoryCi("jasperfx/wolverine", "build-and-test", "agent-a")))
            .EventsAppended.ShouldBe(1);
        (await send(new DeclareRepositoryCi("jasperfx/wolverine", "build-and-test", "agent-a")))
            .EventsAppended.ShouldBe(0);

        (await send(new DeclareRepositoryDependency(
                "jasperfx/wolverine", "jasperfx/marten", "consumes the store", "agent-a")))
            .EventsAppended.ShouldBe(1);
        // A repository cannot depend on itself.
        (await send(new DeclareRepositoryDependency("jasperfx/wolverine", "jasperfx/wolverine", null, "agent-a")))
            .Succeeded.ShouldBeFalse();

        var live = await find();
        live!.CiWorkflows.ShouldBe(["build-and-test"]);
        live.DependsOn["jasperfx/marten"].ShouldBe("consumes the store");
    }

    [Fact]
    public async Task notes_are_append_only_memories_with_provenance()
    {
        await register();

        (await send(new AddRepositoryNote("jasperfx/wolverine", "## Codegen\nStatic in CI.", "agent-a")))
            .Succeeded.ShouldBeTrue();
        (await send(new AddRepositoryNote("jasperfx/wolverine", "Second note.", "agent-b")))
            .Succeeded.ShouldBeTrue();
        (await send(new AddRepositoryNote("jasperfx/wolverine", "  ", "agent-b"))).Succeeded.ShouldBeFalse();

        var live = await find();
        live!.Notes.Count.ShouldBe(2);
        live.Notes[0].By.ShouldBe("agent-a");
        live.Notes[1].Markdown.ShouldBe("Second note.");
    }

    [Fact]
    public async Task archiving_removes_from_the_active_set_but_keeps_the_stream()
    {
        await register();
        (await send(new ArchiveRepository("jasperfx/wolverine", "agent-a"))).Succeeded.ShouldBeTrue();

        (await find()).ShouldBeNull();
        // And every assertion against an archived repository answers not-found.
        (await send(new AddRepositoryNote("jasperfx/wolverine", "x", "agent-a"))).NotFound.ShouldBeTrue();

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(
            RepositoryRecord.KeyFor("jasperfx/wolverine"), token: TestContext.Current.CancellationToken);
        events.Count.ShouldBe(2);
    }

    [Fact]
    public async Task the_registry_resolves_an_issue_ref_to_its_repository()
    {
        await register();
        var registry = await _host.Repositories.LoadAsync(TestContext.Current.CancellationToken);

        registry.FindByRef("jasperfx/wolverine#1234")!.Slug.ShouldBe("jasperfx/wolverine");
        registry.FindByRef("jasperfx/wolverine")!.Slug.ShouldBe("jasperfx/wolverine");
        registry.FindByRef("nobody/nothing#1").ShouldBeNull();
    }
}
