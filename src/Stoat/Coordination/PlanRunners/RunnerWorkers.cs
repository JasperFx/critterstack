namespace Stoat.Coordination.PlanRunners;

/// <summary>
/// One agent process a runner started and still holds (stoat#271, design #246): the runner's own word about its own processes, reported
/// on every status. It carries no state or health on purpose: whether the session is running, idle or gone is the session probe's word,
/// and a worker whose session the probe finds stopped is shown stopped under its runner.
/// </summary>
/// <param name="Session">The session its claim was made with, or null from a launcher that takes no preset session.</param>
/// <param name="Attempt">The node's launch attempt this runner is on; 0 when this runner launched none on it (a node it took over after a
/// restart, still working the PR an earlier runner's agent opened).</param>
/// <param name="MaxAttempts">The runner's <c>--max-attempts</c>.</param>
/// <param name="Kind">Why it is running, one of <see cref="RunnerWorkerKinds.All"/>.</param>
/// <param name="FixAttempt">On a follow-up kind: which attempt of the budget its cause spends (<c>--max-fix-attempts</c>, or
/// <c>--max-rebases</c> for a rebase another PR's merge made necessary), never a launch attempt. Null on any other kind.</param>
/// <param name="MaxFixAttempts">That budget's size, a person's granted attempt included.</param>
/// <param name="Log">Where its output goes, on the runner's host.</param>
public record RunnerWorker(string Node, string? Session, string Worktree, int Attempt, int MaxAttempts, string Kind, DateTimeOffset StartedAt,
    string? Model = null, int? FixAttempt = null, int? MaxFixAttempts = null, string? Log = null);

/// <summary>Why a runner's agent is running (stoat#271).</summary>
public static class RunnerWorkerKinds
{
    /// <summary>A fresh attempt on a ready node.</summary>
    public const string Launch = "launch";

    /// <summary>Resumed on its PR's red CI (stoat#129).</summary>
    public const string FixCi = "fix-ci";

    /// <summary>Resumed to rebase a PR that conflicts or is behind (stoat#132, #262).</summary>
    public const string Rebase = "rebase";

    /// <summary>Resumed to pass the commit gate it owes on its PR's head (stoat#189).</summary>
    public const string FixGate = "fix-gate";

    /// <summary>Resumed, with CI off, to run the commit gate on a conflict resolution nothing has tested (stoat#268).</summary>
    public const string TestResolution = "test-resolution";

    /// <summary>Resumed with a person's answer to the question it left (stoat#141, #230).</summary>
    public const string Answer = "answer";

    /// <summary>Resumed where a usage limit stopped it (stoat#144).</summary>
    public const string Continue = "continue";

    /// <summary>Stopped and resumed once because it stalled on its fix (stoat#143).</summary>
    public const string Restart = "restart";

    /// <summary>A fresh worker rebasing a PR whose agent cannot be resumed (stoat#266).</summary>
    public const string Resolve = "resolve";

    /// <summary>A base fix resuming the session that merged the change which turned the base red (stoat#260, decision 10).</summary>
    public const string BaseFix = "base-fix";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Launch, FixCi, Rebase, FixGate, TestResolution, Answer, Continue, Restart, Resolve, BaseFix
    };

    /// <summary>The kinds that spend a fix budget, whose own attempt count is a fix attempt, never a launch.</summary>
    public static readonly IReadOnlySet<string> FollowUps = new HashSet<string>(StringComparer.Ordinal)
    {
        FixCi, Rebase, FixGate, TestResolution, Restart, Resolve
    };
}

/// <summary>
/// What a runner holds about one agent it started, without the process: the fields of its running-agent record the status reports.
/// </summary>
/// <param name="Attempt">The record's own count: the launch attempt for a launch or a base fix, the fix attempt for a follow-up kind, 0 for an
/// answer or a continue, which spend nothing.</param>
/// <param name="MaxFixAttempts">The budget a follow-up spends; null on any other kind.</param>
public record RunnerAgent(string Node, string Kind, int Attempt, string Worktree, DateTimeOffset StartedAt, string? Session = null,
    string? Model = null, int? MaxFixAttempts = null, string? Log = null);

public static class RunnerWorkers
{
    /// <summary>
    /// The workers a runner reports (stoat#271), pure: one per agent it holds, by node. A follow-up's own count is its fix attempt, and its launch
    /// attempt is the node's, from <paramref name="attempts"/>, so a resume never reads as a new launch.
    /// </summary>
    /// <param name="attempts">The launch attempts this runner has made per node.</param>
    /// <param name="maxAttempts">Its <c>--max-attempts</c>.</param>
    public static IReadOnlyList<RunnerWorker> For(IEnumerable<RunnerAgent> agents, IReadOnlyDictionary<string, int> attempts, int maxAttempts)
        => agents
            .OrderBy(x => x.Node, StringComparer.Ordinal)
            .Select(x => worker(x, attempts, maxAttempts))
            .ToList();

    private static RunnerWorker worker(RunnerAgent agent, IReadOnlyDictionary<string, int> attempts, int maxAttempts)
    {
        var launched = attempts.GetValueOrDefault(agent.Node);
        var followUp = RunnerWorkerKinds.FollowUps.Contains(agent.Kind);
        var attempt = agent.Kind is RunnerWorkerKinds.Launch or RunnerWorkerKinds.BaseFix ? Math.Max(agent.Attempt, launched) : launched;

        return new RunnerWorker(agent.Node, agent.Session, agent.Worktree, attempt, maxAttempts, agent.Kind, agent.StartedAt, agent.Model,
            followUp ? agent.Attempt : null, followUp ? agent.MaxFixAttempts : null, agent.Log);
    }
}
