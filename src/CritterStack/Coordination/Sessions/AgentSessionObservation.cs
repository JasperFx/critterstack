using CritterStack.Coordination.Claims;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// What a Claude Code session is doing, as critterstack can observe it. Deliberately coarse: this is a
/// coordination-grade vocabulary ("is anyone actually working this node"), not the live activity
/// ticker a tray app draws — that belongs to Perch, and folding it in here would turn the
/// coordination store into a keystroke log.
/// </summary>
public static class SessionStates
{
    /// <summary>The process is alive and executing a turn.</summary>
    public const string Running = "running";

    /// <summary>The process is alive and between turns — open, but nobody is working.</summary>
    public const string Idle = "idle";

    /// <summary>
    /// Alive and blocked on a person: a permission prompt or a question. Claude Code's own session file says so
    /// (<c>status: "waiting"</c> with a <c>waitingFor</c>), and a <c>Notification</c> hook says so for a version that
    /// predates it.
    /// </summary>
    public const string AwaitingInput = "awaiting-input";

    /// <summary>The process is gone. <see cref="AgentSessionObservation.StopCause"/> says how.</summary>
    public const string Stopped = "stopped";

    /// <summary>Its files are there but we cannot tell — never "idle", which is a claim we have
    /// not earned. The Bobcat-gate rule applied to sessions.</summary>
    public const string Unknown = "unknown";

    /// <summary>A session in one of these states could still be working the node it claimed.</summary>
    public static bool IsAlive(string state) => state is Running or Idle or AwaitingInput;
}

/// <summary>
/// How a stopped session stopped — the whole point of issue #10. All four are derived from the
/// session files alone, which is why this source needs no cooperation from the agent: a dead
/// process cannot report its own death.
/// </summary>
public static class StopCauses
{
    /// <summary>The transcript's last word is <c>[Request interrupted by user]</c> — the "silent
    /// user-stop casualty". The agent did not fail and did not finish; a human stopped it.</summary>
    public const string UserInterrupted = "user-interrupted";

    /// <summary>The process died with a tool call outstanding — killed, crashed, or the terminal
    /// closed mid-turn. Whatever it was holding, it was holding when it went.</summary>
    public const string KilledMidTurn = "killed-mid-turn";

    /// <summary>It ran its exit path between turns: the transcript ends in the record only a graceful exit writes. Says the
    /// process ended itself, not who asked: <see cref="UserExited"/> is the hook's sharper word for that.</summary>
    public const string Exited = "exited";

    /// <summary>
    /// The last turn completed and then the process went away. Note what this does NOT say: the
    /// transcript cannot tell a tidy quit from a terminal closed between turns, so this is "gone,
    /// and it was not in the middle of anything" and no more. A hook can sharpen it to
    /// <see cref="UserExited"/>.
    /// </summary>
    public const string EndedIdle = "ended-idle";

    /// <summary>
    /// A human closed the session down — logged out, or exited at the prompt. Only a
    /// <c>SessionEnd</c> hook can say this (#16): the files record what a session did, never that
    /// somebody chose to stop it, so without the hook a deliberate quit is indistinguishable from
    /// <see cref="EndedIdle"/>.
    /// </summary>
    public const string UserExited = "user-exited";

    /// <summary>Gone, with no readable transcript to say how.</summary>
    public const string Unknown = "unknown";

    /// <summary>A DECLARED agent said it was done — an orderly exit.</summary>
    public const string Departed = AgentDeclarations.Departed;

    /// <summary>A DECLARED agent stopped declaring and its lease ran out — the remote twin of a
    /// killed process, and the only way an agent nothing can probe ever leaves the roster.</summary>
    public const string Lapsed = AgentDeclarations.Lapsed;
}

/// <summary>
/// A sub-agent (a <c>Task</c> run) under a session. Sub-agents have no session file of their own —
/// they execute inside the parent process — so they are observed from the per-agent transcript and
/// its <c>.meta.json</c> sidecar under <c>{sessionId}/subagents/</c>. They matter here because a
/// parent that dies takes its whole flock with it, and "the session stopped" reads very
/// differently when five sub-agents were mid-flight.
/// </summary>
public record SubAgentObservation(string AgentId, string AgentType, string? Description, int SpawnDepth, bool Working);

