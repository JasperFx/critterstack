using System.Diagnostics;
using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#100 against real git repositories: rebase first, a merge commit only where the rebase
/// conflicts, and nothing at all where neither applies. Each test builds the history it needs in a
/// throwaway repository with worktrees laid out the way run-plan lays them out.
/// </summary>
public class IntegrationBranchTests : IDisposable
{
    private const string Branch = "plan/outbox";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-integration", Guid.NewGuid().ToString("N"));
    private readonly string _repo;
    private readonly string _integration;

    public IntegrationBranchTests()
    {
        _repo = Path.Combine(_root, "repo");
        _integration = Path.Combine(_root, "repo-outbox-integration");
        Directory.CreateDirectory(_repo);

        git(_repo, "init", "-q", "-b", "main");
        git(_repo, "config", "user.email", "test@example.com");
        git(_repo, "config", "user.name", "Test");
        write(_repo, "core.txt", "line one\nline two\nline three\n");
        commit(_repo, "base");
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

    private static void write(string directory, string file, string content) => File.WriteAllText(Path.Combine(directory, file), content);

    private static void commit(string directory, string message)
    {
        git(directory, "add", "-A");
        git(directory, "commit", "-q", "-m", message);
    }

    private string? prepare(string? baseRef = null)
    {
        var errors = new List<string>();
        IntegrationBranch.Prepare(_repo, Branch, _integration, errors, out var cutFrom, baseRef).ShouldBeTrue(string.Join("; ", errors));
        return cutFrom;
    }

    /// <summary>
    /// Give <see cref="_repo"/> an origin the way a clone has one, then leave the checkout the way a
    /// shared one is found: on somebody else's branch, with work of its own, while origin's main has
    /// moved on since. Returns origin's main tip.
    /// </summary>
    private string sharedCheckoutBehindOrigin()
    {
        var origin = Path.Combine(_root, "origin.git");
        git(_root, "clone", "-q", "--bare", _repo, origin);
        git(_repo, "remote", "add", "origin", origin);
        git(_repo, "fetch", "-q", "origin");
        git(_repo, "remote", "set-head", "origin", "main");

        // Someone else pushes to main after this checkout last fetched.
        var other = Path.Combine(_root, "other");
        git(_root, "clone", "-q", origin, other);
        git(other, "config", "user.email", "other@example.com");
        git(other, "config", "user.name", "Other");
        write(other, "upstream.txt", "merged since\n");
        commit(other, "merged on main since");
        git(other, "push", "-q", "origin", "main");

        git(_repo, "checkout", "-q", "-b", "someone-elses-feature");
        write(_repo, "unmerged.txt", "not ours\n");
        commit(_repo, "unmerged work on another session's branch");

        return git(other, "rev-parse", "HEAD");
    }

    [Fact]
    public void an_issue_worktree_starts_from_a_fresh_origin_default_never_a_shared_checkouts_stale_head()
    {
        // stoat#143: ui-and-run was cut from a HEAD 19 commits behind origin/main, because the loop keeping it fresh had died.
        var originMain = sharedCheckoutBehindOrigin();
        var errors = new List<string>();

        var start = IntegrationBranch.FreshBase(_repo, null, errors).ShouldNotBeNull(string.Join("; ", errors));

        start.ShouldBe("origin/main");
        git(_repo, "rev-parse", start).ShouldBe(originMain);
        git(_repo, "rev-parse", start).ShouldNotBe(git(_repo, "rev-parse", "HEAD"));
        IntegrationBranch.FreshBase(_repo, "origin/main", errors).ShouldBe("origin/main");
    }

    /// <summary>A node's worktree, branched from the integration branch as run-plan branches it.</summary>
    private string node(string id)
    {
        var worktree = Path.Combine(_root, $"repo-{id}");
        git(_repo, "worktree", "add", "-q", worktree, "-b", $"stoat/outbox/{id}", Branch);
        return worktree;
    }

    private IntegrationResult integrate(string id, string worktree)
        => IntegrationBranch.Integrate(_integration, Branch, worktree, $"stoat/outbox/{id}", $"Integrate {id}");

    [Fact]
    public void preparing_creates_the_branch_with_a_worktree_the_runner_owns()
    {
        prepare().ShouldStartWith("main (");

        git(_repo, "rev-parse", Branch).ShouldBe(git(_repo, "rev-parse", "main"));
        Directory.Exists(_integration).ShouldBeTrue();

        // A second run finds it as it was.
        prepare().ShouldBeNull();
    }

    [Fact]
    public void a_new_branch_is_never_cut_from_a_shared_checkouts_head()
    {
        var originMain = sharedCheckoutBehindOrigin();

        prepare().ShouldBe($"origin/main ({originMain[..9]})");

        // From origin's tip after a fetch: not this checkout's HEAD, and not its stale origin/main.
        git(_repo, "rev-parse", Branch).ShouldBe(originMain);
        git(_repo, "rev-parse", Branch).ShouldNotBe(git(_repo, "rev-parse", "HEAD"));
        File.Exists(Path.Combine(_integration, "unmerged.txt")).ShouldBeFalse();
        File.Exists(Path.Combine(_integration, "upstream.txt")).ShouldBeTrue();

        // Cut from origin/main, it must not adopt main as its upstream.
        git(_repo, "for-each-ref", "--format=%(upstream)", $"refs/heads/{Branch}").ShouldBeEmpty();
    }

    [Fact]
    public void without_an_origin_a_new_branch_starts_from_main_not_head()
    {
        git(_repo, "checkout", "-q", "-b", "someone-elses-feature");
        write(_repo, "unmerged.txt", "not ours\n");
        commit(_repo, "unmerged work");

        prepare();

        git(_repo, "rev-parse", Branch).ShouldBe(git(_repo, "rev-parse", "main"));
    }

    [Fact]
    public void base_names_the_starting_point()
    {
        sharedCheckoutBehindOrigin();

        prepare("someone-elses-feature").ShouldStartWith("someone-elses-feature (");

        git(_repo, "rev-parse", Branch).ShouldBe(git(_repo, "rev-parse", "someone-elses-feature"));
    }

    [Fact]
    public void an_existing_branch_is_used_as_it_is_even_when_origin_has_moved_on()
    {
        git(_repo, "branch", Branch, "main");
        var before = git(_repo, "rev-parse", Branch);
        sharedCheckoutBehindOrigin();

        prepare().ShouldBeNull();

        git(_repo, "rev-parse", Branch).ShouldBe(before);
    }

    [Fact]
    public void a_starting_point_that_cannot_be_found_is_refused_rather_than_guessed()
    {
        git(_repo, "branch", "-m", "main", "trunk");

        var errors = new List<string>();
        IntegrationBranch.Prepare(_repo, Branch, _integration, errors, out _).ShouldBeFalse();
        errors.ShouldHaveSingleItem().ShouldContain("--base");

        IntegrationBranch.Prepare(_repo, Branch, _integration, errors, out _, "no-such-ref").ShouldBeFalse();
        errors.Last().ShouldContain("'no-such-ref' is not a commit");

        IntegrationBranch.BranchExists(_repo, Branch).ShouldBeFalse();
    }

    // ------------------------------------------------------------------- stoat#108: taking an issue's merge

    /// <summary>A person merges an issue's PR into main after the integration branch was cut.</summary>
    private string mergedOnMain(string file, string content)
    {
        git(_repo, "checkout", "-q", "-b", "fix-the-issue", "main");
        write(_repo, file, content);
        commit(_repo, "the issue's fix");
        git(_repo, "checkout", "-q", "main");
        git(_repo, "merge", "-q", "--no-ff", "-m", "Merge pull request #5027", "fix-the-issue");
        return git(_repo, "rev-parse", "HEAD");
    }

    [Fact]
    public void an_integration_branch_with_nothing_of_its_own_fast_forwards_to_the_issues_merge()
    {
        prepare();
        var merge = mergedOnMain("decisions.md", "settled\n");

        var taken = IntegrationBranch.TakeUpstream(_integration, Branch, merge, "Bring in the design");

        taken.Outcome.ShouldBe(IntegrationOutcome.FastForwarded);
        git(_repo, "rev-parse", Branch).ShouldBe(merge);
        File.Exists(Path.Combine(_integration, "decisions.md")).ShouldBeTrue();

        // Asked again, it is already there.
        IntegrationBranch.TakeUpstream(_integration, Branch, merge, "Bring in the design").Outcome.ShouldBe(IntegrationOutcome.AlreadyIntegrated);
    }

    [Fact]
    public void an_integration_branch_carrying_landed_work_takes_the_merge_as_a_merge_commit_and_keeps_its_history()
    {
        prepare();
        var a = node("a");
        write(a, "a.txt", "a\n");
        commit(a, "a's work");
        integrate("a", a).Landed.ShouldBeTrue();
        var landed = git(_repo, "rev-parse", Branch);
        var merge = mergedOnMain("decisions.md", "settled\n");

        var taken = IntegrationBranch.TakeUpstream(_integration, Branch, merge, "Bring in the design");

        taken.Outcome.ShouldBe(IntegrationOutcome.Merged);
        // Never a rebase: the landed work keeps its commits, so worktrees cut from it stay valid.
        git(_repo, "merge-base", "--is-ancestor", landed, Branch);
        git(_repo, "merge-base", "--is-ancestor", merge, Branch);
        File.Exists(Path.Combine(_integration, "decisions.md")).ShouldBeTrue();
        File.Exists(Path.Combine(_integration, "a.txt")).ShouldBeTrue();
    }

    [Fact]
    public void a_merge_that_conflicts_moves_nothing_and_says_where()
    {
        prepare();
        var a = node("a");
        write(a, "core.txt", "line one\nCHANGED BY A\nline three\n");
        commit(a, "a's work");
        integrate("a", a).Landed.ShouldBeTrue();
        var before = git(_repo, "rev-parse", Branch);
        var merge = mergedOnMain("core.txt", "line one\nCHANGED ON MAIN\nline three\n");

        var taken = IntegrationBranch.TakeUpstream(_integration, Branch, merge, "Bring in the design");

        taken.Outcome.ShouldBe(IntegrationOutcome.Conflicted);
        taken.Detail.ShouldContain("core.txt");
        git(_repo, "rev-parse", Branch).ShouldBe(before);
        git(_integration, "status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public void a_branch_checked_out_in_someone_elses_tree_is_refused()
    {
        git(_repo, "checkout", "-q", "-b", Branch);

        var errors = new List<string>();
        IntegrationBranch.Prepare(_repo, Branch, _integration, errors, out _).ShouldBeFalse();
        errors.Single().ShouldContain("is checked out at");
    }

    [Fact]
    public void two_nodes_that_touch_different_files_both_land_rebased_with_no_merge_commit()
    {
        prepare();
        var a = node("a");
        var b = node("b");
        write(a, "a.txt", "a\n"); commit(a, "node a");
        write(b, "b.txt", "b\n"); commit(b, "node b");

        integrate("a", a).Outcome.ShouldBe(IntegrationOutcome.Rebased);
        // b was branched before a landed: it is replayed on top of a, not merged beside it.
        integrate("b", b).Outcome.ShouldBe(IntegrationOutcome.Rebased);

        git(_integration, "log", "--merges", "--oneline").ShouldBeEmpty();
        File.Exists(Path.Combine(_integration, "a.txt")).ShouldBeTrue();
        File.Exists(Path.Combine(_integration, "b.txt")).ShouldBeTrue();
    }

    [Fact]
    public void a_rebase_that_conflicts_falls_back_to_a_merge_commit_that_applies()
    {
        prepare();
        var other = node("other");
        write(other, "core.txt", "line one\nline TWO by other\nline three\n"); commit(other, "other changes line two");

        // This node changes line two and then puts it back: replayed commit by commit, its first
        // commit conflicts with `other`; as one merge of final trees, it touches nothing `other` did.
        var tidy = node("tidy");
        write(tidy, "core.txt", "line one\nline two, briefly\nline three\n"); commit(tidy, "try something");
        write(tidy, "core.txt", "line one\nline two\nline three\n"); commit(tidy, "undo it");
        write(tidy, "tidy.txt", "tidy\n"); commit(tidy, "the real change");

        integrate("other", other).Outcome.ShouldBe(IntegrationOutcome.Rebased);
        var result = integrate("tidy", tidy);

        result.Outcome.ShouldBe(IntegrationOutcome.Merged);
        git(_integration, "log", "--merges", "--oneline").ShouldContain("Integrate tidy");
        File.ReadAllText(Path.Combine(_integration, "core.txt")).ShouldContain("line TWO by other");
        File.Exists(Path.Combine(_integration, "tidy.txt")).ShouldBeTrue();
    }

    [Fact]
    public void a_real_conflict_lands_nothing_and_leaves_both_branches_as_they_were()
    {
        prepare();
        var first = node("first");
        var second = node("second");
        write(first, "core.txt", "line one\nline two: first\nline three\n"); commit(first, "first");
        write(second, "core.txt", "line one\nline two: second\nline three\n"); commit(second, "second");
        integrate("first", first).Outcome.ShouldBe(IntegrationOutcome.Rebased);

        var integrationBefore = git(_repo, "rev-parse", Branch);
        var secondBefore = git(_repo, "rev-parse", "stoat/outbox/second");

        var result = integrate("second", second);

        result.Outcome.ShouldBe(IntegrationOutcome.Conflicted);
        result.Detail.ShouldContain("core.txt");
        git(_repo, "rev-parse", Branch).ShouldBe(integrationBefore);
        git(_repo, "rev-parse", "stoat/outbox/second").ShouldBe(secondBefore);
        git(_integration, "status", "--porcelain").ShouldBeEmpty();
        git(second, "status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public void integrating_twice_is_a_no_op_asked_of_git_not_remembered()
    {
        prepare();
        var a = node("a");
        write(a, "a.txt", "a\n"); commit(a, "node a");

        integrate("a", a).Outcome.ShouldBe(IntegrationOutcome.Rebased);
        integrate("a", a).Outcome.ShouldBe(IntegrationOutcome.AlreadyIntegrated);
        IntegrationBranch.IsIntegrated(_repo, "stoat/outbox/a", Branch).ShouldBeTrue();
    }

    [Fact]
    public void a_node_with_uncommitted_changes_is_never_landed()
    {
        prepare();
        var a = node("a");
        write(a, "a.txt", "a\n"); commit(a, "node a");
        write(a, "stray.txt", "left behind\n");

        var result = integrate("a", a);

        result.Outcome.ShouldBe(IntegrationOutcome.Failed);
        IntegrationBranch.IsIntegrated(_repo, "stoat/outbox/a", Branch).ShouldBeFalse();
    }

    [Fact]
    public void a_node_whose_worktree_is_gone_can_still_land_as_a_merge()
    {
        prepare();
        var a = node("a");
        write(a, "a.txt", "a\n"); commit(a, "node a");
        git(_repo, "worktree", "remove", a);

        IntegrationBranch.Integrate(_integration, Branch, null, "stoat/outbox/a", "Integrate a").Outcome
            .ShouldBe(IntegrationOutcome.Merged);
    }

    // ------------------------------------------------------------------- stoat#118: the base drifting

    /// <summary>main moves on after the integration branch was cut: one commit, touching what <paramref name="file"/> says.</summary>
    private void mainMoves(string file, string content, string message)
    {
        write(_repo, file, content);
        commit(_repo, message);
    }

    /// <summary>The integration branch carries a landed change of its own to core.txt.</summary>
    private void integrationChangesCore()
    {
        write(_integration, "core.txt", "line one\nPLAN\nline three\n");
        commit(_integration, "plan work");
    }

    [Fact]
    public void a_base_that_has_not_moved_is_not_behind()
    {
        prepare("main");
        integrationChangesCore();

        IntegrationBranch.Drift(_repo, Branch, "main").ShouldBe(new Stoat.Coordination.PlanRunners.BaseDrift("main", 0, [], []), new DriftComparer());
    }

    [Fact]
    public void a_base_that_moved_cleanly_is_behind_and_conflicts_in_nothing()
    {
        prepare("main");
        integrationChangesCore();
        mainMoves("other.txt", "unrelated\n", "Docs (#5040)");

        var drift = IntegrationBranch.Drift(_repo, Branch, "main")!;
        drift.Behind.ShouldBe(1);
        drift.Conflicted.ShouldBeFalse();

        // A clean merge never raises a callout.
        RunnerCallouts.For([], new RunnerConfig(1, 1), [], new Dictionary<string, string>(), null, DateTimeOffset.UtcNow, drift: drift).ShouldBeEmpty();
    }

    [Fact]
    public void a_base_that_would_conflict_names_the_files_and_the_commits_that_touch_them()
    {
        prepare("main");
        integrationChangesCore();
        mainMoves("core.txt", "line one\nMAIN\nline three\n", "Serverless startup fix (#5041)");
        mainMoves("other.txt", "unrelated\n", "Docs (#5040)");

        var drift = IntegrationBranch.Drift(_repo, Branch, "main")!;
        drift.Behind.ShouldBe(2);
        drift.Conflicts.ShouldBe(["core.txt"]);
        drift.Commits.ShouldHaveSingleItem().ShouldEndWith("Serverless startup fix (#5041)");

        var callout = RunnerCallouts.For([], new RunnerConfig(1, 1), [], new Dictionary<string, string>(), null, DateTimeOffset.UtcNow, drift: drift)
            .ShouldHaveSingleItem();
        callout.Kind.ShouldBe("drift");
        callout.Detail.ShouldStartWith("merging main (2 commits the integration branch lacks) would conflict in core.txt — ");
        callout.Detail.ShouldContain("Serverless startup fix (#5041)");

        // Looked at, never merged: the integration branch did not move.
        git(_integration, "log", "-1", "--format=%s").ShouldBe("plan work");
    }

    [Fact]
    public void a_plan_with_no_integration_branch_is_never_checked()
    {
        IntegrationBranch.Drift(_repo, null, "main").ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#132: a PR's conflicting files

    [Fact]
    public void a_prs_conflicting_files_are_named_from_its_worktree_against_the_fetched_base_and_nothing_is_merged()
    {
        var origin = Path.Combine(_root, "origin.git");
        git(_root, "clone", "-q", "--bare", _repo, origin);
        var pr = Path.Combine(_root, "pr");
        git(_root, "clone", "-q", origin, pr);
        git(pr, "config", "user.email", "agent@example.com");
        git(pr, "config", "user.name", "Agent");
        git(pr, "checkout", "-q", "-b", "fix");
        write(pr, "core.txt", "line one\nOURS\nline three\n");
        commit(pr, "the PR's change");
        var head = git(pr, "rev-parse", "HEAD");

        // Nothing conflicts yet.
        IntegrationBranch.ConflictingFiles(pr, "main").ShouldBeEmpty();

        // A sibling merges to main over the same line.
        git(_repo, "remote", "add", "origin", origin);
        write(_repo, "core.txt", "line one\nTHEIRS\nline three\n");
        commit(_repo, "sibling PR (#583)");
        git(_repo, "push", "-q", "origin", "main");

        IntegrationBranch.ConflictingFiles(pr, "main").ShouldBe(["core.txt"]);
        git(pr, "rev-parse", "HEAD").ShouldBe(head);
        git(pr, "status", "--porcelain").ShouldBeEmpty();
    }

    private sealed class DriftComparer : IEqualityComparer<Stoat.Coordination.PlanRunners.BaseDrift?>
    {
        public bool Equals(Stoat.Coordination.PlanRunners.BaseDrift? a, Stoat.Coordination.PlanRunners.BaseDrift? b)
            => a?.Base == b?.Base && a?.Behind == b?.Behind && (a?.Conflicts ?? []).SequenceEqual(b?.Conflicts ?? []);

        public int GetHashCode(Stoat.Coordination.PlanRunners.BaseDrift? obj) => 0;
    }
}
