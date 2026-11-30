namespace Stoat.Coordination.Claims;

/// <summary>Why the runner resumed a node's agent on its own pull request (stoat#262, design #248 case 1.1): the budget it spends.</summary>
public static class FixCauses
{
    /// <summary>The agent's own: a new head it pushed that conflicts, red CI, an owed gate. Spends <c>--max-fix-attempts</c>.</summary>
    public const string Own = "own";

    /// <summary>Someone else's merge: a conflict or <c>behind</c> on a head the agent did not change since the PR was last mergeable, with
    /// PRs merged to the base since. Spends <c>--max-rebases</c>, one per pair of PR head and base tip.</summary>
    public const string BaseMoved = "base-moved";

    public static bool IsKnown(string? cause) => cause is Own or BaseMoved;
}

/// <summary>The key a resume is spent on (stoat#132, #262): one per PR head for the agent's own fix, one per PR head AND base tip for a rebase
/// someone else's merge caused, so each new merge to the base buys one rebase and the same pair is never rebased twice.</summary>
public static class FixKeys
{
    /// <summary>"owner/repo#n@head", or "owner/repo#n@head+tip" for a base-moved rebase.</summary>
    public static string For(string pullRequest, string head, string? baseTip = null)
        => baseTip is null ? $"{pullRequest}@{head}" : $"{pullRequest}@{head}+{baseTip}";
}

/// <summary>
/// The runner resumed a node's agent on its own pull request (stoat#262): which budget it spent and how much of it. ASSERTED, by the runner, on the
/// node's CLAIM stream like <see cref="AttemptCostReported"/>, and it outlives the claim, so a restarted runner rebuilds the budget from the store
/// rather than starting it over. It moves no status.
/// </summary>
/// <param name="Cause"><see cref="FixCauses.Own"/> or <see cref="FixCauses.BaseMoved"/>.</param>
/// <param name="Attempt">Which attempt of that budget this resume is, from 1.</param>
/// <param name="Max">The budget it was spent against (<c>--max-fix-attempts</c> or <c>--max-rebases</c>).</param>
/// <param name="Head">The PR head the agent was resumed on.</param>
/// <param name="PullRequest">"owner/repo#n".</param>
/// <param name="By">Who spent it: the runner's identity, or a person granting one more (#248 request 6b).</param>
/// <param name="BaseTip">The base tip a base-moved rebase was spent on (the newest merge to the base), so "one per head and base tip" survives a restart.</param>
public record FixAttemptReported(string Cause, int Attempt, int Max, string Head, string PullRequest, string By, DateTimeOffset At, string? BaseTip = null)
{
    public string Key => FixKeys.For(PullRequest, Head, Cause == FixCauses.BaseMoved ? BaseTip : null);
}

/// <summary>A resume that spent nothing after all (stoat#262): it stopped on a usage limit (stoat#144) or ended on a person's question (stoat#264),
/// so its attempt is given back. <paramref name="Key"/> is the spent <see cref="FixAttemptReported.Key"/>.</summary>
public record FixAttemptGivenBack(string Key, string By, DateTimeOffset At);

/// <summary>A person restarted the node (stoat#102's <c>restart-node</c>): it starts over, fix budgets included (stoat#262).</summary>
public record FixAttemptsCleared(string By, DateTimeOffset At);

/// <summary>How much of one budget a node has spent (stoat#262), and on which PR the latest was: the card's <c>rebase 1/5</c> or <c>fix 2/2</c>.</summary>
/// <param name="Pr">The number of the PR the latest attempt of this budget was spent on.</param>
public record FixBudgetCount(int Used, int Max, int Pr)
{
    public bool Spent => Used >= Max;
}

/// <summary>
/// A node's fix budgets (stoat#262), folded from its claim stream: what the card's PR line says and what a restarted runner starts from. Null on a
/// node no agent was ever resumed on.
/// </summary>
/// <param name="Fix">The agent's own fixes: CI, an owed gate, a conflict it made.</param>
/// <param name="Rebase">Rebases someone else's merge caused.</param>
/// <param name="Spent">Every key still spent (<see cref="FixKeys"/>): the heads, and the head and base tip pairs, already resumed on.</param>
public record FixBudgetView(FixBudgetCount? Fix, FixBudgetCount? Rebase, IReadOnlyList<string> Spent)
{
    public static FixBudgetView? Of(IReadOnlyList<FixAttemptReported>? attempts)
    {
        if (attempts is not { Count: > 0 }) return null;
        return new FixBudgetView(count(attempts, FixCauses.Own), count(attempts, FixCauses.BaseMoved), attempts.Select(x => x.Key).Distinct(StringComparer.Ordinal).ToList());
    }

    private static FixBudgetCount? count(IReadOnlyList<FixAttemptReported> attempts, string cause)
    {
        var mine = attempts.Where(x => x.Cause == cause).ToList();
        if (mine.Count == 0) return null;

        var latest = mine[^1];
        var hash = latest.PullRequest.LastIndexOf('#');
        return new FixBudgetCount(mine.Count, latest.Max, hash >= 0 && int.TryParse(latest.PullRequest[(hash + 1)..], out var number) ? number : 0);
    }
}
