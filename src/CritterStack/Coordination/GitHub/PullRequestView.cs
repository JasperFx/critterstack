namespace CritterStack.Coordination.GitHub;

/// <summary>
/// One pull request as everything downstream reads it: the card's PR line, the "needs a human"
/// strip and the MCP node payloads all take this one shape, so a person and an agent
/// can never be shown two different answers about the same PR. Built per status read from the stored observation (its
/// settled facts) and the sweep's memory (what moves with each check).
/// </summary>
/// <param name="Number">The PR number; <see cref="Url"/> is its page.</param>
/// <param name="State"><c>open</c>, <c>draft</c> (open, and marked draft), <c>merged</c>, or <c>closed</c> (closed
/// without merging: the abandoned case, which the card shows in red).</param>
/// <param name="Checks">The head commit's rolled-up CI verdict (success / failure / error / pending / expected), or null with no CI.</param>
/// <param name="CheckCounts">The same CI counted, from the sweep's memory; null before the first sweep or with no checks.</param>
/// <param name="FailingChecks">The checks failing on the head commit, by name, from the sweep's memory; empty when none fail
/// or before the first sweep.</param>
/// <param name="Review">GitHub's review decision: <c>approved</c>, <c>changes_requested</c> or <c>review_required</c>; null
/// when the repository asks for none and nobody has reviewed.</param>
/// <param name="Mergeable"><c>mergeable</c> or <c>conflicting</c>; null while GitHub is still working it out.</param>
/// <param name="MergeState">GitHub's <c>mergeStateStatus</c>, lower-case (<c>clean</c>, <c>behind</c>, <c>dirty</c>, <c>blocked</c>,
/// <c>unstable</c>, …), from the sweep's memory.</param>
/// <param name="HeadSha">The head commit, or null before it was observed.</param>
/// <param name="Base">The branch it targets.</param>
/// <param name="FailingTests">The failing tests its failing checks name in their annotations; empty when none do.</param>
/// <param name="BaseRed">Its base is the repository's default branch and that is red; null otherwise.</param>
/// <param name="MergeCommit">The commit its merge made on the base, once merged; null otherwise.</param>
/// <param name="ResolvedAt">The head that last resolved a conflict on it: a head pushed while it conflicted. Stored on the
/// observation, so a restart never forgets it.</param>
/// <param name="FailedChecks">The same failing checks, each with how it ended (<c>failure</c>, <c>cancelled</c>, <c>timed_out</c>,
/// …): a job cancelled at its time cap reads apart from a test failure (critterstack#38). Empty when none fail.</param>
/// <param name="ResolvedUntested">With its repository's CI off on purpose, it carries a conflict resolution and the commit gate
/// has not passed on its head: merge-on-green waits for that. Never set with CI on, where CI runs on every head.</param>
/// <param name="Title">The PR's own title, from the sweep's memory (critterstack#61), never stored; null until the first sweep after a
/// restart. A merge line leads with it, since a PR closing six issues is not any one of them.</param>
/// <param name="MayCancel">The failed checks its repository lets end cancelled or timed out without blocking a merge (critterstack#44), each
/// with how it ended; null when none. When every failed check is one of them, <see cref="Checks"/> reads as if they had passed.</param>
/// <param name="ObservedChecks">GitHub's own roll-up when <see cref="MayCancel"/> changed what <see cref="Checks"/> says; null otherwise.</param>
public record PullRequestView(
    int Number,
    string Url,
    string State,
    string? Checks,
    CheckCounts? CheckCounts,
    IReadOnlyList<string> FailingChecks,
    string? Review,
    string? Mergeable,
    string? MergeState,
    string? HeadSha,
    DateTimeOffset? MergedAt,
    string? Base,
    IReadOnlyList<string>? FailingTests = null,
    BaseRedView? BaseRed = null,
    string? MergeCommit = null,
    string? ResolvedAt = null,
    bool ResolvedUntested = false,
    IReadOnlyList<FailedCheck>? FailedChecks = null,
    string? Title = null,
    IReadOnlyList<FailedCheck>? MayCancel = null,
    string? ObservedChecks = null)
{
    public bool IsOpen => State is "open" or "draft";

    /// <summary>GitHub cannot merge it as it stands: its branch conflicts with the base (<c>conflicting</c>, or the
    /// merge state <c>dirty</c>).</summary>
    public bool Conflicts => Mergeable == "conflicting" || MergeState == "dirty";

    /// <summary>The base has moved on and the repository requires a branch to be up to date before it merges.</summary>
    public bool Behind => !Conflicts && MergeState == "behind";

    public bool CiFailing => Checks is "failure" or "error";

    /// <summary>
    /// A person can review and merge it now (critterstack#61): open, not a draft, no conflicts, CI not failing (running is fine). Before
    /// that it is no person's merge: it is stuck on the agent side, and its node's stance says why (<see cref="Plans.NodeStances"/>).
    /// </summary>
    public bool ReadyForReview => State == "open" && !Conflicts && !CiFailing;

    /// <summary>
    /// Red because its base is: its CI fails, and every check failing on it fails on the default branch too. No
    /// agent can fix that in its own PR; the fix belongs on main. Unknown failing checks (before the first sweep) are not this.
    /// </summary>
    public bool RedOnBase => CiFailing && BaseRed is { } red && FailingChecks.Count > 0 && FailingChecks.All(x => red.Checks.Contains(x));

    /// <param name="defaultBranch">The repository's default branch as the sweep last saw it, when it did.</param>
    public static PullRequestView From(string repo, ClosingPr pr, PullRequestLive? live, (DefaultBranchHealth Health, BaseRedView? Red)? defaultBranch = null)
        => new(pr.Number, UrlFor(repo, pr.Number),
            pr.Merged ? "merged" : pr.State == "closed" ? "closed" : pr.Draft ? "draft" : "open",
            pr.Checks, live?.Counts, live?.FailingChecks ?? [], pr.Review, pr.Mergeable, live?.MergeState, pr.HeadSha, pr.MergedAt,
            pr.Base, live?.FailingTests ?? [], baseRed(pr.Base, defaultBranch), pr.MergeCommit, pr.ResolvedAt,
            FailedChecks: live?.FailedChecks ?? [], Title: live?.Title);

    /// <summary>A <c>pr</c> node's own pull request, from its observation.</summary>
    public static PullRequestView From(string repo, int number, GitHubObservation observation, PullRequestLive? live,
        (DefaultBranchHealth Health, BaseRedView? Red)? defaultBranch = null)
        => new(number, UrlFor(repo, number),
            observation.State switch { "merged" => "merged", "closed" => "closed", _ => observation.Draft ? "draft" : "open" },
            observation.Checks, live?.Counts, live?.FailingChecks ?? [], observation.Review, observation.Mergeable, live?.MergeState,
            observation.HeadSha, observation.MergedAt, observation.Base, live?.FailingTests ?? [], baseRed(observation.Base, defaultBranch),
            observation.MergeCommit, observation.ResolvedAt, FailedChecks: live?.FailedChecks ?? [], Title: observation.Title ?? live?.Title);

    /// <summary>
    /// Stamped where the node's repository and gate evidence are both in hand. Only with CI off: nothing else tests a
    /// resolution there, and weasel#802's web-editor merge dropped a line that only the gate caught. <paramref name="testedOn"/> says
    /// whether the repository's commit gate passed on a head (<see cref="Gates.LocalGates.PassedOn"/>).
    /// </summary>
    public PullRequestView WithResolutionTested(Repositories.CiOffView? ciOff, Func<string, bool> testedOn)
        => this with { ResolvedUntested = IsOpen && ciOff is not null && ResolvedAt is not null && !(HeadSha is { } head && testedOn(head)) };

    /// <summary>
    /// Read against the checks its repository lets end cancelled or timed out (critterstack#44): when every failed check is one of
    /// them, its CI reads <c>success</c> (or <c>pending</c> while anything still runs), GitHub's own word kept in
    /// <see cref="ObservedChecks"/>. A check that FAILED, a failed check that is not on the list, or failed checks not yet read (after a
    /// restart, before the first sweep) leave it as GitHub says.
    /// </summary>
    public PullRequestView WithMayCancel(IReadOnlyCollection<string>? patterns)
    {
        var (checks, tolerated) = MayCancelChecks.Effective(Checks, FailedChecks, CheckCounts, patterns);
        return tolerated.Count == 0
            ? this
            : this with { MayCancel = tolerated, Checks = checks, ObservedChecks = checks != Checks ? Checks : null };
    }

    /// <summary>"resolved at 1a2b3c4, not tested": what the card's PR line says.</summary>
    public string? Untested => ResolvedUntested && ResolvedAt is { } at ? $"resolved at {at[..Math.Min(7, at.Length)]}, not tested" : null;

    /// <summary>The red default branch, when it is this PR's base (or the PR's base is not known yet).</summary>
    private static BaseRedView? baseRed(string? @base, (DefaultBranchHealth Health, BaseRedView? Red)? defaultBranch)
        => defaultBranch is { Red: { } red } && (@base is null || @base == red.Branch) ? red : null;

    public static string UrlFor(string repo, int number) => $"https://github.com/{repo}/pull/{number}";
}

