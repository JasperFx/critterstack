using System.Text.Json;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// The hook events this source understands. Claude Code's own names, verbatim, because the sidecar
/// is its own hook payload written straight to disk — a spelling of our own would be a translation
/// nobody asked for and one more thing to keep in step with the tool.
/// </summary>
public static class HookEvents
{
    /// <summary>Claude needs permission, or has been waiting on input long enough to say so. Both
    /// are the same fact for coordination: the agent is blocked on a human.</summary>
    public const string Notification = "Notification";

    /// <summary>
    /// A session is ending — sometimes. See <see cref="SessionEndReasons"/>: two of the five
    /// documented reasons do not mean the process is going anywhere.
    /// </summary>
    public const string SessionEnd = "SessionEnd";
}

/// <summary>
/// The documented <c>reason</c> values on a <c>SessionEnd</c> payload, Claude Code's own spellings.
/// </summary>
/// <remarks>
/// ⚠️ <b>SessionEnd does not mean the process ended.</b> <c>clear</c> and <c>resume</c> fire it in
/// the middle of a session that carries straight on — the same trap Perch's hook documents from the
/// other end, where only <c>startup</c>/<c>resume</c> on SessionStart mean a session really opened.
/// Reading "SessionEnd" as "ended" would strike a working agent off the roster, so the merge asks
/// <see cref="MeansTheProcessIsGone"/> rather than trusting the event name.
/// </remarks>
public static class SessionEndReasons
{
    /// <summary>/clear — a fresh conversation in the SAME process.</summary>
    public const string Clear = "clear";

    /// <summary>A conversation was resumed — again, no process ended.</summary>
    public const string Resume = "resume";

    /// <summary>The user logged out. The process is going away.</summary>
    public const string Logout = "logout";

    /// <summary>The user exited at the prompt. The process is going away.</summary>
    public const string PromptInputExit = "prompt_input_exit";

    /// <summary>Claude Code's catch-all, and it says nothing about how the process went.</summary>
    public const string Other = "other";

    /// <summary>
    /// Whether this reason means a human closed the session down. Only two of the five do, and
    /// <see cref="Other"/> is deliberately not among them: acting on a reason whose meaning has not
    /// been decided is how a vocabulary drifts.
    /// </summary>
    public static bool MeansTheProcessIsGone(string? reason) => reason is Logout or PromptInputExit;
}

/// <summary>
/// One hook firing, as the sidecar recorded it.
/// </summary>
/// <param name="At">
/// ⚠️ The FILE's write time, not a field of the payload — hook input carries no timestamp. That is
/// exactly the right clock anyway: the hook fires and the file is written in the same instant, and
/// the whole use of this value is "did anything happen after it".
/// </param>
/// <param name="Reason">
/// The payload's <c>reason</c>, when it carries one — only <c>SessionEnd</c> does. Null for every
/// other event, and null for a <c>SessionEnd</c> written by an older Claude Code.
/// </param>
public record HookSidecar(string SessionId, string Event, DateTimeOffset At, string? Reason = null);

/// <summary>
/// The seam over "what did Claude Code's hooks last say about each session", keyed by session id.
/// </summary>
/// <remarks>
/// A seam for the same reason <see cref="IClaudeSessionSource"/> is one: the merge rules in
/// <see cref="HookAwareSessionSource"/> are the interesting part and they are far easier to drive
/// than a hook installation is to stand up.
/// </remarks>
public interface IHookSidecarSource
{
    IReadOnlyDictionary<string, HookSidecar> Read();
}

