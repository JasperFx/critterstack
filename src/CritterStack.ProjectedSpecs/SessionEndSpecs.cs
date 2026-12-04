using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination.Sessions;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// #16 — what a <c>SessionEnd</c> hook is allowed to say about how a session ended.
/// </summary>
/// <remarks>
/// <para>
/// In code rather than Gherkin for the reason #17 gives for the Observations domain: the subject
/// is a pure merge over a nested observation, not a command producing events, and the shipped
/// CritterStack grammar is command/event shaped. These scenarios bind no slice, so they contribute
/// nothing to the model they exercise — and need no host.
/// </para>
/// <para>
/// ⚠️ The trap this whole file exists to pin: <c>SessionEnd</c> fires on <c>clear</c> and
/// <c>resume</c> WITHOUT the process going away. "SessionEnd means the session ended" would mark a
/// live agent stopped — the mirror image of the rule that already refuses to let a stale sidecar
/// revive a dead one, and the same class of error the file source's pid/start-time check refuses.
/// </para>
/// </remarks>
[BobcatFeature("Session End"), BobcatScenario]
public class SessionEndSpecs
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation session(
        string state, string? stopCause = null, DateTimeOffset? lastActivity = null) =>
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
            StartedAt: Noon.AddHours(-1),
            LastActivityAt: lastActivity,
            SubAgents: [],
            ObservedAt: Noon);

    private static HookSidecar sessionEnd(string reason, DateTimeOffset at) =>
        new("s-1", HookEvents.SessionEnd, at, reason);

    [Fact]
    public void A_deliberate_quit_is_told_apart_from_a_session_that_evaporated()
    {
        // The payoff. Without the hook, "gone, and the last turn had completed" is all the
        // transcript tail can say — a tidy quit and a terminal closed between turns are the same
        // sentence. The hook makes them different facts.

        // Given an agent whose process is gone, its last turn completed
        var observed = session(SessionStates.Stopped, StopCauses.EndedIdle, lastActivity: Noon.AddMinutes(-5));

        // And a SessionEnd hook recording that its user logged out
        var sidecar = sessionEnd(SessionEndReasons.Logout, at: Noon.AddMinutes(-1));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then the claim it held reads as quit, not as vanished
        refined.StopCause.ShouldBe(StopCauses.UserExited);
    }

    [Fact]
    public void Clearing_the_conversation_does_not_stop_a_session_that_is_still_running()
    {
        // ⚠️ /clear fires SessionEnd and the process keeps going. Liveness belongs to the process
        // probe and a sidecar may never overrule it — treating this as an ending would strike a
        // working agent off the roster and free the node it is holding.

        // Given an agent that is running right now
        var observed = session(SessionStates.Running, lastActivity: Noon.AddSeconds(-5));

        // And a SessionEnd hook left behind by a /clear
        var sidecar = sessionEnd(SessionEndReasons.Clear, at: Noon.AddMinutes(-1));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then the agent is still running
        refined.State.ShouldBe(SessionStates.Running);

        // And nothing claims to know how it ended
        refined.StopCause.ShouldBeNull();
    }

    [Fact]
    public void A_stop_cause_is_never_written_onto_a_session_that_is_still_alive()
    {
        // Isolates the liveness rule, which the /clear scenario alone does not: there the reason is
        // one the merge rejects anyway. A logout hook can genuinely land while the box still sees
        // the pid — the process is on its way out — and a StopCause on a Running session is an
        // incoherent observation, whatever the roster then makes of it.

        // Given an agent the probe can still see running, with nothing done since
        var observed = session(SessionStates.Running, lastActivity: Noon.AddMinutes(-10));

        // And a SessionEnd hook that fired a moment ago saying its user logged out
        var sidecar = sessionEnd(SessionEndReasons.Logout, at: Noon.AddMinutes(-1));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then it is still running
        refined.State.ShouldBe(SessionStates.Running);

        // And it carries no cause of death
        refined.StopCause.ShouldBeNull();
    }

    [Fact]
    public void Work_after_the_hook_means_the_hook_no_longer_describes_how_this_session_ended()
    {
        // One file per session, overwritten by each firing and pruned by nothing — so a sidecar
        // outlives the moment it describes. A session that went on working after a SessionEnd fired
        // is exactly what /clear and resume look like from here, and whatever ended it later is not
        // what this sidecar saw. Mirrors the answered-prompt rule on Notification.

        // Given an agent that kept working after a SessionEnd fired, and is now gone
        var observed = session(SessionStates.Stopped, StopCauses.KilledMidTurn, lastActivity: Noon.AddMinutes(-1));

        // And the older SessionEnd hook still sitting on disk
        var sidecar = sessionEnd(SessionEndReasons.Logout, at: Noon.AddMinutes(-30));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then the cause the transcript derived stands
        refined.StopCause.ShouldBe(StopCauses.KilledMidTurn);
    }

    [Fact]
    public void An_end_that_does_not_mean_the_process_is_gone_leaves_the_derived_cause_alone()
    {
        // `other` is Claude Code's own catch-all and says nothing about how the process went. Acting
        // on a reason whose meaning has not been decided is how a vocabulary drifts — the same
        // refusal the source already applies to hook events it has no rule for.

        // Given an agent whose process is gone, its last turn completed
        var observed = session(SessionStates.Stopped, StopCauses.EndedIdle, lastActivity: Noon.AddMinutes(-5));

        // And a SessionEnd hook whose reason is the catch-all
        var sidecar = sessionEnd(SessionEndReasons.Other, at: Noon.AddMinutes(-1));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then the cause is still the one the transcript derived
        refined.StopCause.ShouldBe(StopCauses.EndedIdle);
    }

    [Fact]
    public void Exiting_at_the_prompt_counts_as_a_deliberate_quit_too()
    {
        // The other reason that genuinely means the process is gone. Both it and logout are a human
        // closing the session down, which is what the new cause names.

        // Given an agent whose process is gone, its last turn completed
        var observed = session(SessionStates.Stopped, StopCauses.EndedIdle, lastActivity: Noon.AddMinutes(-5));

        // And a SessionEnd hook recording an exit at the prompt
        var sidecar = sessionEnd(SessionEndReasons.PromptInputExit, at: Noon.AddMinutes(-1));

        // When the roster folds the hook into the observation
        var refined = HookAwareSessionSource.Refine(observed, sidecar);

        // Then the claim it held reads as quit
        refined.StopCause.ShouldBe(StopCauses.UserExited);
    }
}
