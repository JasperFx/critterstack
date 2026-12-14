using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using Shouldly;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// 's MCP surface — <c>report_activity</c> and <c>depart_agent</c> — over the REAL store: the
/// tools are called as an MCP client would reach them, the handlers decide, and the declaration's
/// stream is read back to prove what the tool's answer claims. The decisions are pinned against the
/// bus in <c>AgentDeclarationHandlerTests</c>; these pin what the tools relay, and the lease each one
/// passes through.
/// </summary>
public class AgentToolsTests : IAsyncLifetime
{
    private const string Session = "s-tools";

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("agent-tools");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private CritterStack.Coordination.MachineLocks.MachineLockService locks
        => _host.Services.GetRequiredService<CritterStack.Coordination.MachineLocks.MachineLockService>();

    private async Task declare(string agent = "codex", string? activity = "writing tests", double? leaseMinutes = null)
        => parse(await AgentTools.DeclareAgent(_host.Bus, Session, agent, "buildbox", "/code/critterstack", "JasperFx/critterstack", "main",
            "build ", activity, leaseMinutes, ct)).GetProperty("recorded").GetBoolean().ShouldBeTrue();

    private async Task<JsonElement> report(string agent = "codex", string? activity = null, double? leaseMinutes = null, string session = Session)
        => parse(await AgentTools.ReportActivity(_host.Bus, locks, session, agent, activity, leaseMinutes, ct));

    private async Task<JsonElement> depart(string agent = "codex", string? reason = "done", string session = Session)
        => parse(await AgentTools.DepartAgent(_host.Bus, session, agent, reason, ct));

    private async Task<Type[]> stream()
    {
        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(AgentDeclaration.KeyFor(Session), token: ct);
        return events.Select(x => x.Data.GetType()).ToArray();
    }

    private async Task<AgentSessionObservation> rosterEntry()
        => (await _host.Reader.LoadAsync(ct)).Sessions.Find(Session).ShouldNotBeNull();

    // report_activity

