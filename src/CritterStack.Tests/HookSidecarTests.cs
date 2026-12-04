using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// #10 — the hook-fed half of the session source: the only thing on the box that can see a
/// permission prompt.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SessionStates.AwaitingInput"/> shipped in the vocabulary with nothing to emit it,
/// because nothing writes a permission prompt down — the file source can see that an agent is alive
/// and not doing anything, and cannot tell "thinking" from "blocked on a human". That distinction is
/// the difference between an agent that needs no attention and one that will wait forever.
/// </para>
/// <para>
/// ⚠️ The merge RULES are the subject here, not the file format. Each one refuses a specific wrong
/// answer, and each has a test named for the answer it refuses.
/// </para>
/// </remarks>
public class HookSidecarTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 28, 12, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation Session(
        string state = SessionStates.Idle,
        DateTimeOffset? lastActivity = null,
        string? stopCause = null) =>
        new(
            SessionId: "s-1",
            Name: "agent",
            Cwd: "/code/critterstack",
            Tree: "/code/critterstack",
            Project: "critterstack",
            TreeExists: true,
            Branch: "main",
            Pid: 4242,
            Version: "1.0",
            Entrypoint: "cli",
            State: state,
            StopCause: stopCause,
            StartedAt: Now.AddMinutes(-30),
            LastActivityAt: lastActivity,
            SubAgents: [],
            ObservedAt: Now);

    private static HookSidecar Notification(DateTimeOffset at) =>
        new("s-1", HookEvents.Notification, at);

    [Fact]
    public void a_notification_on_a_live_idle_session_is_awaiting_input()
    {
        // The whole point. An idle-looking session with a prompt up is blocked on a human, and the
        // roster could not say so.
        var refined = HookAwareSessionSource.Refine(
            Session(lastActivity: Now.AddMinutes(-5)), Notification(Now.AddMinutes(-1)));

        refined.State.ShouldBe(SessionStates.AwaitingInput);
    }

    [Fact]
    public void it_refuses_to_revive_a_stopped_session()
    {
        // ⚠️ The rule that matters most. A killed agent fires no closing hook, so its last
        // Notification sidecar outlives it by days. Overlaying it would render a dead agent as alive
        // and waiting — the exact failure this whole source exists to prevent, reached from the other
        // direction, and indistinguishable on the roster from an agent that really is waiting.
        var stopped = Session(state: SessionStates.Stopped, stopCause: StopCauses.KilledMidTurn);

        var refined = HookAwareSessionSource.Refine(stopped, Notification(Now.AddMinutes(-1)));

        refined.State.ShouldBe(SessionStates.Stopped);
        refined.StopCause.ShouldBe(StopCauses.KilledMidTurn);
    }

    [Fact]
    public void it_refuses_to_latch_a_prompt_that_was_already_answered()
    {
        // Activity AFTER the prompt means somebody answered it. Without this the state latches:
        // every session ever prompted reads as awaiting input for the rest of its life, and a
        // permanently amber roster is one nobody reads — strictly worse than never emitting it.
        var refined = HookAwareSessionSource.Refine(
            Session(lastActivity: Now.AddSeconds(-10)), Notification(Now.AddMinutes(-5)));

        refined.State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public void no_activity_at_all_leaves_the_prompt_standing()
    {
        // A session that has done nothing since it was prompted is the ordinary case on a fresh
        // prompt, and a null LastActivityAt must not read as "activity happened".
        var refined = HookAwareSessionSource.Refine(Session(lastActivity: null), Notification(Now.AddMinutes(-1)));

        refined.State.ShouldBe(SessionStates.AwaitingInput);
    }

    [Fact]
    public void a_running_session_can_be_awaiting_input_too()
    {
        // The file source reads "running" from a recently-touched transcript, and a prompt can go up
        // moments after the last tool call. Restricting the overlay to idle would miss exactly the
        // prompts that arrive mid-turn, which are the ones an operator is waiting on.
        var refined = HookAwareSessionSource.Refine(
            Session(state: SessionStates.Running, lastActivity: Now.AddSeconds(-30)),
            Notification(Now.AddSeconds(-5)));

        refined.State.ShouldBe(SessionStates.AwaitingInput);
    }

    [Fact]
    public void an_unrecognised_hook_event_changes_nothing()
    {
        // The sidecar is Claude Code's payload verbatim, so this source will see events it has no
        // rule for as hooks are added. Ignoring them is the only safe default: acting on an event
        // whose meaning we have not decided is how a vocabulary drifts.
        var refined = HookAwareSessionSource.Refine(
            Session(lastActivity: null), new HookSidecar("s-1", "PreToolUse", Now));

        refined.State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task the_decorator_is_a_pass_through_when_no_hooks_are_installed()
    {
        // The steady state for everyone who has not wired hooks up: the directory does not exist,
        // and the roster must be exactly what it was before this existed.
        var inner = new StubSource([Session(lastActivity: null)]);
        var source = new HookAwareSessionSource(inner, new StubSidecars([]));

        var read = await source.ReadAsync(CancellationToken.None);

        read.ShouldHaveSingleItem().State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task a_sidecar_for_an_unknown_session_is_ignored()
    {
        // An orphan sidecar names a session the file source cannot see — cleaned out of ~/.claude,
        // or from a box this critterstack does not watch. Inventing a session from a hook alone would be
        // the ASSERTED channel (#4), and this source's whole claim is that it never needs the
        // agent's cooperation.
        var inner = new StubSource([Session(lastActivity: null)]);
        var source = new HookAwareSessionSource(
            inner, new StubSidecars([new HookSidecar("s-999", HookEvents.Notification, Now)]));

        var read = await source.ReadAsync(CancellationToken.None);

        read.ShouldHaveSingleItem().SessionId.ShouldBe("s-1");
        read[0].State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task an_unreadable_sidecar_directory_costs_the_refinement_never_the_observation()
    {
        var inner = new StubSource([Session(lastActivity: null)]);
        var source = new HookAwareSessionSource(inner, new ThrowingSidecars());

        var read = await source.ReadAsync(CancellationToken.None);

        read.ShouldHaveSingleItem().State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public void the_directory_reads_a_hook_payload_written_verbatim()
    {
        // The documented hook is `cat > .../$CLAUDE_CODE_SESSION_ID.json`, so what lands on disk is
        // Claude Code's own input with no translation. This is the shape that has to keep parsing.
        using var directory = new SidecarDirectory();
        directory.Write("s-1", """{"session_id":"s-1","hook_event_name":"Notification","cwd":"/code/critterstack"}""");

        var read = new HookSidecarDirectory(directory.Root, NullLogger<HookSidecarDirectory>.Instance).Read();

        read.ShouldContainKey("s-1");
        read["s-1"].Event.ShouldBe(HookEvents.Notification);
    }

    [Fact]
    public void a_session_end_payload_carries_its_reason_through()
    {
        // The merge rules turn on this field (#16) — two of the five documented reasons mean the
        // process is gone and three do not — so the reason surviving the read is what makes those
        // rules reachable at all. The rules themselves are pinned in CritterStack.ProjectedSpecs/SessionEndSpecs.
        using var directory = new SidecarDirectory();
        directory.Write("s-1",
            """{"session_id":"s-1","hook_event_name":"SessionEnd","cwd":"/code/critterstack","reason":"logout"}""");

        var read = new HookSidecarDirectory(directory.Root, NullLogger<HookSidecarDirectory>.Instance).Read();

        read["s-1"].Event.ShouldBe(HookEvents.SessionEnd);
        read["s-1"].Reason.ShouldBe(SessionEndReasons.Logout);
    }

    [Fact]
    public void a_payload_with_no_reason_reads_as_none_rather_than_failing()
    {
        // Every event except SessionEnd carries no reason, and an older Claude Code may omit it on
        // one that does. A missing field is not a torn file.
        using var directory = new SidecarDirectory();
        directory.Write("s-1", """{"session_id":"s-1","hook_event_name":"SessionEnd"}""");

        var read = new HookSidecarDirectory(directory.Root, NullLogger<HookSidecarDirectory>.Instance).Read();

        read["s-1"].Reason.ShouldBeNull();
    }

    [Fact]
    public void the_payloads_session_id_wins_over_the_file_name()
    {
        // They agree when the hook wrote the file the documented way. When they disagree the payload
        // is the one that knows — a file name is whatever the shell expanded, and an unset
        // CLAUDE_CODE_SESSION_ID would silently write `.json`.
        using var directory = new SidecarDirectory();
        directory.Write("whatever", """{"session_id":"s-real","hook_event_name":"Notification"}""");

        var read = new HookSidecarDirectory(directory.Root, NullLogger<HookSidecarDirectory>.Instance).Read();

        read.ShouldContainKey("s-real");
    }

    [Fact]
    public void a_half_written_sidecar_is_skipped_rather_than_failing_the_read()
    {
        // The hook writes while the sweep reads; a torn file is normal, not exceptional. Failing the
        // whole read over one would lose the refinement for every OTHER session on the box.
        using var directory = new SidecarDirectory();
        directory.Write("s-torn", """{"session_id":"s-torn","hook_ev""");
        directory.Write("s-1", """{"session_id":"s-1","hook_event_name":"Notification"}""");

        var read = new HookSidecarDirectory(directory.Root, NullLogger<HookSidecarDirectory>.Instance).Read();

        read.ShouldContainKey("s-1");
        read.ShouldNotContainKey("s-torn");
    }

    [Fact]
    public void an_absent_directory_reads_as_no_hooks_rather_than_an_error()
    {
        var read = new HookSidecarDirectory(
            Path.Combine(Path.GetTempPath(), "critterstack-no-hooks-" + Guid.NewGuid().ToString("N")),
            NullLogger<HookSidecarDirectory>.Instance).Read();

        read.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_real_session_end_sidecar_reaches_the_roster_through_the_whole_chain()
    {
        // Everything above drives Refine or the directory in isolation. This is the one that would
        // catch a wiring mistake between them: a real ~/.claude tree, the real file source deciding
        // the session is gone from its pid, the real sidecar directory, and the real decorator.
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");

        claude.Session("s-end", 4242, tree, alive: false, status: "idle")
            .Transcript("s-end", tree, Transcripts.Assistant("all done", DateTimeOffset.UtcNow.AddMinutes(-10)));

        // Written the documented way: Claude Code's payload, verbatim, named for the session.
        var hooks = Path.Combine(claude.Root, "critterstack", "hooks");
        Directory.CreateDirectory(hooks);
        await File.WriteAllTextAsync(Path.Combine(hooks, "s-end.json"),
            """{"session_id":"s-end","hook_event_name":"SessionEnd","cwd":"/code/critterstack","reason":"logout"}""",
            TestContext.Current.CancellationToken);

        var source = new HookAwareSessionSource(
            claude.Source(),
            new HookSidecarDirectory(claude.Root, NullLogger<HookSidecarDirectory>.Instance));

        var session = (await source.ReadAsync(TestContext.Current.CancellationToken)).ShouldHaveSingleItem();

        session.State.ShouldBe(SessionStates.Stopped);

        // Without the hook the tail alone could only say "ended-idle" — gone, and not mid-turn.
        session.StopCause.ShouldBe(StopCauses.UserExited);
    }

    private sealed class SidecarDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "critterstack-hooks-" + Guid.NewGuid().ToString("N"));

        public SidecarDirectory() => Directory.CreateDirectory(Path.Combine(Root, "critterstack", "hooks"));

        public void Write(string sessionId, string json) =>
            File.WriteAllText(Path.Combine(Root, "critterstack", "hooks", sessionId + ".json"), json);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
        }
    }

    private sealed class StubSource(IReadOnlyList<AgentSessionObservation> sessions) : IClaudeSessionSource
    {
        public Task<IReadOnlyList<AgentSessionObservation>> ReadAsync(CancellationToken ct) =>
            Task.FromResult(sessions);
    }

    private sealed class StubSidecars(IReadOnlyList<HookSidecar> sidecars) : IHookSidecarSource
    {
        public IReadOnlyDictionary<string, HookSidecar> Read() =>
            sidecars.ToDictionary(x => x.SessionId, StringComparer.Ordinal);
    }

    private sealed class ThrowingSidecars : IHookSidecarSource
    {
        public IReadOnlyDictionary<string, HookSidecar> Read() => throw new IOException("nope");
    }
}
