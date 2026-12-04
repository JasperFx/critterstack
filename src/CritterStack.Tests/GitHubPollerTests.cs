using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace CritterStack.Tests;

public class GitHubGraphTests
{
    [Fact]
    public void the_query_covers_every_number_with_both_fragments()
    {
        var query = GitHubGraph.BuildQuery("JasperFx", "bobcat", [90, 91]);

        query.ShouldContain("repository(owner: \"JasperFx\", name: \"bobcat\")");
        query.ShouldContain("i90: issueOrPullRequest(number: 90)");
        query.ShouldContain("i91: issueOrPullRequest(number: 91)");
        query.ShouldContain("closedByPullRequestsReferences");
        query.ShouldContain("statusCheckRollup");
        query.ShouldContain("fragment PrBits on PullRequest");
    }

    private const string Response =
        """
        {
          "data": {
            "repository": {
              "i90": {
                "__typename": "Issue",
                "state": "OPEN",
                "title": "Plan document schema",
                "assignees": { "nodes": [{ "login": "somebody" }] },
                "labels": { "nodes": [{ "name": "agent:working" }] },
                "closedByPullRequestsReferences": { "nodes": [{ "number": 95, "state": "OPEN", "merged": false, "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "FAILURE" } } }] } }] }
              },
              "i91": {
                "__typename": "PullRequest",
                "state": "MERGED",
                "title": "The PR",
                "isDraft": false,
                "merged": true,
                "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "SUCCESS" } } }] }
              },
              "i92": null
            }
          }
        }
        """;

    [Fact]
    public void parses_issues_prs_and_missing_references()
    {
        var at = DateTimeOffset.UtcNow;
        var observations = GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, at);

        observations.Count.ShouldBe(3);

        var issue = observations.Single(x => x.Ref == "JasperFx/bobcat#90");
        issue.Kind.ShouldBe("issue");
        issue.State.ShouldBe("open");
        issue.Assignees.ShouldBe(["somebody"]);
        issue.Labels.ShouldBe(["agent:working"]);
        issue.ClosingPrs.ShouldBe([new ClosingPr(95, "open", false, "failure")]);

        var pr = observations.Single(x => x.Ref == "JasperFx/bobcat#91");
        pr.Kind.ShouldBe("pr");
        pr.State.ShouldBe("merged");
        pr.Checks.ShouldBe("success");