/// <summary>
/// One Claude Code session as the file source last saw it. OBSERVED provenance, on exactly the
/// same terms as GitHub, NuGet and Bobcat: read from files the agent does not know we are reading,
/// change-detected in the recording handler, and never asserted by the agent itself. The asserted
/// twin is issue #4 (an agent's hook posting what only it knows); this is the half that still
/// works when the agent is dead, which is when it matters most.
/// </summary>
/// <param name="Tree">The working tree the session holds — the git root above its cwd. A git
/// worktree is its own root, so two sessions in two worktrees of one repo hold different trees,
/// which is the distinction resource locking needed and never had.</param>
/// <param name="Project">The repository the tree belongs to (<c>bobcat</c> for both
/// <c>code/bobcat</c> and <c>code/bobcat/.claude/worktrees/x</c>) — how a claim on a node in
/// <c>JasperFx/bobcat</c> finds its session when the agent never said which session it was.</param>
/// <param name="TreeExists">Whether the tree was still on disk at observation time. A stopped
/// session's worktree that still exists is one to clean up; one that is already gone is not.</param>
public record AgentSessionObservation(
    string SessionId,
    string? Name,
    string Cwd,
    string? Tree,
    string? Project,
    bool TreeExists,
    string? Branch,
    int Pid,
    string? Version,
    string? Entrypoint,
    string State,
    string? StopCause,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastActivityAt,
    IReadOnlyList<SubAgentObservation> SubAgents,
    DateTimeOffset ObservedAt,
    // Where this entry's LIVENESS came from. Every observation the file source records
    // is observed; only AgentDeclarations.Merge ever writes "declared", and it never persists it.
    string Provenance = SessionProvenance.Observed,
    // The canonical owner/name of the repository the tree belongs to, read from the
    // checkout's git remote. Null when the tree is not a checkout or names no remote — then only
    // the folder-name heuristic in Project is left, and correlation says it inferred.
    string? Repository = null,
    // What an awaiting-input session waits on, Claude Code's own words, e.g. "permission prompt"; null otherwise.
    string? WaitingFor = null,
    // The agent's last line of text, from the transcript tail (critterstack#66). MEMORY: the poller hands it to the activity cache and
    // records the observation without it, and SameAs ignores it, so a session that talks appends nothing.
    SessionLine? LastSaid = null)
{
    /// <summary>
    /// Same session in the same coordination-relevant state — <see cref="ObservedAt"/> and
    /// <see cref="LastActivityAt"/> deliberately ignored.
    ///
    /// <para>
    /// This is the whole reason the roster does not become an event per poll per session. A
    /// running agent's transcript ticks on every tool call, and if that tick were news the store
    /// would grow a row every few seconds for every open terminal on the box. What IS news is a
    /// transition — busy to idle, alive to stopped, a sub-agent appearing or finishing — and
    /// those are a handful a minute even on a busy machine. The cost is that
    /// <see cref="LastActivityAt"/> on the stored snapshot is as old as the last transition;
    /// it is informational, and nothing derives from it.
    /// </para>
    /// </summary>
    public bool SameAs(AgentSessionObservation other)
        => SessionId == other.SessionId
           && Name == other.Name
           && Cwd == other.Cwd
           && Tree == other.Tree
           && Project == other.Project
           && TreeExists == other.TreeExists
           && Branch == other.Branch
           && Pid == other.Pid
           && Version == other.Version
           && Entrypoint == other.Entrypoint
           && State == other.State
           && StopCause == other.StopCause
           && StartedAt == other.StartedAt
           && Repository == other.Repository
           && WaitingFor == other.WaitingFor
           && SubAgents.SequenceEqual(other.SubAgents);
}

/// <summary>
/// Every session critterstack has observed, by session id — the read-time view of the
/// <c>AgentSessionState</c> documents, and the home of claim↔session correlation because it is
/// the thing that holds the sessions.
///
/// <para>
/// Correlation has two strengths and says which it used. An agent that passes its
/// <c>CLAUDE_CODE_SESSION_ID</c> to <c>claim_node</c> is linked outright. One that does not is
/// matched by the repository its tree belongs to — useful, weaker, and reported as inferred so
/// nothing downstream mistakes a guess for a fact. Ambiguity refuses to guess: two live sessions
/// in two worktrees of one repo is precisely the case where picking one would be wrong, and it is
/// itself a contested tree the roster surfaces.
/// </para>
/// </summary>
public sealed class AgentSessionCache
{
    /// <summary>The claim named a session outright.</summary>
    public const string LinkedBySession = "session";

    /// <summary>Matched by the repository the session's tree belongs to.</summary>
    public const string LinkedByTree = "tree";

    private readonly Dictionary<string, AgentSessionObservation> _sessions = new();

    public AgentSessionCache() { }

    public AgentSessionCache(IEnumerable<AgentSessionObservation> sessions)
    {
        foreach (var session in sessions) Upsert(session);
    }

    /// <summary>Returns true when the observation differed from the last one for that session.</summary>
    public bool Upsert(AgentSessionObservation observation)
    {
        var changed = !_sessions.TryGetValue(observation.SessionId, out var current)
                      || !current.SameAs(observation);
        _sessions[observation.SessionId] = observation;
        return changed;
    }

    public AgentSessionObservation? Find(string sessionId)
        => _sessions.GetValueOrDefault(sessionId);

    public IReadOnlyList<AgentSessionObservation> All()
        => _sessions.Values.OrderBy(x => x.SessionId, StringComparer.Ordinal).ToArray();

    public int Count => _sessions.Count;

    /// <summary>
    /// The session behind a claim, and how we know. Null when the claim names no session and no
    /// single live session's repository matches the node's — which is the honest answer, and
    /// leaves the claim behaving exactly as it did before this source existed: a lease that
    /// expires.
    /// </summary>
    /// <param name="repo">The node's alias-resolved <c>org/name</c>, or null for node kinds
    /// that name no repository.</param>
    public (AgentSessionObservation Session, string Link)? FindFor(NodeClaim claim, string? repo)
    {
        if (claim.Session is { Length: > 0 } named)
        {
            return _sessions.TryGetValue(named, out var exact) ? (exact, LinkedBySession) : null;
        }

        if (repo is null) return null;

        // The canonical repository first: a session whose checkout's remote IS the node's
        // repository. The folder name is only consulted for a session whose remote could not be read
        // — it is wrong for any worktree not under .claude/worktrees and any clone checked out under
        // another name, which is why it is the fallback and not the rule.
        var name = repo.Split('/').Last();
        var candidates = _sessions.Values
            .Where(x => SessionStates.IsAlive(x.State))
            .Where(x => x.Repository is { } known
                ? string.Equals(known, repo, StringComparison.OrdinalIgnoreCase)
                : string.Equals(x.Project, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // Exactly one, or we do not guess. Several live sessions on one repository is a real
        // situation (a worktree each) and picking one of them would be worse than saying nothing.
        return candidates.Length == 1 ? (candidates[0], LinkedByTree) : null;
    }
}
