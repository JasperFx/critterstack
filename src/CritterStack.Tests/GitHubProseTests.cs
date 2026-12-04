using Shouldly;
using CritterStack.Coordination.GitHub;

namespace CritterStack.Tests;

/// <summary>
/// The GitHub text behind a zoomed-in node, read on demand through the sweep's client and kept a minute.
/// The parse is pinned against a canned answer in GitHub's shape; the reader against a fake client.
/// </summary>
public class GitHubProseTests
{
    private const string IssueAnswer =
        """
        { "data": { "repository": { "item": {
          "__typename": "Issue", "number": 5030, "title": "Outbox sends inline", "body": "The **outbox** <script>x</script>",
          "url": "https://github.com/JasperFx/wolverine/issues/5030", "state": "OPEN", "author": { "login": "jeremydmiller" },
          "labels": { "nodes": [ { "name": "bug" }, { "name": "outbox" } ] }, "milestone": { "title": "6.0" },
          "comments": { "totalCount": 14, "nodes": [
            { "author": { "login": "claude" }, "body": "Opened #5044.", "createdAt": "2026-10-15T10:00:00Z", "url": "https://github.com/c1" } ] },
          "closedByPullRequestsReferences": { "nodes": [ {
            "number": 5044, "title": "Send the outbox inline", "body": "Fixes #5030", "url": "https://github.com/JasperFx/wolverine/pull/5044",
            "state": "OPEN", "isDraft": false, "merged": false, "mergeable": "CONFLICTING", "mergeStateStatus": "DIRTY",
            "reviewDecision": "REVIEW_REQUIRED", "additions": 120, "deletions": 14, "changedFiles": 6,
            "baseRefName": "main", "headRefName": "outbox-inline",
            "comments": { "totalCount": 0, "nodes": [] },
            "commits": { "nodes": [ { "commit": { "statusCheckRollup": { "contexts": { "nodes": [
              { "__typename": "CheckRun", "name": "build", "status": "COMPLETED", "conclusion": "SUCCESS",
                "detailsUrl": "https://github.com/JasperFx/wolverine/actions/runs/1/job/11", "databaseId": 11, "title": null, "summary": null,
                "annotations": { "nodes": [] } },
              { "__typename": "CheckRun", "name": "test", "status": "COMPLETED", "conclusion": "FAILURE",
                "detailsUrl": "https://github.com/JasperFx/wolverine/actions/runs/1/job/12", "databaseId": 12, "title": "1 failed", "summary": "OutboxTests",
                "annotations": { "nodes": [ { "message": "Expected 1 but was 0", "path": "src/OutboxTests.cs", "annotationLevel": "FAILURE",
                  "location": { "start": { "line": 42 } } } ] } },
              { "__typename": "CheckRun", "name": "codecov", "status": "COMPLETED", "conclusion": "FAILURE",
                "detailsUrl": "https://codecov.io/x", "databaseId": 13, "title": null, "summary": null, "annotations": { "nodes": [] } },
              { "__typename": "StatusContext", "context": "ci/docs", "state": "PENDING", "description": "building", "targetUrl": "https://docs/x" }
            ] } } } } ] }
          } ] }
        } } } }
        """;

    [Fact]
    public void an_issue_comes_back_with_its_comments_and_its_closing_prs_failing_checks_first()
    {
        var (issue, prs) = GitHubProse.ParseResponse(IssueAnswer);

        issue.ShouldNotBeNull();
        (issue.Number, issue.Title, issue.State, issue.Milestone, issue.Author, issue.CommentCount).ShouldBe((5030, "Outbox sends inline", "open", "6.0", "jeremydmiller", 14));
        // Markdown as GitHub holds it: the page renders it through MarkdownView, which never injects HTML.
        issue.Body.ShouldBe("The **outbox** <script>x</script>");
        issue.Labels.ShouldBe(["bug", "outbox"]);
        issue.Comments.Single().Author.ShouldBe("claude");

        var pr = prs.Single();
        (pr.Number, pr.State, pr.Mergeable, pr.MergeState, pr.Review).ShouldBe((5044, "open", "conflicting", "dirty", "review_required"));
        (pr.Additions, pr.Deletions, pr.ChangedFiles, pr.Head).ShouldBe((120, 14, 6, "outbox-inline"));
        pr.Checks.Select(x => (x.Name, x.State)).ShouldBe([("test", "failed"), ("codecov", "failed"), ("ci/docs", "running"), ("build", "passed")]);
        var test = pr.Checks[0];
        test.Summary.ShouldBe("1 failed\n\nOutboxTests");
        test.Annotations.ShouldBe(["src/OutboxTests.cs:42: Expected 1 but was 0"]);
    }