        // The null alias — a reference GitHub says points at nothing.
        observations.Single(x => x.Ref == "JasperFx/bobcat#92").State.ShouldBe("missing");
    }

    private const string CountsResponse =
        """
        {
          "data": {
            "repository": {
              "i90": {
                "__typename": "Issue", "state": "OPEN", "title": "an issue",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [{ "number": 95, "state": "OPEN", "merged": false,
                  "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "PENDING", "contexts": {
                    "totalCount": 7,
                    "checkRunCountsByState": [
                      { "state": "SUCCESS", "count": 2 }, { "state": "SKIPPED", "count": 1 },
                      { "state": "IN_PROGRESS", "count": 1 }, { "state": "QUEUED", "count": 1 },
                      { "state": "FAILURE", "count": 1 }, { "state": "CANCELLED", "count": 0 }
                    ],
                    "statusContextCountsByState": [ { "state": "PENDING", "count": 1 } ]
                  } } } }] } }] }
              },
              "i91": {
                "__typename": "PullRequest", "state": "OPEN", "title": "a PR", "isDraft": false, "merged": false,
                "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "SUCCESS", "contexts": {
                  "totalCount": 3, "checkRunCountsByState": [ { "state": "SUCCESS", "count": 3 } ], "statusContextCountsByState": []
                } } } }] }
              },
              "i92": {
                "__typename": "PullRequest", "state": "OPEN", "title": "no CI", "isDraft": false, "merged": false,
                "labels": { "nodes": [] }, "commits": { "nodes": [{ "commit": { "statusCheckRollup": null } }] }
              }
            }
          }
        }
        """;

    [Fact]
    public void counts_a_prs_checks_as_running_passed_and_failed_of_the_total()
    {
        var counts = GitHubGraph.ParseCheckCounts("JasperFx", "bobcat", CountsResponse);

        // An issue's closing PR: skipped passed, queued and a pending status context are running.
        counts["JasperFx/bobcat#95"].ShouldBe(new CheckCounts(Running: 3, Passed: 3, Failed: 1, Total: 7));
        counts["JasperFx/bobcat#91"].ShouldBe(new CheckCounts(0, 3, 0, 3));
        // A PR with no CI has no counts, rather than "0 of 0".
        counts.ContainsKey("JasperFx/bobcat#92").ShouldBeFalse();
        counts.ContainsKey("JasperFx/bobcat#90").ShouldBeFalse();
    }

    [Fact]
    public void counts_never_change_what_is_observed()
    {
        // The counts ride the same response, and the observation must not carry them: a count that moves
        // with every finished check would make every sweep news.
        var at = DateTimeOffset.UtcNow;
        var first = GitHubGraph.ParseResponse("JasperFx", "bobcat", CountsResponse, at);
        var later = GitHubGraph.ParseResponse("JasperFx", "bobcat",
            CountsResponse.Replace("\"count\": 2 }", "\"count\": 4 }").Replace("\"IN_PROGRESS\", \"count\": 1", "\"IN_PROGRESS\", \"count\": 0"), at);

        first.Zip(later).ShouldAllBe(pair => pair.First.SameAs(pair.Second));
    }

    [Fact]
    public void the_counts_query_asks_github_for_its_own_tallies()
    {
        var query = GitHubGraph.BuildQuery("JasperFx", "bobcat", [90]);
        query.ShouldContain("checkRunCountsByState { state count }");
        query.ShouldContain("statusContextCountsByState { state count }");
        query.ShouldContain("totalCount");
    }

    [Fact]
    public void a_refusal_surfaces_githubs_own_errors()
    {
        var refusal = """{ "data": null, "errors": [{ "message": "Bad credentials" }] }""";

        var e = Should.Throw<InvalidOperationException>(
            () => GitHubGraph.ParseResponse("JasperFx", "bobcat", refusal, DateTimeOffset.UtcNow));
        e.Message.ShouldContain("Bad credentials");
    }
}

public class GitHubStatusCacheTests
{
    private static GitHubObservation observation(string state = "open", string[]? labels = null)
        => new("o/r#1", "issue", state, "t", labels ?? [], [], [], false, DateTimeOffset.UtcNow);

    [Fact]
    public void upsert_reports_change_only_when_something_beyond_the_timestamp_moved()
    {
        var cache = new GitHubStatusCache();

        cache.Upsert(observation()).ShouldBeTrue(); // first sighting
        cache.Upsert(observation()).ShouldBeFalse(); // same state, newer timestamp
        cache.Upsert(observation(state: "closed")).ShouldBeTrue();
        cache.Upsert(observation(state: "closed", labels: ["agent:working"])).ShouldBeTrue();
    }
}

public class GitHubPollerTests : IDisposable
{
    /// <summary>The poller's output seam, folding into an in-memory snapshot — the recorder path
    /// against the real store is covered in ObservationRecordingTests.</summary>
    private static InMemoryObservationRecorder recorderInto(GitHubStatusCache cache)
        => new(ObservationStores.Empty() with { GitHub = cache });

