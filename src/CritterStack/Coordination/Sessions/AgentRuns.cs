using CritterStack.Coordination.Repositories;

namespace CritterStack.Coordination.Sessions;

/// <summary>A run the console holds, with everything that can tie it to an agent.</summary>
public record AgentRunSighting(LaneRunView Run, string Repository, string? Tag, string? Session, Gates.LiveRunProgress? Progress = null);

/// <summary>A run in an agent's view, and how it was tied to the agent — see <see cref="AgentRuns"/>. <paramref name="Progress"/> is
/// the console's live count for a run still in flight (memory, never stored); <paramref name="Href"/> the run on the console.</summary>
public record AgentRunView(LaneRunView Run, string Link, Gates.LiveRunProgress? Progress = null, string? Tag = null, string? Href = null);

/// <summary>
/// Which test runs belong to one agent, by the strongest link each has, and saying which:
/// <list type="number">
/// <item><b>session</b> — the run says this session started it (bobcat#389 stamps
/// <c>CLAUDE_CODE_SESSION_ID</c> on <c>run_started</c>). Exact.</item>
/// <item><b>claim</b> — the run's tag is <c>{plan}/{node}</c> of a claim the session holds. The run
/// speaks for work the agent holds, whoever launched it.</item>
/// <item><b>inferred</b> — the run's checkout is the session's tree. A guess, and labelled as one:
/// two agents sharing a checkout both get it, which is exactly the case the session stamp fixes.</item>
/// </list>
/// A run appears once, under its strongest link. Pure, like the roster it hangs off.
/// </summary>
public static class AgentRuns
{
    public const string BySession = "session";
    public const string ByClaim = "claim";
    public const string Inferred = "inferred";

    /// <summary>The most an agent page lists; the run board has the rest.</summary>
    public const int Limit = 10;

    /// <summary>The most the Agents page shows under one session.</summary>
    public const int OnTheBoard = 3;

    /// <summary>Every session's latest runs, for the board: only the sessions something ran for.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<AgentRunView>> ForBoard(
        IEnumerable<AgentSessionView> sessions, IReadOnlyList<AgentRunSighting> runs)
        => sessions
            .Select(s => (s.SessionId, Runs: (IReadOnlyList<AgentRunView>)For(s, runs).Take(OnTheBoard).ToArray()))
            .Where(x => x.Runs.Count > 0)
            .ToDictionary(x => x.SessionId, x => x.Runs, StringComparer.Ordinal);

    public static IReadOnlyList<AgentRunView> For(AgentSessionView session, IEnumerable<AgentRunSighting> runs)
    {
        var claimTags = session.Claims.Select(c => $"{c.Plan}/{c.Node}").ToHashSet(StringComparer.Ordinal);
        var tree = normalize(session.Tree ?? session.Cwd);

        return runs
            .Select(run => new { run, link = linkOf(run) })
            .Where(x => x.link is not null)
            .OrderByDescending(x => x.run.Run.StartedAt ?? DateTimeOffset.MinValue)
            .Take(Limit)
            .Select(x => new AgentRunView(x.run.Run, x.link!, x.run.Progress, x.run.Tag, Plans.NodeRuns.Href(x.run.Run.RunId)))
            .ToArray();

        string? linkOf(AgentRunSighting run)
        {
            if (run.Session is not null && run.Session == session.SessionId) return BySession;
            // A step's run ({plan}/{node}/{step}) is the claim's as much as the node's own.
            if (run.Tag is not null && (claimTags.Contains(run.Tag) || claimTags.Any(t => run.Tag.StartsWith(t + "/", StringComparison.Ordinal)))) return ByClaim;

            // A run stamped by ANOTHER session is that session's, however the paths line up.
            if (run.Session is null && tree is not null && normalize(run.Repository) == tree) return Inferred;
            return null;
        }
    }

    /// <summary>The runs Bobcat stamped with this session's id, newest first: all a session the roster no longer lists can be tied to.</summary>
    public static IReadOnlyList<AgentRunView> Stamped(string sessionId, IEnumerable<AgentRunSighting> runs)
        => runs.Where(x => x.Session == sessionId)
            .OrderByDescending(x => x.Run.StartedAt ?? DateTimeOffset.MinValue)
            .Take(Limit)
            .Select(x => new AgentRunView(x.Run, BySession, x.Progress, x.Tag, Plans.NodeRuns.Href(x.Run.RunId)))
            .ToArray();

    private static string? normalize(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Trim().TrimEnd('/', '\\');
}