/// <summary>
/// Sidecars as files under <c>{claude config}/critterstack/hooks/{sessionId}.json</c>, one per session,
/// overwritten by each firing.
/// </summary>
/// <remarks>
/// <para>
/// The file is Claude Code's hook payload written verbatim, which makes the hook itself a one-liner
/// with no parsing:
/// </para>
/// <code>
/// mkdir -p ~/.claude/critterstack/hooks &amp;&amp; cat &gt; ~/.claude/critterstack/hooks/$CLAUDE_CODE_SESSION_ID.json
/// </code>
/// <para>
/// One file per session rather than an append-only spool, so the directory is bounded by the number
/// of sessions the box has ever run and a firing costs one small write. Nothing prunes it, on
/// purpose and consistently with <c>~/.claude</c> itself — session files already outlive their
/// processes by days, and <see cref="HookAwareSessionSource"/> ignores a sidecar for any session the
/// file source cannot see, so a stale one is inert rather than misleading.
/// </para>
/// </remarks>
public sealed class HookSidecarDirectory : IHookSidecarSource
{
    public const string DirectoryName = "critterstack/hooks";

    private readonly string _root;
    private readonly ILogger<HookSidecarDirectory> _logger;

    public HookSidecarDirectory(string claudeRoot, ILogger<HookSidecarDirectory> logger)
    {
        _root = Path.Combine(claudeRoot, "critterstack", "hooks");
        _logger = logger;
    }

    public IReadOnlyDictionary<string, HookSidecar> Read()
    {
        var found = new Dictionary<string, HookSidecar>(StringComparer.Ordinal);
        if (!Directory.Exists(_root)) return found;

        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = document.RootElement;

                // The payload's own session_id, not the file name. They agree when the hook wrote
                // the file the documented way, and when they do not the payload is the one that
                // knows: a file name comes from an environment variable the shell expanded.
                var sessionId = root.TryGetProperty("session_id", out var id) ? id.GetString() : null;
                sessionId ??= Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrWhiteSpace(sessionId)) continue;

                var name = root.TryGetProperty("hook_event_name", out var e) ? e.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var reason = root.TryGetProperty("reason", out var r) ? r.GetString() : null;

                found[sessionId] = new HookSidecar(
                    sessionId, name, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero), reason);
            }
            catch (Exception e)
            {
                // A half-written sidecar is normal: the hook writes while the sweep reads. Skip it
                // and take the next sweep's version rather than failing the whole read — an
                // unparseable file tells us nothing about any session, including this one.
                _logger.LogDebug(e, "Unreadable hook sidecar at {Path}", path);
            }
        }

        return found;
    }
}

/// <summary>
/// #10 — the second implementation of <see cref="IClaudeSessionSource"/>, for what only a hook can say.
/// </summary>
/// <remarks>
/// <para>
/// A DECORATOR rather than a peer, because what hooks know is not a separate view of a session, it
/// is a refinement of one. The file source reaches further than the issue assumed — liveness,
/// busy/idle, user interrupts, sub-agents, and since a permission prompt, which Claude Code
/// now writes to the session file. So <c>Notification</c> is a fallback for a version that predates that;
/// <c>SessionEnd</c> is still the one word on who ended a session. Nothing changes downstream: the poller, the
/// recorder and the roster all still see one source returning whole observations.
/// </para>
/// <para>
/// ⚠️ <b>The direction of the merge is the design.</b> Liveness comes from the process probe and a
/// sidecar can never override it. A killed agent fires no closing hook, so its last
/// <c>Notification</c> sidecar outlives it by days — treating that as "awaiting input" would render
/// a dead agent as alive and waiting, which is the exact failure this whole source exists to
/// prevent, arrived at from the other direction (the same shape as the pid/start-time check in
/// <see cref="ProcessProbe"/>).
/// </para>
/// </remarks>
public sealed class HookAwareSessionSource : IClaudeSessionSource
{
    private readonly IClaudeSessionSource _inner;
    private readonly IHookSidecarSource _hooks;

    public HookAwareSessionSource(IClaudeSessionSource inner, IHookSidecarSource hooks)
    {
        _inner = inner;
        _hooks = hooks;
    }

    public async Task<IReadOnlyList<AgentSessionObservation>> ReadAsync(CancellationToken ct)
    {
        var sessions = await _inner.ReadAsync(ct);

        IReadOnlyDictionary<string, HookSidecar> sidecars;
        try
        {
            sidecars = _hooks.Read();
        }
        catch
        {
            // The file half is the load-bearing one. An unreadable sidecar directory costs the
            // refinement, never the observation.
            return sessions;
        }

        if (sidecars.Count == 0) return sessions;

        return sessions
            .Select(session => sidecars.TryGetValue(session.SessionId, out var sidecar)
                ? Refine(session, sidecar)
                : session)
            .ToList();
    }

