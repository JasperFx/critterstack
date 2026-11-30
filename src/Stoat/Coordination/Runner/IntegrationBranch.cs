using System.Diagnostics;

namespace Stoat.Coordination.Runner;

public enum IntegrationOutcome
{
    /// <summary>The node's branch is already in the integration branch: nothing to do.</summary>
    AlreadyIntegrated,

    /// <summary>The node's branch has no commits the integration branch lacks.</summary>
    NothingToIntegrate,

    /// <summary>Rebased onto the integration branch and fast-forwarded: history stays linear.</summary>
    Rebased,

    /// <summary>The rebase conflicted, so it was aborted and the node landed as a merge commit.</summary>
    Merged,

    /// <summary>Neither the rebase nor the merge applied. Both were aborted; nothing moved.</summary>
    Conflicted,

    /// <summary>Something else stopped it: a dirty tree, a git error. Nothing moved.</summary>
    Failed,

    /// <summary>The integration branch had nothing of its own, so it simply moved up to the commit (stoat#108).</summary>
    FastForwarded
}

/// <summary>Which copy of a named branch a worktree is cut from (stoat#255).</summary>
public enum BranchPick
{
    /// <summary>Neither the local branch nor origin's exists.</summary>
    None,

    /// <summary>The local branch: it has commits origin lacks.</summary>
    Local,

    /// <summary>Origin's: the local branch is missing, level with it or behind it.</summary>
    Remote
}

public record IntegrationResult(IntegrationOutcome Outcome, string Detail)
{
    public bool Landed => Outcome is IntegrationOutcome.Rebased or IntegrationOutcome.Merged or IntegrationOutcome.AlreadyIntegrated
        or IntegrationOutcome.FastForwarded;
}

