using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.Sessions;

/// <summary>A run the console holds, with everything that can tie it to an agent.</summary>
public record AgentRunSighting(LaneRunView Run, string Repository, string? Tag, string? Session);

/// <summary>A run in an agent's view, and how it was tied to the agent — see <see cref="AgentRuns"/>.</summary>
public record AgentRunView(LaneRunView Run, string Link);

/// <summary>
/// Which test runs belong to one agent (stoat#76), by the strongest link each has, and saying which:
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

    public static IReadOnlyList<AgentRunView> For(AgentSessionView session, IEnumerable<AgentRunSighting> runs)
    {
        var claimTags = session.Claims.Select(c => $"{c.Plan}/{c.Node}").ToHashSet(StringComparer.Ordinal);
        var tree = normalize(session.Tree ?? session.Cwd);

        return runs
            .Select(run => new { run, link = linkOf(run) })
            .Where(x => x.link is not null)
            .OrderByDescending(x => x.run.Run.StartedAt ?? DateTimeOffset.MinValue)
            .Take(Limit)
            .Select(x => new AgentRunView(x.run.Run, x.link!))
            .ToArray();

        string? linkOf(AgentRunSighting run)
        {
            if (run.Session is not null && run.Session == session.SessionId) return BySession;
            // A step's run (stoat#99, {plan}/{node}/{step}) is the claim's as much as the node's own.
            if (run.Tag is not null && (claimTags.Contains(run.Tag) || claimTags.Any(t => run.Tag.StartsWith(t + "/", StringComparison.Ordinal)))) return ByClaim;

            // A run stamped by ANOTHER session is that session's, however the paths line up.
            if (run.Session is null && tree is not null && normalize(run.Repository) == tree) return Inferred;
            return null;
        }
    }

    private static string? normalize(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : path.Trim().TrimEnd('/', '\\');
}
