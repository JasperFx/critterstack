namespace CritterStack.Coordination.Sessions;

/// <summary>
/// When each session last DID something, as the session sweep read it from its transcript's tail. The stored
/// observation's <see cref="AgentSessionObservation.LastActivityAt"/> is as old as the last transition, because
/// <see cref="AgentSessionObservation.SameAs"/> ignores activity so a tool call is never an event; this keeps the fresh reading
/// the sweep used to throw away, the way <see cref="GitHub.CheckCountsCache"/> keeps CI counts. Memory only, never stored, and
/// empty after a restart until the first sweep.
/// </summary>
public sealed class SessionActivityCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _bySession = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SessionLine> _said = new(StringComparer.Ordinal);

    /// <summary>The agent's last line of text the sweep read (critterstack#66). Never moves backwards, like the activity.</summary>
    public void RecordSaid(string sessionId, SessionLine said)
    {
        lock (_gate)
        {
            if (!_said.TryGetValue(sessionId, out var known) || said.At >= known.At) _said[sessionId] = said;
        }
    }

    /// <summary>What the session last said, or null when no sweep of this process has read a line of its text.</summary>
    public SessionLine? SaidBy(string sessionId)
    {
        lock (_gate) return _said.GetValueOrDefault(sessionId);
    }

    /// <summary>What the sweep read for one session. Never moves backwards: a tail read during a rewrite says less, not earlier.</summary>
    public void Record(string sessionId, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_bySession.TryGetValue(sessionId, out var known) || at > known) _bySession[sessionId] = at;
        }
    }

    /// <summary>Every session's latest activity the sweep read.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> All()
    {
        lock (_gate) return new Dictionary<string, DateTimeOffset>(_bySession, StringComparer.Ordinal);
    }

    /// <summary>The latest activity the sweep read for the session, or null when no sweep of this process has seen it.</summary>
    public DateTimeOffset? For(string sessionId)
    {
        lock (_gate) return _bySession.TryGetValue(sessionId, out var at) ? at : null;
    }

    /// <summary>
    /// The session's last activity: the newer of what the sweep read and the stored last transition. Never older than the
    /// transition, since the store may have been written by another process, or before this one started, and its word stands
    /// until a sweep reads something later.
    /// </summary>
    public DateTimeOffset? ActiveAt(AgentSessionObservation session)
        => Newer(For(session.SessionId), session.LastActivityAt);

    public static DateTimeOffset? Newer(DateTimeOffset? live, DateTimeOffset? stored)
        => live is { } a && stored is { } b ? (a > b ? a : b) : live ?? stored;
}