    /// <summary>How a session whose file has gone ended: what its files say, sharpened by its hook. A session that
    /// goes through <c>/exit</c> loses its file at once, so this is the only place its <c>SessionEnd</c> sidecar can be read.</summary>
    public string? StopCauseOf(AgentSessionObservation last)
    {
        var cause = _inner.StopCauseOf(last);

        IReadOnlyDictionary<string, HookSidecar> sidecars;
        try
        {
            sidecars = _hooks.Read();
        }
        catch
        {
            return cause;
        }

        return sidecars.TryGetValue(last.SessionId, out var sidecar)
            ? Refine(last with { State = SessionStates.Stopped, StopCause = cause ?? StopCauses.Unknown }, sidecar).StopCause
            : cause;
    }

    /// <summary>
    /// Apply what a hook knows and the files cannot, under rules that each refuse a specific wrong
    /// answer. One arm per event critterstack has decided the meaning of; anything else passes through,
    /// because the sidecar is Claude Code's payload verbatim and will carry events as they are
    /// added.
    /// </summary>
    public static AgentSessionObservation Refine(AgentSessionObservation session, HookSidecar sidecar)
        => sidecar.Event switch
        {
            HookEvents.Notification => awaitingInput(session, sidecar),
            HookEvents.SessionEnd => endedDeliberately(session, sidecar),
            _ => session
        };

    /// <summary>A prompt is up: the agent is blocked on a human. The session file says so too on a current Claude Code.</summary>
    private static AgentSessionObservation awaitingInput(AgentSessionObservation session, HookSidecar sidecar)
    {
        // 1. Never revive a dead session. See the class remarks: the sidecar outlives the process.
        if (!SessionStates.IsAlive(session.State)) return session;

        // 2. Activity AFTER the prompt means it was answered. Without this the state would latch:
        //    every session that was ever prompted would read as awaiting input for the rest of its
        //    life, which is worse than never emitting the state at all — a permanently amber roster
        //    is one nobody reads. A null LastActivityAt means nothing has happened since, so the
        //    prompt stands.
        if (session.LastActivityAt is { } activity && activity > sidecar.At) return session;

        return session with { State = SessionStates.AwaitingInput };
    }

    /// <summary>
    /// A human closed the session down (#16) — the one thing the transcript tail can never say. It
    /// sharpens a cause, and only ever a cause: the state is the process probe's to decide.
    /// </summary>
    private static AgentSessionObservation endedDeliberately(AgentSessionObservation session, HookSidecar sidecar)
    {
        // 1. ⚠️ Never contradict liveness — and here that runs the OTHER way from the Notification
        //    rule. `clear` and `resume` fire SessionEnd on a session that carries straight on, so
        //    stopping a session because a hook said "end" would strike a working agent off the
        //    roster and free the node it is holding. Only a session the probe has already found
        //    gone gets a cause at all; "unknown" does not, because a cause for a session we cannot
        //    even see would be an invention.
        if (session.State != SessionStates.Stopped) return session;

        // 2. Activity AFTER the hook means the hook is stale. Nothing prunes the sidecar directory,
        //    so a file outlives the moment it describes — and a session that went on working past a
        //    SessionEnd is exactly what `clear` and `resume` look like from here. Whatever ended it
        //    later is not what this sidecar saw. The mirror of the answered-prompt rule above.
        if (session.LastActivityAt is { } activity && activity > sidecar.At) return session;

        // 3. Only reasons that actually mean the process is gone upgrade the cause. `other` is a
        //    catch-all and is deliberately not one of them.
        if (!SessionEndReasons.MeansTheProcessIsGone(sidecar.Reason)) return session;

        return session with { StopCause = StopCauses.UserExited };
    }
}
