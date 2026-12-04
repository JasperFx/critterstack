using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// GitHub charges a GraphQL query for every call it COULD need, so reading every check run's annotations in the
/// sweep made one repository's query cost 594 points (27 without) once a minute, and the box's whole budget went to critterstack.
/// The sweep now reads annotations only for the check runs that failed, by id, and each one once.
/// </summary>
public class GitHubSweepCostTests : IDisposable
{
    private readonly string _plansPath = Path.Combine(Path.GetTempPath(), "critterstack-github-cost-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private PlanRegistry registry()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"),
            """
            schema: 1
            plan: cost
            nodes:
              - id: a
                kind: pr
                repo: JasperFx/bobcat
                pr: 641
            """);
        return new PlanRegistry(_plansPath);
    }

    // The sweep's answer as it comes now: check runs with ids and no annotations.
    private static string sweep(params string[] failingIds) =>
        $$"""
        {
          "data": {
            "rateLimit": { "cost": 3, "remaining": 4990, "resetAt": "2026-10-22T17:00:00Z" },
            "repository": {
              "defaultBranch": { "name": "main", "target": { "oid": "1a2b3c", "messageHeadline": "Merge #639",
                "statusCheckRollup": { "state": "FAILURE", "contexts": { "nodes": [
                  { "__typename": "CheckRun", "id": "CR_main", "name": "test", "conclusion": "FAILURE", "status": "COMPLETED" }
                ] } } } },
              "i641": {
                "__typename": "PullRequest", "state": "OPEN", "title": "a PR", "isDraft": false, "merged": false,
                "mergeStateStatus": "UNSTABLE", "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "FAILURE", "contexts": {
                  "totalCount": 2, "checkRunCountsByState": [], "statusContextCountsByState": [],
                  "nodes": [
                    { "__typename": "CheckRun", "id": "CR_build", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED" }
                    {{string.Concat(failingIds.Select(id => $$""", { "__typename": "CheckRun", "id": "{{id}}", "name": "test-{{id}}", "conclusion": "FAILURE", "status": "COMPLETED" }"""))}}
                  ] } } } }] }
              }
            }
          }
        }
        """;

    private static string annotationsFor(IEnumerable<string> ids) =>
        """{ "data": { "nodes": [""" + string.Join(", ", ids.Select(id =>
            $$"""{ "id": "{{id}}", "annotations": { "nodes": [ { "title": "Tests.{{id}}", "message": "Expected 2 but was 1", "annotationLevel": "FAILURE" } ] } }"""))
        + "] } }";

    private sealed class Client : IGitHubQueryClient
    {
        public List<string> Queries { get; } = [];
        public string Sweep { get; set; } = sweep("CR_test");
        public bool AnnotationsFail { get; set; }

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            if (!query.Contains("nodes(ids:")) return Task.FromResult(Sweep);
            if (AnnotationsFail) throw new HttpRequestException("GitHub GraphQL returned 502");

            var ids = System.Text.RegularExpressions.Regex.Matches(query, "\"(CR_[a-z]+)\"").Select(m => m.Groups[1].Value);
            return Task.FromResult(annotationsFor(ids));
        }
    }

    private (GitHubPoller Poller, CheckCountsCache Counts) poller(Client client)
    {
        var counts = new CheckCountsCache();
        return (new GitHubPoller(new FixedPlanReader(registry()), new InMemoryObservationRecorder(ObservationStores.Empty()),
            client, NullLogger<GitHubPoller>.Instance, counts), counts);
    }

    [Fact]
    public void only_failed_check_runs_are_asked_about()
    {
        GitHubGraph.FailingCheckRunIds(sweep("CR_test")).ShouldBe(["CR_main", "CR_test"]);
        GitHubGraph.AnnotationsQuery(["CR_main", "CR_test"]).ShouldStartWith("query { nodes(ids: [\"CR_main\", \"CR_test\"])");
    }

    [Fact]
    public async Task a_failing_run_still_names_its_failing_test_through_its_own_query()
    {
        var client = new Client();
        var (sweeper, counts) = poller(client);

        await sweeper.SweepAsync(TestContext.Current.CancellationToken);

        client.Queries.Count.ShouldBe(2);
        counts.LiveFor("JasperFx/bobcat#641")!.FailingTests.ShouldBe(["Tests.CR_test"]);
        counts.BaseFor("JasperFx/bobcat")!.Value.Health.FailingTests.ShouldBe(["Tests.CR_main"]);
    }

    [Fact]
    public async Task a_runs_annotations_are_asked_for_once_and_a_new_failure_alone_after()
    {
        var client = new Client();
        var (sweeper, counts) = poller(client);

        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        client.Queries.Count(x => x.Contains("nodes(ids:")).ShouldBe(1);
        counts.LiveFor("JasperFx/bobcat#641")!.FailingTests.ShouldBe(["Tests.CR_test"]);

        client.Sweep = sweep("CR_test", "CR_other");
        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        client.Queries.Last().ShouldContain("nodes(ids: [\"CR_other\"])");
        counts.LiveFor("JasperFx/bobcat#641")!.FailingTests.ShouldBe(["Tests.CR_test", "Tests.CR_other"]);
    }

    [Fact]
    public async Task annotations_that_cannot_be_read_leave_the_failing_check_named()
    {
        var client = new Client { AnnotationsFail = true };
        var (sweeper, counts) = poller(client);

        await sweeper.SweepAsync(TestContext.Current.CancellationToken);

        var live = counts.LiveFor("JasperFx/bobcat#641")!;
        live.FailingChecks.ShouldBe(["test-CR_test"]);
        live.FailingTests.ShouldBeEmpty();
    }

    [Fact]
    public void a_failed_check_carries_how_it_ended()
    {
        // critterstack#38: from what the query already asks, a check run's conclusion and a status context's state.
        using var document = System.Text.Json.JsonDocument.Parse(
            """
            [
              { "__typename": "CheckRun", "name": "test", "conclusion": "FAILURE", "status": "COMPLETED" },
              { "__typename": "CheckRun", "name": "long-suite", "conclusion": "CANCELLED", "status": "COMPLETED" },
              { "__typename": "CheckRun", "name": "slow", "conclusion": "TIMED_OUT", "status": "COMPLETED" },
              { "__typename": "CheckRun", "name": "docs", "conclusion": "SUCCESS", "status": "COMPLETED" },
              { "__typename": "StatusContext", "context": "ci/legacy", "state": "ERROR" }
            ]
            """);

        GitHubGraph.FailedChecksOf(document.RootElement.EnumerateArray().ToList()).ShouldBe([
            new FailedCheck("test", "failure"), new FailedCheck("long-suite", "cancelled"), new FailedCheck("slow", "timed_out"),
            new FailedCheck("ci/legacy", "error")
        ]);
    }

    [Fact]
    public void a_query_says_what_it_cost()
        => GitHubGraph.CostOf(sweep()).ShouldBe((3, 4990));

    // ------------------------------------------------------------------- the merge commit

    [Fact]
    public void the_sweep_query_cost_never_moves_for_the_merge_commit()
    {
        var sixty = GitHubGraph.BuildQuery("JasperFx", "bobcat", Enumerable.Range(780, 60).ToArray());
        sixty.ShouldContain("fragment PrFacts on PullRequest { isDraft mergeable mergeStateStatus reviewDecision mergedAt baseRefName headRefOid mergeCommit { oid } }");

        // A scalar under one object adds no call GitHub could need, so the estimate is the same with it and without.
        estimatedCost(sixty).ShouldBe(estimatedCost(sixty.Replace("mergeCommit { oid } ", "")));

        // Measured with rateLimit(dryRun: true) against JasperFx/bobcat on 2026-11-12, with mergeCommit and without: 16 points for
        // these 60 references, 1 for three. The estimate is GitHub's own rule, so a change that moves it moves the real cost.
        estimatedCost(sixty).ShouldBe(16);
        estimatedCost(GitHubGraph.BuildQuery("JasperFx", "bobcat", [819, 821, 830])).ShouldBe(1);
    }

    /// <summary>
    /// GitHub's documented cost of a GraphQL query: every connection (a field paged with <c>first</c> or <c>last</c>) is one call
    /// for each item its enclosing connections could return, summed, divided by 100 and rounded, and never under 1. Fragments are
    /// spread in place first.
    /// </summary>
    private static int estimatedCost(string query)
    {
        var fragments = Regex.Matches(query, @"fragment (\w+) on \w+ \{")
            .ToDictionary(m => m.Groups[1].Value, m => selectionAt(query, m.Index + m.Length - 1));
        var operation = selectionAt(query, query.IndexOf('{'));

        string expand(string text, int depth)
        {
            depth.ShouldBeLessThan(20, "a fragment spreads itself");
            return Regex.Replace(text, @"\.\.\.(?!\s*on\b)(\w+)", m => expand(fragments[m.Groups[1].Value], depth + 1));
        }

        var expanded = expand(operation, 0);
        var calls = 0L;
        var multipliers = new Stack<long>([1]);
        var connection = new Regex(@"\G\w+\([^)]*\b(?:first|last): (\d+)[^)]*\) \{");
        for (var i = 0; i < expanded.Length; i++)
        {
            if ((i == 0 || !char.IsLetterOrDigit(expanded[i - 1])) && connection.Match(expanded, i) is { Success: true } page)
            {
                calls += multipliers.Peek();
                multipliers.Push(multipliers.Peek() * long.Parse(page.Groups[1].Value));
                i += page.Length - 1;
            }
            else if (expanded[i] == '{') multipliers.Push(multipliers.Peek());
            else if (expanded[i] == '}') multipliers.Pop();
        }

        return Math.Max(1, (int)Math.Round(calls / 100.0, MidpointRounding.AwayFromZero));
    }

    /// <summary>The text between the brace at <paramref name="open"/> and its match.</summary>
    private static string selectionAt(string query, int open)
    {
        var depth = 0;
        for (var i = open; i < query.Length; i++)
        {
            if (query[i] == '{') depth++;
            else if (query[i] == '}' && --depth == 0) return query.Substring(open + 1, i - open - 1);
        }

        throw new InvalidOperationException("unbalanced braces in the sweep query");
    }

    // ------------------------------------------------------------------- settled references

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class IssuesClient : IGitHubQueryClient
    {
        public List<string> Queries { get; } = [];

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            // #1 is closed, #2 open; each alias answers only if it was asked for.
            string issue(int n, string state) => query.Contains($"i{n}:")
                ? "\"i" + n + "\": { \"__typename\": \"Issue\", \"state\": \"" + state + "\", \"title\": \"t\", \"assignees\": { \"nodes\": [] }, "
                  + "\"labels\": { \"nodes\": [] }, \"closedByPullRequestsReferences\": { \"nodes\": [] } }"
                : "";
            var parts = new[] { issue(1, "CLOSED"), issue(2, "OPEN") }.Where(x => x.Length > 0);
            return Task.FromResult($$"""{ "data": { "repository": { {{string.Join(", ", parts)}} } } }""");
        }
    }

    [Fact]
    public async Task a_settled_reference_is_read_on_a_full_sweep_only_and_an_open_one_every_sweep()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"),
            """
            schema: 1
            plan: settled
            nodes:
              - id: done
                kind: issue
                repo: JasperFx/bobcat
                issue: 1
              - id: open
                kind: issue
                repo: JasperFx/bobcat
                issue: 2
            """);
        var client = new IssuesClient();
        var time = new ManualTime(new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero));
        var sweeper = new GitHubPoller(new FixedPlanReader(new PlanRegistry(_plansPath)), new InMemoryObservationRecorder(ObservationStores.Empty()),
            client, NullLogger<GitHubPoller>.Instance, time: time);

        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        client.Queries.Last().ShouldContain("i1:");

        time.Now = time.Now.AddMinutes(1);
        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        client.Queries.Last().ShouldNotContain("i1:");
        client.Queries.Last().ShouldContain("i2:");

        time.Now = time.Now.AddMinutes(15);
        await sweeper.SweepAsync(TestContext.Current.CancellationToken);
        client.Queries.Last().ShouldContain("i1:");
    }
}