    [Fact]
    public async Task report_activity_records_a_new_activity_and_answers_with_the_declaration_as_it_now_stands()
    {
        await declare();

        var answer = await report(activity: "running the gate");

        answer.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        var declaration = answer.GetProperty("declaration");
        declaration.GetProperty("activity").GetString().ShouldBe("running the gate");
        declaration.GetProperty("agent").GetString().ShouldBe("codex");
        declaration.GetProperty("live").GetBoolean().ShouldBeTrue();

        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentActivityReported)]);
        (await _host.Reader.LoadAsync(ct)).Declarations.Find(Session)!.Activity.ShouldBe("running the gate");
    }

    [Fact]
    public async Task report_activity_as_a_heartbeat_inside_the_leases_first_half_appends_nothing()
    {
        await declare();

        // Unchanged, and the same activity again: neither is news with most of the lease left.
        (await report()).GetProperty("recorded").GetBoolean().ShouldBeFalse();
        (await report(activity: "writing tests")).GetProperty("recorded").GetBoolean().ShouldBeFalse();

        (await stream()).ShouldBe([typeof(AgentDeclared)]);
    }

    [Fact]
    public async Task report_activity_renews_when_less_than_half_of_the_lease_it_asks_for_is_left()
    {
        // Ten minutes left is under half of the sixty the heartbeat asks for: the renewal is due.
        await declare(leaseMinutes: 10);

        var answer = await report(leaseMinutes: 60);

        answer.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        answer.GetProperty("declaration").GetProperty("activity").GetString().ShouldBe("writing tests");
        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentActivityReported)]);

        var expires = answer.GetProperty("declaration").GetProperty("expiresAt").GetDateTimeOffset();
        expires.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(55));
    }

    [Fact]
    public async Task report_activity_for_a_session_never_declared_is_refused_and_says_to_declare_first()
    {
        var answer = await report(activity: "anything");

        answer.GetProperty("error").GetString().ShouldBe("refused");
        answer.GetProperty("errors").EnumerateArray().ShouldHaveSingleItem().GetString().ShouldContain("declare_agent first");
        (await stream()).ShouldBeEmpty();
    }

    [Fact]
    public async Task report_activity_after_departing_is_refused_because_nothing_is_live_to_renew()
    {
        await declare();
        await depart();

        var answer = await report(activity: "one more thing");

        answer.GetProperty("error").GetString().ShouldBe("refused");
        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentDeparted)]);
        (await rosterEntry()).StopCause.ShouldBe(StopCauses.Departed);
    }

    [Fact]
    public async Task report_activity_by_another_agent_is_a_conflict_naming_the_holder_and_appends_nothing()
    {
        await declare(agent: "codex");

        var answer = await report(agent: "impostor", activity: "taking over");

        answer.GetProperty("error").GetString().ShouldBe("conflict");
        answer.GetProperty("heldBy").GetString().ShouldBe("codex");
        (await stream()).ShouldBe([typeof(AgentDeclared)]);
        (await _host.Reader.LoadAsync(ct)).Declarations.Find(Session)!.Activity.ShouldBe("writing tests");
    }

    [Fact]
    public async Task report_activity_with_a_session_id_that_cannot_be_a_key_is_refused_with_the_reason()
    {
        var answer = await report(session: "has/slash");

        answer.GetProperty("error").GetString().ShouldBe("refused");
        answer.GetProperty("errors").EnumerateArray().ShouldContain(e => e.GetString()!.Contains("no whitespace or '/'"));
    }

    // depart_agent

    [Fact]
    public async Task depart_agent_appends_a_departure_and_the_agent_reads_as_departed_not_lapsed()
    {
        await declare();

        var answer = await depart(reason: "slice merged");

        answer.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        answer.GetProperty("declaration").GetProperty("live").GetBoolean().ShouldBeFalse();
        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentDeparted)]);

        var entry = await rosterEntry();
        entry.State.ShouldBe(SessionStates.Stopped);
        entry.StopCause.ShouldBe(StopCauses.Departed);
        (await _host.Reader.LoadAsync(ct)).Declarations.Find(Session)!.DepartReason.ShouldBe("slice merged");
    }

    [Fact]
    public async Task depart_agent_a_second_time_is_already_true_and_appends_nothing()
    {
        await declare();
        await depart();

        var again = await depart();

        again.TryGetProperty("error", out _).ShouldBeFalse();
        again.GetProperty("recorded").GetBoolean().ShouldBeFalse();
        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentDeparted)]);
    }

    [Fact]
    public async Task depart_agent_for_a_session_never_declared_is_no_error_and_puts_nothing_on_the_roster()
    {
        var answer = await depart();

        answer.TryGetProperty("error", out _).ShouldBeFalse();
        answer.GetProperty("recorded").GetBoolean().ShouldBeFalse();
        answer.GetProperty("declaration").GetProperty("live").GetBoolean().ShouldBeFalse();
        (await stream()).ShouldBeEmpty();
        (await _host.Reader.LoadAsync(ct)).Sessions.Find(Session).ShouldBeNull();
    }

    [Fact]
    public async Task depart_agent_by_another_agent_is_a_conflict_and_the_holder_stays_on_the_roster()
    {
        await declare(agent: "codex");

        var answer = await depart(agent: "impostor");

        answer.GetProperty("error").GetString().ShouldBe("conflict");
        answer.GetProperty("heldBy").GetString().ShouldBe("codex");
        (await stream()).ShouldBe([typeof(AgentDeclared)]);
        (await rosterEntry()).State.ShouldBe(SessionStates.Running);
    }

    [Fact]
    public async Task depart_agent_naming_no_agent_is_refused_with_the_reason()
    {
        await declare();

        var answer = await depart(agent: "");

        answer.GetProperty("error").GetString().ShouldBe("refused");
        answer.GetProperty("errors").EnumerateArray().ShouldContain(e => e.GetString()!.Contains("'agent'"));
        (await stream()).ShouldBe([typeof(AgentDeclared)]);
    }

    [Fact]
    public async Task a_departed_agent_may_declare_again_and_is_a_new_live_presence()
    {
        await declare();
        await depart();

        await declare(activity: "back for the follow-up");

        (await stream()).ShouldBe([typeof(AgentDeclared), typeof(AgentDeparted), typeof(AgentDeclared)]);
        var entry = await rosterEntry();
        entry.State.ShouldBe(SessionStates.Running);
        entry.StopCause.ShouldBeNull();
    }

    // ------------------------------------------------------------------- agent_roster / session_journal

    [Fact]
    public async Task agent_roster_lists_a_declared_agent_and_finds_it_by_its_session()
    {
        await declare();

        var board = parse(await PlanTools.AgentRosterFor(_host.Plans, _host.Reader, locks, null, ct));
        board.GetProperty("sessions").EnumerateArray().Select(x => x.GetProperty("sessionId").GetString()).ShouldContain(Session);

        var one = parse(await PlanTools.AgentRosterFor(_host.Plans, _host.Reader, locks, Session, ct));
        one.GetProperty("sessionId").GetString().ShouldBe(Session);
    }

    [Fact]
    public async Task agent_roster_says_so_for_a_session_nobody_has_seen()
    {
        parse(await PlanTools.AgentRosterFor(_host.Plans, _host.Reader, locks, "never-seen", ct))
            .GetProperty("error").GetString()!.ShouldContain("no session 'never-seen' has been observed");
    }

    [Fact]
    public async Task session_journal_reads_back_the_claim_a_session_made_and_says_so_for_one_with_nothing()
    {
        var dataPath = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"journal-runs_{Guid.NewGuid():N}");
        using var runs = new Bobcat.Ui.Runs.MonitorRunRegistry(dataPath);
        var memories = _host.Services.GetRequiredService<CritterStack.Coordination.Memories.IMemoryReader>();
        var store = _host.Services.GetRequiredService<JasperFx.Events.Documents.IDocumentSessionFactory>();

        (await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode(NodeClaim.KeyFor("epic", "gate"), "epic", "gate", "codex", NodeClaim.DefaultLease, Session), ct))
            .Succeeded.ShouldBeTrue();

        var journal = parse(await AgentTools.ReadSessionJournal(_host.Plans, _host.Reader, store, memories, runs, Session, ct));
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        lines.ShouldContain(x => x.GetProperty("source").GetString() == "claim");

        parse(await AgentTools.ReadSessionJournal(_host.Plans, _host.Reader, store, memories, runs, "s-nothing", ct))
            .GetProperty("error").GetString().ShouldBe("unknown");

        Directory.Delete(dataPath, recursive: true);
    }
}
