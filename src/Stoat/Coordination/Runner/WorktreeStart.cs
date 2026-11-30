namespace Stoat.Coordination.Runner;

/// <summary>What became of a node's existing worktree when its node was claimed again (stoat#255).</summary>
public enum WorktreeRefreshOutcome
{
    /// <summary>It already carries everything its base has.</summary>
    Current,

    /// <summary>It had no commits of its own and was behind its base, so it moved up to it.</summary>
    FastForwarded,

    /// <summary>It has commits of its own: left as it is, so no work is lost. Said.</summary>
    OwnCommits,

    /// <summary>It has uncommitted changes: left as it is. Said.</summary>
    Dirty,

    /// <summary>git would not move it. Nothing changed. Said.</summary>
    Failed
}

public record WorktreeRefresh(WorktreeRefreshOutcome Outcome, string Detail);

/// <summary>
/// Where a node's worktree starts, for every kind the runner launches (stoat#255, #248's P1). Only issue nodes used to get a
/// fresh base (stoat#143); a gate was cut from whatever the runner's checkout had out, so <c>jfx-gate</c> ran 104 commits behind
/// main on a personal branch and <c>weasel-gate</c> on a branch 33 behind master, and a re-claimed node reused a worktree from an
/// earlier attempt as it stood. Never the checkout's HEAD.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>An issue: the remote's default branch after a fetch, or <c>--base</c>. Its work lands there, through its PR.</item>
/// <item>Any other kind with an integration branch: the integration branch, which carries what has landed.</item>
/// <item>Otherwise the branch the repository releases from: its branch in the plan's <c>repos:</c> (a publish names its own),
/// the freshest copy of it (<see cref="IntegrationBranch.Freshest"/>), else <c>--base</c>, else the remote default.</item>
/// </list>
/// </remarks>
public static class WorktreeStart
{
    /// <param name="repoBranch">The repository's branch in the plan's <c>repos:</c>; for a publish, the branch its pack is of.</param>
    /// <param name="fetch">False names the same ref without fetching, for a judgement made every poll.</param>
    public static string? For(string projectDir, string kind, string? integration, string? repoBranch, string? baseFlag, List<string> errors,
        bool fetch = true)
    {
        if (kind == "issue") return IntegrationBranch.FreshBase(projectDir, baseFlag, errors, fetch);
        if (integration is not null && kind != "publish") return integration;
        if (repoBranch is not null && IntegrationBranch.Freshest(projectDir, repoBranch, fetch) is { } named) return named;

        return IntegrationBranch.FreshBase(projectDir, baseFlag, errors, fetch);
    }

    /// <summary>
    /// ⚠️ A re-claimed node's worktree with no commits of its own never runs on a stale base
    /// (<c>a_reclaimed_worktree_with_no_commits_of_its_own_never_runs_on_a_stale_base</c>), and one with commits of its own, or
    /// with uncommitted changes, is never reset (<c>a_reclaimed_worktree_with_its_own_commits_is_never_reset</c>). Pure.
    /// </summary>
    /// <param name="own">Commits on the worktree's branch that its base does not contain.</param>
    /// <param name="behind">Commits on its base that the worktree's branch does not contain.</param>
    public static WorktreeRefreshOutcome Decide(bool dirty, int own, int behind)
        => (dirty, own, behind) switch
        {
            (true, _, _) => WorktreeRefreshOutcome.Dirty,
            (_, > 0, _) => WorktreeRefreshOutcome.OwnCommits,
            (_, _, <= 0) => WorktreeRefreshOutcome.Current,
            _ => WorktreeRefreshOutcome.FastForwarded
        };

    /// <summary>Bring a node's existing worktree up to <paramref name="start"/> when <see cref="Decide"/> says so, by a
    /// fast-forward and nothing else; say what was done or why not.</summary>
    public static WorktreeRefresh Refresh(string worktree, string start)
    {
        var dirty = IntegrationBranch.git(worktree, "status", "--porcelain").Output.Length > 0;
        int? count(string range) => int.TryParse(IntegrationBranch.git(worktree, "rev-list", "--count", range).Output, out var n) ? n : null;

        if (count($"{start}..HEAD") is not { } own || count($"HEAD..{start}") is not { } behind)
            return new WorktreeRefresh(WorktreeRefreshOutcome.Failed, $"could not compare {worktree} with {start}");

        var shortStart = ShortSha(worktree, start);
        switch (Decide(dirty, own, behind))
        {
            case WorktreeRefreshOutcome.Dirty:
                return new WorktreeRefresh(WorktreeRefreshOutcome.Dirty,
                    $"{worktree} has uncommitted changes, so it is left as it is{(behind > 0 ? $", {behind} commit(s) behind {start} ({shortStart})" : "")}");

            case WorktreeRefreshOutcome.OwnCommits:
                return new WorktreeRefresh(WorktreeRefreshOutcome.OwnCommits,
                    $"{worktree} has {own} commit(s) of its own, so it is left as it is{(behind > 0 ? $", {behind} commit(s) behind {start} ({shortStart})" : "")}");

            case WorktreeRefreshOutcome.Current:
                return new WorktreeRefresh(WorktreeRefreshOutcome.Current, $"{worktree} is level with {start} ({shortStart})");
        }

        var was = ShortSha(worktree, "HEAD");
        var moved = IntegrationBranch.git(worktree, "merge", "--ff-only", "--quiet", start);
        return moved.Exit == 0
            ? new WorktreeRefresh(WorktreeRefreshOutcome.FastForwarded, $"fast-forwarded {worktree} from {was} to {start} ({shortStart}), {behind} commit(s)")
            : new WorktreeRefresh(WorktreeRefreshOutcome.Failed, $"could not fast-forward {worktree} to {start}: {moved.Error}");
    }

    /// <summary>A ref's commit, abbreviated, for a line a person reads; <c>?</c> when it cannot be read.</summary>
    public static string ShortSha(string directory, string reference)
        =>IntegrationBranch.git(directory, "rev-parse", "--short", $"{reference}^{{commit}}") is { Exit: 0, Output: { Length: > 0 } sha } ? sha : "?";
}
