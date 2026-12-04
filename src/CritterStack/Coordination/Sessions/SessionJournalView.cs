using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Memories;

namespace CritterStack.Coordination.Sessions;

/// <summary>What a session did, oldest first, and where each line came from.</summary>
public record SessionJournalView(string SessionId, IReadOnlyList<JournalLine> Lines)
{
    public bool IsEmpty => Lines.Count == 0;
}

/// <param name="Source">Where the line came from: <c>hook</c> (Claude Code reported it), <c>claim</c>,
/// <c>memory</c> (the agent recorded it) or <c>run</c> — so a reader can tell an agent's own words
/// from what was observed.</param>
public record JournalLine(string Kind, DateTimeOffset At, string Title, string? Detail, string? Link, string Source);

/// <summary>
/// A session's memory at metadata depth: the hook-captured journal joined with what critterstack
/// already holds about the session, rather than a second copy of it. Pure, like the roster.
/// </summary>
/// <remarks>
/// <para>
/// <b>Claims are the latest per node.</b> A claim stream's snapshot is its current claim, so a node
/// this session claimed, released, and someone else then claimed reads as the other session's. The
/// hook journal does not try to remember claims itself: a second record of a claim is a second
/// thing to disagree with the first.
/// </para>
/// </remarks>
public static class SessionJournals
{
    public static SessionJournalView For(
        string sessionId,
        SessionJournal? journal,
        IEnumerable<NodeClaim> claims,
        IEnumerable<MemoryRecord> memories,
        IEnumerable<AgentRunView> runs)
    {
        var lines = new List<JournalLine>();

        if (journal is not null)
        {
            lines.AddRange(journal.Entries.Select(e => new JournalLine(e.Kind, e.At, e.Title, e.Detail, e.Link, "hook")));
        }

        foreach (var claim in claims.Where(c => c.Session == sessionId))
        {
            lines.Add(new JournalLine(JournalKinds.Claim, claim.ClaimedAt, $"claimed {claim.Plan}/{claim.NodeId}",
                claim.Note, $"/plans/{Uri.EscapeDataString(claim.Plan)}", "claim"));
        }

        foreach (var memory in memories)
        {
            lines.Add(new JournalLine(JournalKinds.Memory, memory.CreatedAt, memory.Title,
                MemoryWire.Kind(memory.Kind), $"/memories/{Uri.EscapeDataString(memory.MemoryId)}", "memory"));
        }

        foreach (var run in runs.Where(r => r.Run.StartedAt is not null))
        {
            lines.Add(new JournalLine(JournalKinds.Run, run.Run.StartedAt!.Value, $"ran {run.Run.Suite}",
                $"{run.Run.Verdict} ({run.Link})", $"/runs/{run.Run.RunId}", "run"));
        }

        return new SessionJournalView(sessionId, lines.OrderBy(x => x.At).ThenBy(x => x.Kind, StringComparer.Ordinal).ToList());
    }
}