    private readonly string _plansPath =
        Path.Combine(Path.GetTempPath(), "bobcat-github-poller-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private PlanRegistry registryWith(string yaml)
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), yaml);
        return new PlanRegistry(_plansPath);
    }

    private sealed class FakeClient : IGitHubQueryClient
    {
        public List<string> Queries { get; } = [];
        public required Func<string, string> Respond { get; init; }

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            return Task.FromResult(Respond(query));
        }
    }

    [Fact]
    public void collects_only_bound_issue_and_pr_references_grouped_by_repo()
    {
        var registry = registryWith(
            """
            schema: 1
            plan: refs
            repos:
              bobcat: JasperFx/bobcat
            nodes:
              - id: bound
                kind: issue
                repo: bobcat
                issue: 90
              - id: unbound
                kind: issue
                repo: bobcat
              - id: elsewhere
                kind: issue
                repo: JasperFx/jasperfx
                issue: 486
              - id: ship
                kind: publish
                package: X
                bump: minor
            """);

        var references = GitHubPoller.CollectReferences(registry.All());

        references.Keys.ShouldBe(["JasperFx/bobcat", "JasperFx/jasperfx"], ignoreOrder: true);
        references["JasperFx/bobcat"].ShouldBe([90]);
        references["JasperFx/jasperfx"].ShouldBe([486]);
    }

    [Fact]
    public async Task a_sweep_queries_each_repo_once_and_folds_the_cache()
    {
        var registry = registryWith(
            """
            schema: 1
            plan: sweep
            nodes:
              - id: a
                kind: issue
                repo: JasperFx/bobcat
                issue: 90
            """);

        var cache = new GitHubStatusCache();
        var client = new FakeClient
        {
            Respond = _ => """
                {
                  "data": { "repository": { "i90": {
                    "__typename": "Issue", "state": "CLOSED", "title": "done thing",
                    "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                    "closedByPullRequestsReferences": { "nodes": [] }
                  } } }
                }
                """
        };
        var poller = new GitHubPoller(new FixedPlanReader(registry), recorderInto(cache), client, NullLogger<GitHubPoller>.Instance);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        client.Queries.Count.ShouldBe(1);
        cache.Find("JasperFx/bobcat#90")!.State.ShouldBe("closed");

        // Second sweep: same answer, nothing changed.
        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
    }

    [Fact]
    public async Task a_sweep_leaves_each_prs_ci_counts_in_memory()
    {
        var registry = registryWith(
            """
            schema: 1
            plan: sweep
            nodes:
              - id: a
                kind: pr
                repo: JasperFx/bobcat
                pr: 91
            """);

        var running = 2;
        var client = new FakeClient
        {
            Respond = _ => $$"""
                {
                  "data": { "repository": { "i91": {
                    "__typename": "PullRequest", "state": "OPEN", "title": "a PR", "isDraft": false, "merged": false,
                    "labels": { "nodes": [] },
                    "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "PENDING", "contexts": {
                      "totalCount": 3,
                      "checkRunCountsByState": [ { "state": "SUCCESS", "count": {{3 - running}} }, { "state": "IN_PROGRESS", "count": {{running}} } ],
                      "statusContextCountsByState": []
                    } } } }] }
                  } } }
                }
                """
        };
        var counts = new CheckCountsCache();
        var poller = new GitHubPoller(new FixedPlanReader(registry), recorderInto(new GitHubStatusCache()), client,
            NullLogger<GitHubPoller>.Instance, counts);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        counts.For("JasperFx/bobcat#91").ShouldBe(new CheckCounts(2, 1, 0, 3));

        // A check finishing moves the count, and is no news to the store.
        running = 1;
        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
        counts.For("JasperFx/bobcat#91").ShouldBe(new CheckCounts(1, 2, 0, 3));
    }

    [Fact]
    public async Task a_failing_repo_keeps_its_last_observations()
    {
        var registry = registryWith(
            """
            schema: 1
            plan: flaky
            nodes:
              - id: a
                kind: issue
                repo: JasperFx/bobcat
                issue: 90
            """);

        var cache = new GitHubStatusCache();
        cache.Upsert(new GitHubObservation(
            "JasperFx/bobcat#90", "issue", "open", "still here", [], [], [], false, DateTimeOffset.UtcNow));

        var client = new FakeClient { Respond = _ => throw new HttpRequestException("rate limited") };
        var poller = new GitHubPoller(new FixedPlanReader(registry), recorderInto(cache), client, NullLogger<GitHubPoller>.Instance);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);

        // A poll failure is absence of new evidence, not evidence of absence.
        cache.Find("JasperFx/bobcat#90")!.State.ShouldBe("open");
    }
}
