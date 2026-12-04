using Shouldly;
using Bobcat.Ui;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Repositories;
using Bobcat.Ui.Runs;
using CritterStack.Coordination.Runs;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// One canonical repository name. Plans said <c>JasperFx/bobcat</c>, sessions said
/// <c>bobcat</c> (a folder name) and runs said <c>/Users/…/bobcat</c> (a path). These pin the one
/// place a path becomes <c>owner/name</c>, and each consumer that now joins on it.
/// </summary>
public class GitRemoteTests
{
    [Theory]
    [InlineData("https://github.com/JasperFx/bobcat.git", "JasperFx/bobcat")]
    [InlineData("https://github.com/JasperFx/bobcat", "JasperFx/bobcat")]
    [InlineData("git@github.com:JasperFx/bobcat.git", "JasperFx/bobcat")]
    [InlineData("ssh://git@github.com/JasperFx/bobcat", "JasperFx/bobcat")]
    [InlineData("https://gitlab.example/group/sub/project.git", "sub/project")]
    [InlineData("/Users/someone/code/bobcat", null)]
    [InlineData("../bobcat", null)]
    [InlineData("file:///Users/someone/bobcat.git", null)]
    [InlineData("", null)]
    public void a_remote_url_names_its_owner_and_repository(string url, string? slug)
    {
        GitRemotes.SlugOf(url).ShouldBe(slug);
    }

    [Fact]
    public void origin_is_the_remote_a_checkout_is_known_by()
    {
        GitRemotes.RemoteUrl(
            """
            [core]
            	bare = false
            [remote "upstream"]
            	url = https://github.com/someone-else/bobcat.git
            [remote "origin"]
            	url = https://github.com/JasperFx/bobcat.git
            	fetch = +refs/heads/*:refs/remotes/origin/*
            """).ShouldBe("https://github.com/JasperFx/bobcat.git");
    }

    [Fact]
    public void the_only_remote_stands_in_for_a_missing_origin_but_several_refuse_to_guess()
    {
        GitRemotes.RemoteUrl("[remote \"github\"]\n\turl = https://github.com/JasperFx/critterstack.git\n")
            .ShouldBe("https://github.com/JasperFx/critterstack.git");

        GitRemotes.RemoteUrl("[remote \"a\"]\n\turl = https://github.com/x/one.git\n[remote \"b\"]\n\turl = https://github.com/x/two.git\n")
            .ShouldBeNull();
    }
}

public class GitRepositoryIdentityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"critterstack-identity-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>A clone: a .git DIRECTORY with the remote in its config.</summary>
    private string clone(string folder, string remote)
    {
        var path = Path.Combine(_root, folder);
        Directory.CreateDirectory(Path.Combine(path, ".git"));
        File.WriteAllText(Path.Combine(path, ".git", "config"), $"[remote \"origin\"]\n\turl = {remote}\n");
        return path;
    }

    /// <summary>
    /// A worktree, laid out exactly as git does it: a .git FILE pointing at
    /// &lt;main&gt;/.git/worktrees/&lt;name&gt;, whose commondir leads back to the main .git.
    /// </summary>
    private string worktree(string main, string folder)
    {
        var name = Path.GetFileName(folder);
        var gitDir = Path.Combine(main, ".git", "worktrees", name);
        Directory.CreateDirectory(gitDir);
        File.WriteAllText(Path.Combine(gitDir, "commondir"), "../..\n");

        var path = Path.Combine(_root, folder);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, ".git"), $"gitdir: {gitDir}\n");
        return path;
    }

    [Fact]
    public void a_clone_resolves_from_anywhere_inside_it()
    {
        var bobcat = clone("bobcat", "https://github.com/JasperFx/bobcat.git");
        Directory.CreateDirectory(Path.Combine(bobcat, "src", "Bobcat"));

        new GitRepositoryIdentity().SlugFor(Path.Combine(bobcat, "src", "Bobcat")).ShouldBe("JasperFx/bobcat");
    }

    [Fact]
    public void a_worktree_outside_the_clone_resolves_to_its_parents_repository_not_its_folder_name()
    {
        // The case the folder-name heuristic got wrong on this very box: ~/code/_bobcat_worktrees/pkg-table
        // read as a repository called "pkg-table".
        var bobcat = clone("bobcat", "git@github.com:JasperFx/bobcat.git");
        var tree = worktree(bobcat, Path.Combine("_bobcat_worktrees", "pkg-table"));

        new GitRepositoryIdentity().SlugFor(tree).ShouldBe("JasperFx/bobcat");
    }

    [Fact]
    public void a_clone_checked_out_under_another_name_is_still_its_repository()
    {
        var renamed = clone("my-scratch-copy", "https://github.com/JasperFx/critterstack.git");
        new GitRepositoryIdentity().SlugFor(renamed).ShouldBe("JasperFx/critterstack");
    }

    [Fact]
    public void a_folder_that_is_no_checkout_is_unattributed_rather_than_guessed()
    {
        var plain = Path.Combine(_root, "not-a-repo");
        Directory.CreateDirectory(plain);
        new GitRepositoryIdentity().SlugFor(plain).ShouldBeNull();
    }

    [Theory]
    [InlineData("(unknown)")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void a_path_that_names_no_place_is_never_resolved_against_this_processs_own_directory(string path)
    {
        // A run with no run_started reports "(unknown)". Resolving it relative to the host's working
        // directory would attribute the run to whatever checkout critterstack happens to run from.
        new GitRepositoryIdentity().SlugFor(path).ShouldBeNull();
    }
}

public class RepositoryIdentityConsumerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-identity-runs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private sealed class FixedIdentity(Dictionary<string, string> slugs) : IRepositoryIdentity
    {
        public string? SlugFor(string? path) => path is not null && slugs.TryGetValue(path, out var slug) ? slug : null;
    }

    private static AgentSessionObservation session(string id, string folder, string? repository) =>
        new(id, "agent", $"/code/{folder}", $"/code/{folder}", folder, true, "main", 1, "2.1.0", "cli",
            SessionStates.Running, null, Now.AddHours(-1), Now, [], Now, Repository: repository);

    private static NodeClaim claim() => new()
    {
        Id = NodeClaim.KeyFor("p", "n"), Plan = "p", NodeId = "n", Agent = "a", ClaimedAt = Now, ExpiresAt = Now.AddYears(5)
    };

    [Fact]
    public void a_session_in_a_worktree_is_found_by_its_repository_whatever_the_folder_is_called()
    {
        var sessions = new AgentSessionCache([session("s-1", "pkg-table", "JasperFx/bobcat")]);

        var link = sessions.FindFor(claim(), "JasperFx/bobcat").ShouldNotBeNull();
        link.Session.SessionId.ShouldBe("s-1");
        link.Link.ShouldBe(AgentSessionCache.LinkedByTree);
    }

    [Fact]
    public void a_known_repository_outranks_a_folder_that_merely_shares_the_name()
    {
        // A fork checked out as "bobcat" is not JasperFx/bobcat. The folder heuristic would have
        // claimed it; the remote says otherwise, and the remote wins.
        var sessions = new AgentSessionCache([session("s-fork", "bobcat", "someone/bobcat")]);

        sessions.FindFor(claim(), "JasperFx/bobcat").ShouldBeNull();
    }

    [Fact]
    public void the_folder_name_is_still_the_fallback_for_a_session_whose_remote_could_not_be_read()
    {
        var sessions = new AgentSessionCache([session("s-old", "bobcat", repository: null)]);

        sessions.FindFor(claim(), "JasperFx/bobcat").ShouldNotBeNull().Session.SessionId.ShouldBe("s-old");
    }

    [Fact]
    public void a_run_carries_its_repository_and_keeps_it_across_a_restart()
    {
        var identity = new FixedIdentity(new() { ["/code/bobcat"] = "JasperFx/bobcat" });
        var run = Guid.NewGuid();

        using (var registry = new MonitorRunRegistry(_dataPath, identity: identity))
        {
            registry.Record([new RunStarted(run, "Bobcat.Tests", "/code/bobcat", "main", "in-process", Now, 1)]);
            registry.Read(run, r => r.RepositorySlug).ShouldBe("JasperFx/bobcat");
        }

        using var restarted = new MonitorRunRegistry(_dataPath, identity: identity);
        restarted.Read(run, r => r.RepositorySlug).ShouldBe("JasperFx/bobcat");
        RunEndpoints.All(restarted).Single().RepositorySlug.ShouldBe("JasperFx/bobcat");
    }

    [Fact]
    public void a_run_from_a_path_this_box_cannot_resolve_is_unattributed()
    {
        using var registry = new MonitorRunRegistry(_dataPath, identity: new FixedIdentity([]));
        var run = Guid.NewGuid();
        registry.Record([new RunStarted(run, "Remote.Suite", "/home/ci/work/bobcat", null, "supervised", Now, 1)]);

        registry.Read(run, r => r.RepositorySlug).ShouldBeNull();
    }
}

public class RepositoryAttributionTests
{
    private static RepositoryRecord repo(string slug, params string[] publishes) => new()
    {
        Id = RepositoryRecord.KeyFor(slug), Slug = slug, LastChangedBy = "a", Publishes = publishes.ToList()
    };

    private static PlanNode node(PlanNodeKind kind, string? repo = null, string? package = null) => new()
    {
        Id = "n", Kind = kind, Title = "n", Repo = repo, Package = package, DependsOn = []
    };

    private static readonly RepositoryRegistry registry = new([
        repo("JasperFx/fisher", "Fisher", "Fisher.Sqlite"),
        repo("JasperFx/wolverine", "WolverineFx"),
        repo("someone/wolverine-fork", "WolverineFx")
    ]);

    [Theory]
    [InlineData(PlanNodeKind.Issue)]
    [InlineData(PlanNodeKind.PullRequest)]
    [InlineData(PlanNodeKind.Consume)]
    public void a_node_that_names_its_repository_is_that_repository(PlanNodeKind kind)
    {
        RepositoryAttribution.For(node(kind, repo: "JasperFx/bobcat", package: "x"), registry).ShouldBe("JasperFx/bobcat");
    }

    [Fact]
    public void a_publish_belongs_to_the_one_repository_that_declares_it_publishes_the_package()
    {
        RepositoryAttribution.For(node(PlanNodeKind.Publish, package: "fisher.sqlite"), registry).ShouldBe("JasperFx/fisher");
    }

    [Fact]
    public void a_package_two_repositories_claim_to_publish_is_a_conflict_not_a_tie_to_break()
    {
        RepositoryAttribution.For(node(PlanNodeKind.Publish, package: "WolverineFx"), registry).ShouldBeNull();
    }

    [Theory]
    [InlineData(PlanNodeKind.Slice)]
    [InlineData(PlanNodeKind.TestRunGate)]
    public void slices_and_gates_are_plan_level(PlanNodeKind kind)
    {
        RepositoryAttribution.For(node(kind), registry).ShouldBeNull();
    }
}
