using System.Diagnostics;
using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#255 (#248's P1) against real git repositories: every worktree kind is cut from a fresh base, never the runner checkout's
/// HEAD, and a re-claimed node's worktree with nothing of its own is moved up to that base before the next attempt. Gotchas 15 and
/// 26 (jfx-gate 104 commits behind main, weasel-gate on a personal branch) and item 10 (a reused worktree, and new ones cut from a
/// local main nobody pulls) of the .NET 11 train.
/// </summary>
public class WorktreeStartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-worktree-start", Guid.NewGuid().ToString("N"));
    private readonly string _repo;
    private readonly string _origin;
    private readonly string _other;

    public WorktreeStartTests()
    {
        _repo = Path.Combine(_root, "repo");
        _origin = Path.Combine(_root, "origin.git");
        _other = Path.Combine(_root, "other");
        Directory.CreateDirectory(_repo);

        git(_repo, "init", "-q", "-b", "main");
        identify(_repo);
        write(_repo, "core.txt", "one\n");
        commit(_repo, "base");

        git(_root, "clone", "-q", "--bare", _repo, _origin);
        git(_repo, "remote", "add", "origin", _origin);
        git(_repo, "fetch", "-q", "origin");
        git(_repo, "remote", "set-head", "origin", "main");

        git(_root, "clone", "-q", _origin, _other);
        identify(_other);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        return output.Trim();
    }

    private static void identify(string directory)
    {
        git(directory, "config", "user.email", "test@example.com");
        git(directory, "config", "user.name", "Test");
    }

    private static void write(string directory, string file, string content) => File.WriteAllText(Path.Combine(directory, file), content);

    private static void commit(string directory, string message)
    {
        git(directory, "add", "-A");
        git(directory, "commit", "-q", "-m", message);
    }

    /// <summary>Someone merges to origin's <paramref name="branch"/> after this checkout last fetched. Returns origin's new tip.</summary>
    private string mergedElsewhere(string branch = "main", string file = "upstream.txt")
    {
        git(_other, "fetch", "-q", "origin");
        git(_other, "checkout", "-q", "-B", branch, $"origin/{branch}");
        write(_other, file, Guid.NewGuid().ToString());
        commit(_other, $"merged on {branch} since");
        git(_other, "push", "-q", "origin", branch);
        return git(_other, "rev-parse", "HEAD");
    }

    /// <summary>The runner's checkout the way weasel's was found: on a personal branch, with work of its own.</summary>
    private void onAPersonalBranch()
    {
        git(_repo, "checkout", "-q", "-b", "gh-cref-ambiguity");
        write(_repo, "personal.txt", "not on main\n");
        commit(_repo, "personal work");
    }

    private string start(string kind, string? integration = null, string? repoBranch = null)
    {
        var errors = new List<string>();
        return WorktreeStart.For(_repo, kind, integration, repoBranch, null, errors).ShouldNotBeNull(string.Join("; ", errors));
    }

    /// <summary>A node's worktree, cut the way run-plan cuts it.</summary>
    private string worktree(string id, string from)
    {
        var path = Path.Combine(_root, $"repo-{id}");
        git(_repo, "worktree", "add", "-q", path, "-b", $"stoat/train/{id}", from);
        return path;
    }

    [Fact]
    public void a_gate_worktree_is_never_cut_from_the_runner_checkouts_head()
    {
        var originMain = mergedElsewhere();
        onAPersonalBranch();
        var head = git(_repo, "rev-parse", "HEAD");

        foreach (var kind in new[] { "test-run-gate", "slice", "review", "issue", "publish" })
        {
            var from = start(kind);
            from.ShouldBe("origin/main", kind);
            git(_repo, "rev-parse", from).ShouldBe(originMain, kind);
            git(_repo, "rev-parse", from).ShouldNotBe(head, kind);
        }

        var gate = worktree("jfx-gate", start("test-run-gate"));
        git(gate, "rev-parse", "HEAD").ShouldBe(originMain);
        File.Exists(Path.Combine(gate, "personal.txt")).ShouldBeFalse();
    }

    [Fact]
    public void a_gate_worktree_is_never_cut_from_a_local_branch_nobody_pulls()
    {
        // Item 10's root cause: ~/code/wolverine-runner had local main at 37b2268f3 while origin/main was 2f27f66db.
        var originMain = mergedElsewhere();
        var localMain = git(_repo, "rev-parse", "main");
        localMain.ShouldNotBe(originMain);

        // The plan names main as the repository's branch: the freshest copy of it, not the local one.
        var from = start("test-run-gate", repoBranch: "main");
        from.ShouldBe("origin/main");
        git(_repo, "rev-parse", from).ShouldBe(originMain);
    }

    [Fact]
    public void a_local_branch_with_commits_origin_lacks_is_the_one_cut_from()
    {
        // The runner's own pin commits (stoat#219) live on the local branch and are never pushed: those are wanted.
        git(_repo, "checkout", "-q", "-b", "release-7", "origin/main");
        git(_repo, "push", "-q", "origin", "release-7");
        write(_repo, "Directory.Packages.props", "<Pin Version=\"3.0.0-local.1\" />\n");
        commit(_repo, "Pin JasperFx 3.0.0-local.1");
        git(_repo, "checkout", "-q", "main");

        start("test-run-gate", repoBranch: "release-7").ShouldBe("release-7");

        IntegrationBranch.Pick(local: true, remote: true, localOnly: 1).ShouldBe(BranchPick.Local);
        IntegrationBranch.Pick(local: true, remote: true, localOnly: 0).ShouldBe(BranchPick.Remote);
        IntegrationBranch.Pick(local: false, remote: true, localOnly: 0).ShouldBe(BranchPick.Remote);
        IntegrationBranch.Pick(local: true, remote: false, localOnly: 0).ShouldBe(BranchPick.Local);
        IntegrationBranch.Pick(local: false, remote: false, localOnly: 0).ShouldBe(BranchPick.None);
    }

    [Fact]
    public void with_an_integration_branch_every_kind_but_an_issue_starts_from_it()
    {
        // An issue's work lands on the default branch through its PR (stoat#143); everything else lands on the plan's branch.
        start("test-run-gate", integration: "plan/train").ShouldBe("plan/train");
        start("slice", integration: "plan/train").ShouldBe("plan/train");
        start("review", integration: "plan/train").ShouldBe("plan/train");
        start("issue", integration: "plan/train").ShouldBe("origin/main");
    }

    [Fact]
    public void a_reclaimed_worktree_with_no_commits_of_its_own_never_runs_on_a_stale_base()
    {
        // wv-gate-persistence: a worktree left from an earlier attempt, many commits behind main, reused as it was.
        var gate = worktree("wv-gate-persistence", start("test-run-gate"));
        var originMain = mergedElsewhere();

        var refreshed = WorktreeStart.Refresh(gate, start("test-run-gate"));

        refreshed.Outcome.ShouldBe(WorktreeRefreshOutcome.FastForwarded, refreshed.Detail);
        git(gate, "rev-parse", "HEAD").ShouldBe(originMain);
        File.Exists(Path.Combine(gate, "upstream.txt")).ShouldBeTrue();

        WorktreeStart.Refresh(gate, start("test-run-gate")).Outcome.ShouldBe(WorktreeRefreshOutcome.Current);
    }

    [Fact]
    public void a_reclaimed_worktree_with_its_own_commits_is_never_reset()
    {
        var gate = worktree("weasel-gate", start("test-run-gate"));
        write(gate, "fix.txt", "the earlier attempt's fix\n");
        commit(gate, "an earlier attempt's commit");
        var own = git(gate, "rev-parse", "HEAD");
        mergedElsewhere();

        var refreshed = WorktreeStart.Refresh(gate, start("test-run-gate"));

        refreshed.Outcome.ShouldBe(WorktreeRefreshOutcome.OwnCommits);
        refreshed.Detail.ShouldContain("1 commit(s) of its own");
        refreshed.Detail.ShouldContain("1 commit(s) behind origin/main");
        git(gate, "rev-parse", "HEAD").ShouldBe(own);

        // Uncommitted changes are left alone too, and said.
        var dirty = worktree("dirty-gate", git(_repo, "rev-parse", "main"));
        write(dirty, "scratch.txt", "half done\n");
        var was = git(dirty, "rev-parse", "HEAD");
        WorktreeStart.Refresh(dirty, start("test-run-gate")).Outcome.ShouldBe(WorktreeRefreshOutcome.Dirty);
        git(dirty, "rev-parse", "HEAD").ShouldBe(was);
        File.Exists(Path.Combine(dirty, "scratch.txt")).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false, 0, 0, WorktreeRefreshOutcome.Current)]
    [InlineData(false, 0, 7, WorktreeRefreshOutcome.FastForwarded)]
    [InlineData(false, 2, 7, WorktreeRefreshOutcome.OwnCommits)]
    [InlineData(false, 2, 0, WorktreeRefreshOutcome.OwnCommits)]
    [InlineData(true, 0, 7, WorktreeRefreshOutcome.Dirty)]
    [InlineData(true, 2, 7, WorktreeRefreshOutcome.Dirty)]
    public void a_worktree_moves_only_when_it_has_nothing_of_its_own(bool dirty, int own, int behind, WorktreeRefreshOutcome expected)
        => WorktreeStart.Decide(dirty, own, behind).ShouldBe(expected);
}
