using Fisher;
using Shouldly;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// — the declaration decisions against the REAL coordination store: commands in through
/// Wolverine, events out to the declaration's stream, and the merged roster read back through the
/// reader. What these pin that the pure tests cannot: the stream really is the record, and a
/// heartbeat really does not grow it.
/// </summary>
public class AgentDeclarationHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("declarations");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<DeclarationResult> declare(string agent = "codex", string? activity = "writing tests", double leaseMinutes = 10)
        => _host.Bus.InvokeAsync<DeclarationResult>(new DeclareAgent(
            "s-remote", agent, "buildbox", "/code/critterstack", "JasperFx/critterstack", "main", "build ", activity,
            TimeSpan.FromMinutes(leaseMinutes)), ct);

    private Task<DeclarationResult> report(string agent = "codex", string? activity = null)
        => _host.Bus.InvokeAsync<DeclarationResult>(
            new ReportAgentActivity("s-remote", agent, activity, TimeSpan.FromMinutes(10)), ct);

    private async Task<Type[]> stream()
    {
        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(AgentDeclaration.KeyFor("s-remote"), token: ct);
        return events.Select(x => x.Data.GetType()).ToArray();
    }

    [Fact]
    public async Task a_declaration_lands_as_an_event_and_puts_the_agent_on_the_roster()
    {
        var result = await declare();

        result.Succeeded.ShouldBeTrue();
        result.Appended.ShouldBeTrue();
        (await stream()).ShouldBe([typeof(AgentDeclared)]);

        var stores = await _host.Reader.LoadAsync(ct);
        var session = stores.Sessions.Find("s-remote").ShouldNotBeNull();
        session.Provenance.ShouldBe(SessionProvenance.Declared);
        session.State.ShouldBe(SessionStates.Running);
        session.Tree.ShouldBe("buildbox:/code/critterstack");
        stores.Declarations.Find("s-remote")!.Intent.ShouldBe("build ");
    }

    [Fact]
    public async Task a_heartbeat_inside_the_lease_records_nothing_and_a_new_activity_does()
    {
        await declare();

        // The same declaration again, and a bare report: both are heartbeats with most of the lease left.
        (await declare()).Appended.ShouldBeFalse();
        (await report()).Appended.ShouldBeFalse();
        (await stream()).ShouldBe([typeof(AgentDeclared)]);

        // What it is doing changed: that is news.
        (await report(activity: "running the gate")).Appended.ShouldBeTrue();
        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentActivityReported)]);
        (await _host.Reader.LoadAsync(ct)).Declarations.Find("s-remote")!.Activity.ShouldBe("running the gate");
    }

    [Fact]
    public async Task one_agent_cannot_wear_another_agents_live_session_id()
    {
        await declare(agent: "codex");

        var conflict = await declare(agent: "impostor");
        conflict.Succeeded.ShouldBeFalse();
        conflict.Conflict!.Agent.ShouldBe("codex");

        (await report(agent: "impostor")).Conflict!.Agent.ShouldBe("codex");
        (await stream()).ShouldBe([typeof(AgentDeclared)]);
    }

    [Fact]
    public async Task reporting_without_a_live_declaration_says_to_declare_first()
    {
        var result = await report(activity: "anything");

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldHaveSingleItem().ShouldContain("declare_agent first");
        (await stream()).ShouldBeEmpty();
    }

    [Fact]
    public async Task departing_ends_the_presence_as_departed()
    {
        await declare();

        var departed = await _host.Bus.InvokeAsync<DeclarationResult>(new DepartAgent("s-remote", "codex", "done"), ct);
        departed.Appended.ShouldBeTrue();

        var session = (await _host.Reader.LoadAsync(ct)).Sessions.Find("s-remote")!;
        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.Departed);

        // Departing again is already true — nothing to record, and not an error.
        var again = await _host.Bus.InvokeAsync<DeclarationResult>(new DepartAgent("s-remote", "codex", "done"), ct);
        again.Succeeded.ShouldBeTrue();
        again.Appended.ShouldBeFalse();
    }

    [Theory]
    [InlineData("", "codex", "buildbox", "'session'")]
    [InlineData("has/slash", "codex", "buildbox", "no whitespace or '/'")]
    [InlineData("s-1", "", "buildbox", "'agent'")]
    [InlineData("s-1", "codex", "", "'host'")]
    public async Task a_declaration_that_cannot_be_read_is_refused_with_the_reason(
        string session, string agent, string host, string reason)
    {
        var result = await _host.Bus.InvokeAsync<DeclarationResult>(
            new DeclareAgent(session, agent, host, null, null, null, null, null, TimeSpan.FromMinutes(10)), ct);

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.Contains(reason));
    }

    [Fact]
    public async Task a_repository_that_is_not_org_slash_name_is_refused()
    {
        var result = await _host.Bus.InvokeAsync<DeclarationResult>(
            new DeclareAgent("s-1", "codex", "buildbox", null, "just-a-name", null, null, null, TimeSpan.FromMinutes(10)), ct);

        result.Errors.ShouldContain(e => e.Contains("must look like org/name"));
    }
}
