using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// Live session activity: the sweep's fresh reading of a transcript's last tool call is kept in memory and carried on
/// the roster as <c>ActiveAt</c>, while the store still records only transitions.
/// </summary>
public class SessionActivityHostTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("session-activity", opts => opts.Services.AddSingleton<SessionActivityCache>());

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task a_tool_call_never_appends_an_agent_session_event()
    {
        var ct = TestContext.Current.CancellationToken;

        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("bobcat");
        var first = DateTimeOffset.UtcNow.AddSeconds(-20);
        var second = first.AddSeconds(15);

        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", first));

        var activity = _host.Services.GetRequiredService<SessionActivityCache>();
        var poller = new SessionPoller(claude.Source(), _host.Recorder, NullLogger<SessionPoller>.Instance, activity: activity);

        (await poller.SweepAsync(ct)).ShouldBe(1);

        // Another tool call, same state: the store hears nothing new.
        claude.Transcript("s1", tree, Transcripts.ToolUse("Bash", first), Transcripts.ToolUse("Read", second));
        (await poller.SweepAsync(ct)).ShouldBe(0);

        await using (var session = _host.Store.QuerySession())
        {
            var events = await session.Events.FetchStreamAsync(AgentSessionState.KeyFor("s1"), token: ct);
            events.Select(x => x.Data.GetType()).ShouldBe([typeof(AgentSessionObserved)]);
        }

        // …but the roster knows it, through the same reader every endpoint and the agent_roster tool use.
        var stores = await _host.Reader.LoadAsync(ct);
        stores.Sessions.Find("s1")!.LastActivityAt.ShouldBe(first);

        var view = AgentRoster.For(new PlanRegistry([]), stores).Sessions.ShouldHaveSingleItem();
        view.LastActivityAt.ShouldBe(first);
        view.ActiveAt.ShouldBe(second);
    }
    [Fact]
    public async Task a_last_line_of_text_never_appends_an_agent_session_event()
    {
        // critterstack#66: what the agent last said is memory, like its activity. Talking is not a transition.
        var ct = TestContext.Current.CancellationToken;

        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        var first = DateTimeOffset.UtcNow.AddSeconds(-20);
        var second = first.AddSeconds(15);

        claude.Session("s2", 100, tree, alive: true, status: "idle")
            .Transcript("s2", tree, Transcripts.Assistant("Batch 7 is pushed.", first));

        var activity = _host.Services.GetRequiredService<SessionActivityCache>();
        var poller = new SessionPoller(claude.Source(), _host.Recorder, NullLogger<SessionPoller>.Instance, activity: activity);
        (await poller.SweepAsync(ct)).ShouldBe(1);

        // It says something else, a tool call between: the store hears nothing new.
        claude.Transcript("s2", tree, Transcripts.Assistant("Batch 7 is pushed.", first), Transcripts.ToolUse("Bash", first.AddSeconds(5)),
            Transcripts.Assistant($"Batch 8 is pushed (8a33dcc..27c3e56).\nThe rest of the report{new string('x', 300)}", second));
        (await poller.SweepAsync(ct)).ShouldBe(0);

        await using (var session = _host.Store.QuerySession())
        {
            var events = await session.Events.FetchStreamAsync(AgentSessionState.KeyFor("s2"), token: ct);
            events.Select(x => x.Data.GetType()).ShouldBe([typeof(AgentSessionObserved)]);
            ((AgentSessionObserved)events.Single().Data).Observation.LastSaid.ShouldBeNull();
        }

        // ...but the roster carries its last line, first line only.
        var view = AgentRoster.For(new PlanRegistry([]), await _host.Reader.LoadAsync(ct)).Sessions.ShouldHaveSingleItem();
        view.LastSaid!.Text.ShouldBe("Batch 8 is pushed (8a33dcc..27c3e56).");
        view.LastSaid.At.ShouldBe(second);
    }
}

public class SessionActivityTests
{
    private static readonly DateTimeOffset Transition = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation session(DateTimeOffset? lastActivity)
        => new("s1", null, "/code/critterstack", "/code/critterstack", "critterstack", true, "main", 100, "2.1.314", "cli",
            SessionStates.Running, null, Transition.AddHours(-1), lastActivity, [], Transition);

    private static AgentSessionView roster(AgentSessionObservation observed, SessionActivityCache activity)
        => AgentRoster.For(new PlanRegistry([]), ObservationStores.Empty() with
        {
            Sessions = new AgentSessionCache([observed]),
            SessionActivity = activity
        }).Sessions.ShouldHaveSingleItem();

    [Fact]
    public void live_activity_is_never_older_than_the_last_transition()
    {
        // The store can be newer than this process's memory: another process wrote it, or it was written before the sweep
        // that this cache last heard from.
        var activity = new SessionActivityCache();
        activity.Record("s1", Transition.AddMinutes(-5));

        roster(session(Transition), activity).ActiveAt.ShouldBe(Transition);

        // A later tool call does move it on.
        activity.Record("s1", Transition.AddMinutes(3));
        roster(session(Transition), activity).ActiveAt.ShouldBe(Transition.AddMinutes(3));

        // And a reading taken mid-rewrite, saying less, never moves it back.
        activity.Record("s1", Transition.AddMinutes(1));
        activity.For("s1").ShouldBe(Transition.AddMinutes(3));
    }

    [Fact]
    public void after_a_restart_activity_is_the_stored_transition_until_the_first_sweep()
    {
        var empty = new SessionActivityCache();

        roster(session(Transition), empty).ActiveAt.ShouldBe(Transition);
        roster(session(null), empty).ActiveAt.ShouldBeNull();
    }

    [Fact]
    public void the_roster_orders_by_live_activity()
    {
        var older = session(Transition) with { SessionId = "quiet" };
        var newer = session(Transition.AddMinutes(-30)) with { SessionId = "busy" };

        var activity = new SessionActivityCache();
        activity.Record("busy", Transition.AddMinutes(10));

        var sessions = AgentRoster.For(new PlanRegistry([]), ObservationStores.Empty() with
        {
            Sessions = new AgentSessionCache([older, newer]),
            SessionActivity = activity
        }).Sessions;

        sessions.Select(x => x.SessionId).ShouldBe(["busy", "quiet"]);
    }
}
