using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A server with no token idled silently while every issue node read unknown, and a spent rate limit was asked
/// again every sweep with a stack trace per repository. The sweep now finds the GitHub CLI's token, pauses until the limit
/// resets, and a never-observed node says why.
/// </summary>
public class GitHubSweepHealthTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly string _plansPath = Path.Combine(Path.GetTempPath(), "critterstack-github-health-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private const string Plan =
        """
        schema: 1
        plan: sweep
        nodes:
          - id: a
            kind: issue
            repo: JasperFx/bobcat
            issue: 90
          - id: b
            kind: issue
            repo: JasperFx/wolverine
            issue: 7
        """;

    private PlanRegistry registry()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "plan.yaml"), Plan);
        return new PlanRegistry(_plansPath);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class LimitedClient : IGitHubQueryClient
    {
        public int Asked { get; private set; }
        public DateTimeOffset? LimitedUntil { get; set; }

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
        {
            Asked++;
            if (LimitedUntil is { } until) throw new GitHubRateLimitedException(until);
            return Task.FromResult("""{ "data": { "repository": { } } }""");
        }
    }

    // ------------------------------------------------------------------- reading a spent limit

    [Fact]
    public void graphqls_rate_limited_error_is_a_spent_limit_until_the_reset_header()
    {
        var reset = Noon.AddMinutes(20);
        GitHubRateLimit.SpentUntil(200, "0", reset.ToUnixTimeSeconds().ToString(), null,
                """{"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded for user ID 179211."}]}""", Noon)
            .ShouldBe(reset);
    }

    [Fact]
    public void a_secondary_limit_waits_its_retry_after()
    {
        GitHubRateLimit.SpentUntil(403, null, null, "90", "{}", Noon).ShouldBe(Noon.AddSeconds(90));
        GitHubRateLimit.SpentUntil(429, "0", null, null, "{}", Noon).ShouldBe(Noon + GitHubRateLimit.MinimumPause);
    }

    [Fact]
    public void an_ordinary_answer_or_refusal_is_never_a_spent_limit()
    {
        // The request that spends the last point still answers with its data.
        GitHubRateLimit.SpentUntil(200, "0", Noon.ToUnixTimeSeconds().ToString(), null, """{ "data": {} }""", Noon).ShouldBeNull();
        GitHubRateLimit.SpentUntil(403, "4000", null, null, """{"message":"Resource not accessible by integration"}""", Noon).ShouldBeNull();
    }

    [Fact]
    public void a_reset_stamped_in_the_past_never_becomes_a_tight_loop()
    {
        GitHubRateLimit.SpentUntil(200, "0", Noon.AddMinutes(-5).ToUnixTimeSeconds().ToString(), null, "\"RATE_LIMITED\"", Noon)
            .ShouldBe(Noon + GitHubRateLimit.MinimumPause);
    }

    // ------------------------------------------------------------------- the pause

    [Fact]
    public async Task a_spent_limit_stops_the_sweep_and_nothing_is_asked_until_it_resets()
    {
        var client = new LimitedClient { LimitedUntil = Noon.AddMinutes(20) };
        var health = new GitHubSweepHealth();
        var time = new ManualTime(Noon);
        var poller = new GitHubPoller(new FixedPlanReader(registry()), new InMemoryObservationRecorder(ObservationStores.Empty()),
            client, NullLogger<GitHubPoller>.Instance, health: health, time: time);

        await poller.SweepAsync(TestContext.Current.CancellationToken);
        // Two repositories, and the second is never asked once the first says the limit is spent.
        client.Asked.ShouldBe(1);
        health.Problem(time.Now).ShouldStartWith("GitHub's rate limit is spent: the sweep resumes at");

        time.Now = Noon.AddMinutes(10);
        await poller.SweepAsync(TestContext.Current.CancellationToken);
        client.Asked.ShouldBe(1);

        client.LimitedUntil = null;
        time.Now = Noon.AddMinutes(21);
        await poller.SweepAsync(TestContext.Current.CancellationToken);
        client.Asked.ShouldBe(3);
        health.Problem(time.Now).ShouldBeNull();
    }

    [Fact]
    public void a_pause_is_logged_once_however_many_times_it_is_hit()
    {
        var health = new GitHubSweepHealth();
        health.RateLimited(Noon.AddMinutes(20), Noon).ShouldBeTrue();
        health.RateLimited(Noon.AddMinutes(20), Noon.AddMinutes(1)).ShouldBeFalse();
        health.RateLimited(Noon.AddHours(2), Noon.AddMinutes(30)).ShouldBeTrue();
    }

    // ------------------------------------------------------------------- the token

    private static IConfiguration config(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();

    private static string? noEnvironment(string _) => null;

    [Fact]
    public void with_no_token_configured_the_github_clis_own_is_used()
    {
        GitHubQueryClient.ResolveToken(config(), () => "gho_from_gh", noEnvironment).ShouldBe("gho_from_gh");
        GitHubQueryClient.ResolveToken(config(("CritterStack:GitHubToken", "configured")), () => "gho_from_gh", noEnvironment).ShouldBe("configured");
        GitHubQueryClient.ResolveToken(config(), () => "gho_from_gh", x => x == "GH_TOKEN" ? "from_env" : null).ShouldBe("from_env");
    }

    [Fact]
    public void a_host_that_turns_the_cli_off_never_asks_it()
    {
        var asked = false;
        GitHubQueryClient.ResolveToken(config(("CritterStack:GitHubTokenFromGh", "false")), () => { asked = true; return "gho"; }, noEnvironment).ShouldBeNull();
        asked.ShouldBeFalse();
    }

    // ------------------------------------------------------------------- the node says why

    private static NodeStatusView node(string id, ObservationStores stores)
    {
        var plan = new RegisteredPlan("sweep", PlanSource.Store, PlanParser.Parse(Plan).Document, null, Noon, []);
        return PlanStatus.For(plan, stores).Nodes.Single(x => x.Id == id);
    }

    [Fact]
    public void a_never_observed_issue_says_why_github_could_not_be_read()
    {
        var unknown = node("a", ObservationStores.Empty() with { GitHubProblem = GitHubSweepHealth.NoToken });

        unknown.Status.ShouldBe("unknown");
        unknown.Detail.ShouldBe(GitHubSweepHealth.NoToken);
    }

    [Fact]
    public void an_issue_observed_before_the_limit_keeps_its_last_observation()
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#90", "issue", "closed", "t", [], [], [], false, Noon));

        var seen = node("a", ObservationStores.Empty() with { GitHub = gitHub, GitHubProblem = "GitHub's rate limit is spent: the sweep resumes at 12:20" });

        seen.Status.ShouldBe("done");
    }

    // ------------------------------------------------------------------- a throttled or failing sweep, on the plan

    [Fact]
    public void a_secondary_limit_is_a_spent_limit_even_with_primary_points_left()
        => GitHubRateLimit.SpentUntil(403, "4399", null, null,
                """{"message":"You have exceeded a secondary rate limit. Please wait a few minutes before you try again."}""", Noon)
            .ShouldBe(Noon + GitHubRateLimit.MinimumPause);

    private sealed class FailingClient : IGitHubQueryClient
    {
        public bool Fail { get; set; } = true;

        public Task<string> PostQueryAsync(string query, CancellationToken ct)
            => Fail
                ? throw new HttpRequestException("GitHub GraphQL returned 502: Bad Gateway\n<html>…</html>")
                : Task.FromResult("""{ "data": { "repository": { } } }""");
    }

    [Fact]
    public async Task a_failing_sweep_says_which_repository_and_since_when_until_it_answers_again()
    {
        var client = new FailingClient();
        var health = new GitHubSweepHealth();
        var time = new ManualTime(Noon);
        var poller = new GitHubPoller(new FixedPlanReader(registry()), new InMemoryObservationRecorder(ObservationStores.Empty()),
            client, NullLogger<GitHubPoller>.Instance, health: health, time: time);

        await poller.SweepAsync(TestContext.Current.CancellationToken);
        time.Now = Noon.AddMinutes(5);
        await poller.SweepAsync(TestContext.Current.CancellationToken);

        // Since the FIRST failure, with the first line of the reason, and the other repository counted.
        health.Problem(time.Now).ShouldBe(
            $"the GitHub sweep has been failing for JasperFx/bobcat (and 1 other repository) since {Noon.ToLocalTime():HH:mm}: GitHub GraphQL returned 502: Bad Gateway");

        client.Fail = false;
        time.Now = Noon.AddMinutes(20);
        await poller.SweepAsync(TestContext.Current.CancellationToken);
        health.Problem(time.Now).ShouldBeNull();
    }

    [Fact]
    public void a_repository_no_plan_references_any_more_is_never_failing()
    {
        var health = new GitHubSweepHealth();
        health.Failed("JasperFx/gone", "502", Noon);

        health.Referenced(["JasperFx/bobcat"]);

        health.Problem(Noon).ShouldBeNull();
    }

    [Fact]
    public void the_problem_is_on_a_plan_that_reads_github_and_never_on_one_that_does_not()
    {
        var stores = ObservationStores.Empty() with { GitHubProblem = GitHubSweepHealth.NoToken };
        var reads = new RegisteredPlan("sweep", PlanSource.Store, PlanParser.Parse(Plan).Document, null, Noon, []);
        var gatesOnly = new RegisteredPlan("gates", PlanSource.Store, PlanParser.Parse(
            """
            schema: 1
            plan: gates
            nodes:
              - id: suite-green
                kind: test-run-gate
            """).Document, null, Noon, []);

        PlanStatus.For(reads, stores).GitHubProblem.ShouldBe(GitHubSweepHealth.NoToken);
        PlanStatus.For(gatesOnly, stores).GitHubProblem.ShouldBeNull();
    }
}
