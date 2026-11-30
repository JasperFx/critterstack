using System.Text.Json;
using Shouldly;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#271 (design #246, server change 1): the runner reports every agent process it holds, with why it runs and its attempt, so the
/// Agents page can place a runner's workers. Pure over the runner's agent records, and the registry's rule that a runner which is not
/// connected reports nothing current.
/// </summary>
public class RunnerWorkerTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private static IReadOnlyDictionary<string, int> attempts(params (string Node, int Attempt)[] made)
        => made.ToDictionary(x => x.Node, x => x.Attempt, StringComparer.Ordinal);

    [Fact]
    public void a_runners_worker_names_the_session_its_claim_was_made_with()
    {
        // A launch claims with a new session; a resolve worker on a PR whose agent cannot be resumed claims with ANOTHER new one
        // (stoat#266), never the session of the agent that opened the PR; a codex launch takes no preset session at all.
        var workers = RunnerWorkers.For(
        [
            new RunnerAgent("marten-tfm", RunnerWorkerKinds.Launch, 1, "/code/marten-tfm", Noon, Session: "s-launch"),
            new RunnerAgent("marten-gate", RunnerWorkerKinds.Resolve, 1, "/code/marten-gate", Noon, Session: "s-resolver", MaxFixAttempts: 5),
            new RunnerAgent("weasel-tfm", RunnerWorkerKinds.Launch, 1, "/code/weasel-tfm", Noon),
        ], attempts(("marten-tfm", 1), ("marten-gate", 1), ("weasel-tfm", 1)), 2);

        workers.Select(x => (x.Node, x.Session)).ShouldBe([("marten-gate", "s-resolver"), ("marten-tfm", "s-launch"), ("weasel-tfm", null)]);

        // And it survives the wire: what the runner posts is what the registry hands the page.
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration());
        registry.Report("net11-1", roundTrip(new PlanRunnerStatus("running", ["marten-gate", "marten-tfm", "weasel-tfm"], [], Workers: workers)));

        registry.Find("net11-1")!.Workers!.Select(x => x.Session).ShouldBe(["s-resolver", "s-launch", null]);
    }

    [Fact]
    public async Task a_disconnected_runner_never_reports_a_worker_as_working()
    {
        var worker = new RunnerWorker("marten-tfm", "s-launch", "/code/marten-tfm", 1, 2, RunnerWorkerKinds.Launch, Noon);

        // Another box's runner: only time says it went quiet.
        var clock = new Clock(Noon);
        var quiet = new PlanRunnerRegistry(clock, gone: _ => false);
        quiet.Register(registration());
        quiet.Report("net11-1", new PlanRunnerStatus("running", ["marten-tfm"], [], Workers: [worker]));
        await connectAndDrop(quiet, "net11-1");

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace - TimeSpan.FromSeconds(1);
        quiet.Find("net11-1")!.Workers.ShouldBe([worker]);

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace + TimeSpan.FromSeconds(1);
        var disconnected = quiet.Find("net11-1")!;
        disconnected.State.ShouldBe("disconnected");
        disconnected.Workers.ShouldNotBeNull().ShouldBeEmpty();

        // This box's runner whose process is dead: gone at once.
        var gone = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        gone.Register(registration());
        gone.Report("net11-1", new PlanRunnerStatus("running", ["marten-tfm"], [], Workers: [worker]));
        await connectAndDrop(gone, "net11-1");

        var dead = gone.Find("net11-1")!;
        dead.State.ShouldBe("gone");
        dead.Workers.ShouldNotBeNull().ShouldBeEmpty();
        gone.AllByPlan()["net11"].Single().Workers.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public void a_fix_resume_is_reported_with_its_fix_attempt_never_as_a_new_launch()
    {
        // marten-tfm was launched twice (2 of --max-attempts 2); its agent is now resumed for the first of five rebases another PR's merge
        // cost it. The resume's own count is that rebase, never a third launch.
        var workers = RunnerWorkers.For(
        [
            new RunnerAgent("marten-tfm", RunnerWorkerKinds.Rebase, 1, "/code/marten-tfm", Noon, "s-1", "claude-sonnet-5-5", MaxFixAttempts: 5,
                Log: "/code/stoat-agent-marten-tfm.log"),
            new RunnerAgent("weasel-tfm", RunnerWorkerKinds.Launch, 2, "/code/weasel-tfm", Noon, "s-2"),
            new RunnerAgent("polecat-tfm", RunnerWorkerKinds.Answer, 0, "/code/polecat-tfm", Noon, "s-3"),
        ], attempts(("marten-tfm", 2), ("weasel-tfm", 2), ("polecat-tfm", 1)), 2);

        var rebase = workers.Single(x => x.Node == "marten-tfm");
        rebase.Kind.ShouldBe("rebase");
        rebase.Attempt.ShouldBe(2);
        rebase.MaxAttempts.ShouldBe(2);
        rebase.FixAttempt.ShouldBe(1);
        rebase.MaxFixAttempts.ShouldBe(5);
        rebase.Model.ShouldBe("claude-sonnet-5-5");
        rebase.Log.ShouldBe("/code/stoat-agent-marten-tfm.log");

        var launch = workers.Single(x => x.Node == "weasel-tfm");
        launch.Kind.ShouldBe("launch");
        launch.Attempt.ShouldBe(2);
        launch.FixAttempt.ShouldBeNull();
        launch.MaxFixAttempts.ShouldBeNull();

        // An answer spends nothing: it is the node's attempt it continues, with no fix count.
        var answer = workers.Single(x => x.Node == "polecat-tfm");
        answer.Attempt.ShouldBe(1);
        answer.FixAttempt.ShouldBeNull();
    }

    [Fact]
    public void a_fix_resume_on_a_node_an_earlier_runner_launched_says_this_runner_made_no_attempt()
    {
        // After a restart the runner takes back the PR's budgets from the store, not its launches: 0 is the honest count, never a guess of 1.
        var worker = RunnerWorkers.For([new RunnerAgent("marten-tfm", RunnerWorkerKinds.FixCi, 2, "/code/marten-tfm", Noon, "s-1", MaxFixAttempts: 2)],
            attempts(), 2).Single();

        worker.Attempt.ShouldBe(0);
        worker.FixAttempt.ShouldBe(2);
    }

    [Theory]
    [InlineData(FollowUpKind.FixCi, false, false, "fix-ci")]
    [InlineData(FollowUpKind.Rebase, false, false, "rebase")]
    [InlineData(FollowUpKind.FixGate, false, false, "fix-gate")]
    [InlineData(FollowUpKind.TestResolution, false, false, "test-resolution")]
    [InlineData(FollowUpKind.FixCi, true, false, "restart")]
    [InlineData(FollowUpKind.Rebase, false, true, "resolve")]
    public void every_follow_up_is_reported_as_the_kind_of_resume_it_is(FollowUpKind kind, bool restart, bool fresh, string expected)
    {
        var pr = new PullRequestView(5852, PullRequestView.UrlFor("JasperFx/marten", 5852), "open", null, null, [], null, null, null, "abc1234", null, "main");
        var followUp = new FollowUp("marten-tfm", kind, "JasperFx/marten#5852", pr, 1, 2, Restart: restart, Fresh: fresh);

        followUp.WorkerKind.ShouldBe(expected);
        RunnerWorkerKinds.All.ShouldContain(expected);
        RunnerWorkerKinds.FollowUps.ShouldContain(expected);
    }

    [Fact]
    public void a_status_from_a_runner_without_workers_still_reads()
    {
        // What a runner from before stoat#271 posts: no workers field. It still reads; the page places its nodes by Running and the claims.
        const string older = """
            {"state":"running","running":["marten-tfm"],"callouts":[],"detail":null}
            """;
        var status = JsonSerializer.Deserialize<PlanRunnerStatus>(older, PlanRunnerEndpoints.Json)!;
        status.Workers.ShouldBeNull();

        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration());
        registry.Report("net11-1", status).ShouldBeTrue();

        var view = registry.Find("net11-1")!;
        view.State.ShouldBe("running");
        view.Running.ShouldBe(["marten-tfm"]);
        view.Workers.ShouldBeNull();

        // And the page reads it back with the field absent, not a list it would take for "this runner holds nothing".
        var wire = JsonSerializer.SerializeToElement(view, PlanRunnerEndpoints.Json);
        (wire.TryGetProperty("workers", out var workers) ? workers.ValueKind : JsonValueKind.Null).ShouldBe(JsonValueKind.Null);
    }

    // ------------------------------------------------------------------- helpers

    private static PlanRunnerRegistration registration() => new("net11-1", "net11", "/code/marten", "JasperFx/marten", "box", 4242, false);

    private static PlanRunnerStatus roundTrip(PlanRunnerStatus status)
        => JsonSerializer.Deserialize<PlanRunnerStatus>(JsonSerializer.Serialize(status, PlanRunnerEndpoints.Json), PlanRunnerEndpoints.Json)!;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Open the runner's stream and close it again: a runner that was connected and is not now.</summary>
    private static async Task connectAndDrop(PlanRunnerRegistry registry, string runnerId)
    {
        await using var stream = registry.Stream(runnerId, null, TimeSpan.FromMilliseconds(20), CancellationToken.None).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();
    }
}