/// <summary>
/// A plan's integration branch (stoat#100): where run-plan lands each finished node's work, so
/// parallel nodes on one PR come together without a person merging each. Never the default branch
/// (<see cref="PlanParser.ValidateBranch"/>); the PR from it to main stays a person's.
/// </summary>
/// <remarks>
/// <para>
/// <b>Rebase first, merge if necessary</b> (decided 2026-10-14): the node's branch is rebased onto
/// the integration branch and fast-forwarded, which keeps history linear. Only a rebase that conflicts
/// is aborted and retried as a <c>--no-ff</c> merge commit, which can apply where a commit-by-commit
/// replay cannot (a change made and then undone, say). A merge that conflicts too is aborted, and the
/// node is parked for a person. The runner never resolves a conflict.
/// </para>
/// <para>
/// All of it happens in a worktree the runner owns for the integration branch, never in a person's
/// checkout. Whether a node is integrated is asked of git (<c>merge-base --is-ancestor</c>), never
/// remembered, so a second run finds the first one's work exactly where it left it.
/// </para>
/// </remarks>
public static class IntegrationBranch
{
    /// <summary>
    /// Make sure the integration branch exists and has a worktree the runner owns at
    /// <paramref name="worktree"/>. Refused when the branch is checked out somewhere else: landing work
    /// under a person's working tree would change it beneath them.
    /// </summary>
    /// <remarks>
    /// A missing branch is cut from <paramref name="baseRef"/> (<c>--base</c>) or, by default, from the
    /// remote's default branch after a fetch — never from the checkout's HEAD (stoat#106). A shared
    /// checkout is routinely on somebody else's branch with unmerged work, and every node's worktree
    /// would inherit it. A branch that already exists is used as it is, and <paramref name="cutFrom"/>
    /// is null; otherwise it names the ref and commit the branch was cut from, for the start-up line.
    /// </remarks>
    public static bool Prepare(string projectDir, string branch, string worktree, List<string> errors,
        out string? cutFrom, string? baseRef = null)
    {
        cutFrom = null;

        var checkedOut = checkedOutAt(projectDir, branch);
        if (checkedOut is not null && !samePath(checkedOut, worktree))
        {
            errors.Add($"the integration branch '{branch}' is checked out at {checkedOut} — run-plan lands work on it in a worktree of its own, so switch that checkout to another branch first");
            return false;
        }

        if (!BranchExists(projectDir, branch))
        {
            var start = baseRef ?? defaultBase(projectDir, errors);
            if (start is null) return false;

            var commit = git(projectDir, "rev-parse", "--verify", "--quiet", $"{start}^{{commit}}");
            if (commit.Exit != 0)
            {
                errors.Add($"could not create the integration branch '{branch}': '{start}' is not a commit in {projectDir}");
                return false;
            }

            // --no-track: cut from origin/main, the branch must not adopt main as its upstream.
            if (git(projectDir, "branch", "--no-track", branch, commit.Output) is { Exit: not 0 } created)
            {
                errors.Add($"could not create the integration branch '{branch}': {created.Error}");
                return false;
            }

            cutFrom = $"{start} ({commit.Output[..Math.Min(9, commit.Output.Length)]})";
        }

        if (!Directory.Exists(worktree) && git(projectDir, "worktree", "add", worktree, branch) is { Exit: not 0 } added)
        {
            errors.Add($"could not make a worktree for '{branch}' at {worktree}: {added.Error}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// A fresh starting point (stoat#143; every worktree kind since stoat#255, and a new integration branch): the remote's
    /// default branch after a fetch, or <paramref name="baseRef"/>; for a repository with no <c>origin</c>, its local
    /// <c>main</c> / <c>master</c>. Never the checkout's HEAD, which may be far behind or on someone else's branch. Null, with
    /// the reason, when there is none: <c>--base</c> names it then.
    /// </summary>
    /// <param name="fetch">False names the same ref without fetching, for a judgement made every poll.</param>
    public static string? FreshBase(string projectDir, string? baseRef, List<string> errors, bool fetch = true)
    {
        if (baseRef is not null)
        {
            if (fetch && git(projectDir, "remote", "get-url", "origin").Exit == 0) git(projectDir, "fetch", "--quiet", "origin");
            return baseRef;
        }

        return defaultBase(projectDir, errors, fetch);
    }

    /// <summary>
    /// The freshest copy of a named branch (stoat#255), after a fetch: <c>origin/{branch}</c> when the local branch is missing or
    /// has nothing origin lacks (a local <c>main</c> nobody pulls is how new worktrees were cut stale), the local branch when it
    /// carries commits origin does not have (the runner's own pin commits, stoat#219). Null when neither exists.
    /// </summary>
    /// <param name="fetch">False reads what is already fetched, for a judgement made every poll.</param>
    public static string? Freshest(string projectDir, string branch, bool fetch = true)
    {
        var hasOrigin = git(projectDir, "remote", "get-url", "origin").Exit == 0;
        if (fetch && hasOrigin) git(projectDir, "fetch", "--quiet", "origin");

        var local = git(projectDir, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}").Exit == 0;
        var remote = hasOrigin && git(projectDir, "rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{branch}").Exit == 0;
        var localOnly = local && remote
                        && int.TryParse(git(projectDir, "rev-list", "--count", $"refs/remotes/origin/{branch}..refs/heads/{branch}").Output, out var n)
            ? n
            : 0;

        return Pick(local, remote, localOnly) switch
        {
            BranchPick.Local => branch,
            BranchPick.Remote => $"origin/{branch}",
            _ => null
        };
    }

    /// <summary>
    /// Which copy of a branch a worktree starts from (stoat#255), pure: the local branch only when it has commits origin lacks,
    /// since those were made here on purpose; otherwise origin's, which is then at least as new.
    /// </summary>
    /// <param name="localOnly">Commits on the local branch that origin's does not contain.</param>
    public static BranchPick Pick(bool local, bool remote, int localOnly)
        => (local, remote) switch
        {
            (false, false) => BranchPick.None,
            (true, false) => BranchPick.Local,
            (false, true) => BranchPick.Remote,
            _ => localOnly > 0 ? BranchPick.Local : BranchPick.Remote
        };

    private static string? defaultBase(string projectDir, List<string> errors, bool fetch = true)
    {
        if (git(projectDir, "remote", "get-url", "origin").Exit == 0)
        {
            if (fetch && git(projectDir, "fetch", "--quiet", "origin") is { Exit: not 0 } fetched)
            {
                errors.Add($"could not fetch origin to cut from its default branch: {fetched.Error} — pass --base <ref> to name the starting point");
                return null;
            }

            // refs/remotes/origin/HEAD is set by clone; a repository that was not cloned may lack it.
            var head = git(projectDir, "symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD");
            if (head.Exit == 0 && head.Output.Length > 0) return head.Output;

            foreach (var candidate in new[] { "origin/main", "origin/master" })
                if (git(projectDir, "rev-parse", "--verify", "--quiet", $"refs/remotes/{candidate}").Exit == 0)
                    return candidate;
        }
        else
        {
            foreach (var candidate in new[] { "main", "master" })
                if (BranchExists(projectDir, candidate)) return candidate;
        }

        errors.Add("could not tell which branch to cut the integration branch from (no origin/HEAD, main or master) — pass --base <ref>");
        return null;
    }

    /// <summary>
    /// How the plan's base has moved against the integration branch (stoat#118), or null when it cannot be told (no base,
    /// a fetch that failed, a git without <c>merge-tree --write-tree</c>). Looks only: <c>merge-tree</c> writes objects
    /// and no worktree, and nothing is merged or resolved, ever.
    /// </summary>
    /// <param name="branch">The plan's integration branch. Null — a plan without one — is never checked: nothing can drift.</param>
    /// <param name="baseRef"><c>--base</c>, else the remote's default branch, fetched.</param>
    public static PlanRunners.BaseDrift? Drift(string projectDir, string? branch, string? baseRef)
    {
        if (branch is null) return null;

        var errors = new List<string>();
        if ((baseRef ?? defaultBase(projectDir, errors)) is not { } @base) return null;

        if (!int.TryParse(git(projectDir, "rev-list", "--count", $"{branch}..{@base}").Output, out var behind)) return null;
        if (behind == 0) return new PlanRunners.BaseDrift(@base, 0, [], []);

        var merged = git(projectDir, "merge-tree", "--write-tree", "--name-only", "--no-messages", branch, @base);
        if (merged.Exit == 0) return new PlanRunners.BaseDrift(@base, behind, [], []);
        if (merged.Exit != 1) return null;

        // The tree id, then one conflicted path per line.
        var files = merged.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1).Distinct().ToList();
        var mergeBase = git(projectDir, "merge-base", branch, @base).Output;
        var commits = files.Count == 0 || mergeBase.Length == 0
            ? []
            : git(projectDir, ["log", "--format=%h %s", $"{mergeBase}..{@base}", "--", .. files]).Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        return new PlanRunners.BaseDrift(@base, behind, files, commits);
    }

    /// <summary>
    /// The files a PR's branch conflicts in against its base (stoat#132), for the callout that calls a person: fetched,
    /// then <c>merge-tree</c>, which writes objects and touches no worktree. Null when it cannot be told (a failed fetch,
    /// an old git); empty when git finds no conflict. Never resolves anything.
    /// </summary>
    public static IReadOnlyList<string>? ConflictingFiles(string worktree, string @base)
    {
        if (git(worktree, "fetch", "--quiet", "origin", @base).Exit != 0) return null;

        var merged = git(worktree, "merge-tree", "--write-tree", "--name-only", "--no-messages", "HEAD", $"origin/{@base}");
        if (merged.Exit == 0) return [];
        if (merged.Exit != 1) return null;

        return merged.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1).Distinct().ToList();
    }

    /// <summary>Is everything on <paramref name="nodeBranch"/> already in <paramref name="branch"/>?</summary>
    public static bool IsIntegrated(string projectDir, string nodeBranch, string branch)
        => git(projectDir, "merge-base", "--is-ancestor", nodeBranch, branch).Exit == 0;

    /// <summary>Does the node's branch exist at all? A node done by a run outside this one has none.</summary>
    public static bool BranchExists(string projectDir, string branch)
        => git(projectDir, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}").Exit == 0;

    /// <summary>
    /// Land <paramref name="nodeBranch"/> on <paramref name="branch"/>: rebase and fast-forward, else a
    /// merge commit, else nothing at all. <paramref name="nodeWorktree"/> may be null for a node whose
    /// worktree is gone, which can only be merged: a rebase needs the branch checked out.
    /// </summary>
    public static IntegrationResult Integrate(
        string integrationWorktree, string branch, string? nodeWorktree, string nodeBranch, string message)
    {
        if (IsIntegrated(integrationWorktree, nodeBranch, branch))
            return new IntegrationResult(IntegrationOutcome.AlreadyIntegrated, $"{nodeBranch} is already in {branch}");

        if (!int.TryParse(git(integrationWorktree, "rev-list", "--count", $"{branch}..{nodeBranch}").Output, out var ahead) || ahead == 0)
            return new IntegrationResult(IntegrationOutcome.NothingToIntegrate, $"{nodeBranch} has nothing {branch} lacks");

        if (dirty(integrationWorktree))
            return new IntegrationResult(IntegrationOutcome.Failed, $"the integration worktree {integrationWorktree} has uncommitted changes — nothing was landed");

        if (nodeWorktree is not null && Directory.Exists(nodeWorktree))
        {
            if (dirty(nodeWorktree))
                return new IntegrationResult(IntegrationOutcome.Failed, $"{nodeWorktree} has uncommitted changes — nothing was landed");

            if (git(nodeWorktree, "rebase", branch).Exit == 0)
            {
                var forward = git(integrationWorktree, "merge", "--ff-only", nodeBranch);
                return forward.Exit == 0
                    ? new IntegrationResult(IntegrationOutcome.Rebased, $"rebased {nodeBranch} onto {branch} and fast-forwarded ({ahead} commit(s))")
                    : new IntegrationResult(IntegrationOutcome.Failed, $"rebased {nodeBranch}, but {branch} would not fast-forward: {forward.Error}");
            }

            git(nodeWorktree, "rebase", "--abort");
        }

        if (git(integrationWorktree, "merge", "--no-ff", "--no-edit", "-m", message, nodeBranch).Exit == 0)
            return new IntegrationResult(IntegrationOutcome.Merged, $"merged {nodeBranch} into {branch} as a merge commit (a rebase would have conflicted)");

        var conflicts = git(integrationWorktree, "diff", "--name-only", "--diff-filter=U").Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        git(integrationWorktree, "merge", "--abort");

        return new IntegrationResult(IntegrationOutcome.Conflicted,
            $"{nodeBranch} conflicts with {branch}{(conflicts.Length > 0 ? $" in {string.Join(", ", conflicts)}" : "")} — neither a rebase nor a merge applied, and both were undone");
    }

    /// <summary>
    /// Bring the integration branch up to <paramref name="commit"/>, a commit on the default branch: an
    /// issue node's merged PR (stoat#108). An issue's work lands on the default branch through a person's
    /// merge, never on the integration branch, so without this every node downstream of it starts from a
    /// base that lacks it. Fast-forward when the integration branch has nothing of its own, else a merge
    /// commit; a merge that conflicts is aborted and nothing moves. Never a rebase: the integration branch
    /// already carries landed nodes, and rewriting it would orphan every worktree cut from it.
    /// </summary>
    public static IntegrationResult TakeUpstream(string integrationWorktree, string branch, string commit, string message)
    {
        var shortSha = commit[..Math.Min(9, commit.Length)];
        if (IsIntegrated(integrationWorktree, commit, branch))
            return new IntegrationResult(IntegrationOutcome.AlreadyIntegrated, $"{shortSha} is already in {branch}");

        if (dirty(integrationWorktree))
            return new IntegrationResult(IntegrationOutcome.Failed, $"the integration worktree {integrationWorktree} has uncommitted changes — nothing was taken");

        if (git(integrationWorktree, "merge", "--ff-only", commit).Exit == 0)
            return new IntegrationResult(IntegrationOutcome.FastForwarded, $"fast-forwarded {branch} to {shortSha}");

        if (git(integrationWorktree, "merge", "--no-ff", "--no-edit", "-m", message, commit).Exit == 0)
            return new IntegrationResult(IntegrationOutcome.Merged, $"merged {shortSha} into {branch} as a merge commit");

        var conflicts = git(integrationWorktree, "diff", "--name-only", "--diff-filter=U").Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        git(integrationWorktree, "merge", "--abort");

        return new IntegrationResult(IntegrationOutcome.Conflicted,
            $"{shortSha} conflicts with {branch}{(conflicts.Length > 0 ? $" in {string.Join(", ", conflicts)}" : "")} — the merge was undone");
    }

    /// <summary>Is <paramref name="commit"/> present in this repository at all (fetched)?</summary>
    public static bool HasCommit(string directory, string commit)
        => git(directory, "cat-file", "-e", $"{commit}^{{commit}}").Exit == 0;

    private static bool dirty(string worktree) => git(worktree, "status", "--porcelain").Output.Length > 0;

    /// <summary>Where <paramref name="branch"/> is checked out, from <c>git worktree list</c>, or null.</summary>
    private static string? checkedOutAt(string projectDir, string branch)
    {
        string? path = null;
        foreach (var line in git(projectDir, "worktree", "list", "--porcelain").Output.Split('\n'))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) path = line["worktree ".Length..];
            else if (line == $"branch refs/heads/{branch}") return path;
        }

        return null;
    }

    /// <summary>Is <paramref name="checkedOut"/> (as git reports it) the worktree at <paramref name="worktree"/>?
    /// Asked of git, because git resolves symlinks in the path (macOS's /var is /private/var) and a
    /// string comparison would refuse the runner its own worktree.</summary>
    private static bool samePath(string checkedOut, string worktree)
        => Directory.Exists(worktree)
           && string.Equals(git(worktree, "rev-parse", "--show-toplevel").Output, checkedOut.TrimEnd('/'), StringComparison.Ordinal);

    internal static (int Exit, string Output, string Error) git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        // A rebase or merge must never stop to open an editor: there is nobody at it.
        start.Environment["GIT_EDITOR"] = "true";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(start)!;
        // Read synchronously, the redirected streams are the caller's: Process.Dispose does not close them,
        // and only a finalizer would. A resident runner seldom collects, so it ran out of descriptors.
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var output = stdout.ReadToEndAsync();
        var error = stderr.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, output.Result.Trim(), error.Result.Trim());
    }
}