/// <summary>
/// The checks a repository lets end cancelled or timed out without blocking a merge (critterstack#44), matched by name, <c>*</c> a wildcard.
/// Only those two endings: a check that failed is a failure whatever the list says.
/// </summary>
public static class MayCancelChecks
{
    public static readonly IReadOnlyList<string> Endings = ["cancelled", "timed_out"];

    /// <summary>
    /// The CI verdict read against the patterns: GitHub's <paramref name="checks"/> when any failed check is not one they let pass, else
    /// <c>success</c>, or <c>pending</c> while a check still runs. With the failed checks unknown (null), GitHub's word stands.
    /// </summary>
    public static (string? Checks, IReadOnlyList<FailedCheck> Tolerated) Effective(string? checks, IReadOnlyList<FailedCheck>? failed,
        CheckCounts? counts, IReadOnlyCollection<string>? patterns)
    {
        var tolerated = Tolerated(failed, patterns);
        if (tolerated.Count == 0 || checks is not ("failure" or "error") || tolerated.Count != failed!.Count) return (checks, tolerated);
        return (counts is { Running: > 0 } ? "pending" : "success", tolerated);
    }

    /// <summary>The failed checks the patterns let pass, in the order given; empty when none.</summary>
    public static IReadOnlyList<FailedCheck> Tolerated(IReadOnlyList<FailedCheck>? failed, IReadOnlyCollection<string>? patterns)
        => failed is not { Count: > 0 } || patterns is not { Count: > 0 }
            ? []
            : failed.Where(x => Endings.Contains(x.Conclusion) && patterns.Any(p => Matches(p, x.Name))).ToArray();

    /// <summary>The check's name matches the pattern: equal, ignoring case, with <c>*</c> standing for any run of characters.</summary>
    public static bool Matches(string pattern, string name)
    {
        var parts = pattern.Split('*');
        if (parts.Length == 1) return string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase);

        var at = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i == 0)
            {
                if (!name.StartsWith(part, StringComparison.OrdinalIgnoreCase)) return false;
                at = part.Length;
                continue;
            }

            if (i == parts.Length - 1)
                return name.Length - at >= part.Length && name.EndsWith(part, StringComparison.OrdinalIgnoreCase);

            var found = name.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return false;
            at = found + part.Length;
        }

        return true;
    }
}