    [Fact]
    public void only_a_failing_github_actions_job_has_its_log_read()
    {
        GitHubProse.ActionsJobOf("https://github.com/o/r/actions/runs/1/job/12", 12).ShouldBe(12);
        GitHubProse.ActionsJobOf("https://codecov.io/x", 13).ShouldBeNull();
        GitHubProse.ActionsJobOf("https://github.com/o/r/actions/runs/1/job/12", null).ShouldBeNull();
    }

    [Fact]
    public void a_log_tail_drops_timestamps_colours_and_blank_lines()
    {
        var log = "2026-10-15T10:00:00.1234567Z Restoring\n2026-10-15T10:00:01.0000000Z \u001b[31mFailed OutboxTests.sends\u001b[0m\r\n\n2026-10-15T10:00:02Z Error: exit 1\n";

        GitHubProse.Tail(log).ShouldBe("Restoring\nFailed OutboxTests.sends\nError: exit 1");
        GitHubProse.Tail(log, lines: 1).ShouldBe("Error: exit 1");
        GitHubProse.Tail("  \n").ShouldBeNull();
        GitHubProse.Tail(new string('x', 10_000))!.Length.ShouldBe(4096);
    }

    [Fact]
    public void a_repository_github_will_not_show_says_why()
    {
        Should.Throw<InvalidOperationException>(() => GitHubProse.ParseResponse("""{ "errors": [ { "message": "Could not resolve" } ] }"""))
            .Message.ShouldContain("Could not resolve");
    }

    [Fact]
    public async Task the_reader_fills_in_the_failing_jobs_log_and_asks_github_once_a_minute()
    {
        var client = new FakeClient(IssueAnswer) { Logs = { ["repos/JasperFx/wolverine/actions/jobs/12/logs"] = "2026-10-15T10:00:00Z Failed OutboxTests.sends\n" } };
        var time = new FakeTime();
        var reader = new NodeGitHubReader(() => client, time);

        var first = await reader.ReadAsync("JasperFx/wolverine", 5030, refresh: false, CancellationToken.None);

        first.Unavailable.ShouldBeNull();
        first.Ref.ShouldBe("JasperFx/wolverine#5030");
        var checks = first.PullRequests.Single().Checks;
        checks.Single(x => x.Name == "test").LogTail.ShouldBe("Failed OutboxTests.sends");
        // codecov is not an Actions job, and a passing build needs no log.
        client.LogsRead.ShouldBe(["repos/JasperFx/wolverine/actions/jobs/12/logs"]);

        await reader.ReadAsync("JasperFx/wolverine", 5030, refresh: false, CancellationToken.None);
        client.Queries.ShouldBe(1);

        time.Advance(NodeGitHubReader.CacheFor);
        await reader.ReadAsync("JasperFx/wolverine", 5030, refresh: false, CancellationToken.None);
        client.Queries.ShouldBe(2);

        await reader.ReadAsync("JasperFx/wolverine", 5030, refresh: true, CancellationToken.None);
        client.Queries.ShouldBe(3);
    }

    [Fact]
    public async Task without_a_token_or_with_github_refusing_the_reader_says_so_and_never_throws()
    {
        (await new NodeGitHubReader(() => null).ReadAsync("JasperFx/wolverine", 1, false, CancellationToken.None))
            .Unavailable.ShouldBe(NodeGitHubReader.NoToken);

        var refused = await new NodeGitHubReader(() => new FakeClient("""{ "errors": [ { "message": "Bad credentials" } ] }"""))
            .ReadAsync("JasperFx/wolverine", 1, false, CancellationToken.None);
        refused.Unavailable.ShouldNotBeNull().ShouldContain("Bad credentials");
    }

    private sealed class FakeClient(string answer) : IGitHubQueryClient
    {
        public int Queries { get; private set; }
        public Dictionary<string, string> Logs { get; } = new();
        public List<string> LogsRead { get; } = [];

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries++;
            return Task.FromResult(answer);
        }

        public Task<string?> GetTextAsync(string path, CancellationToken ct)
        {
            LogsRead.Add(path);
            return Task.FromResult(Logs.GetValueOrDefault(path));
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
