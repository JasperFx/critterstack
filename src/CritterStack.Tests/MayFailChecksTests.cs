using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Supervisor;
using Wolverine;

namespace CritterStack.Tests;

/// <summary>
/// Checks a repository lets FAIL without blocking a merge (critterstack#88): a <c>continue-on-error</c> job that is expected to end red,
/// such as Marten's <c>ready-to-run (runtime-async watch)</c>, which GitHub reports as a failure on every PR. With every failed check one of
/// them (or one that may be cancelled), the PR's CI reads passed, so merge-on-green, the card and checks-passed agree; the check still
/// shows. Nor does one turn the default branch red. A person's word, relayed over MCP only by a plan's live lead.
/// </summary>
public class MayFailChecksTests : IAsyncLifetime
{
    private const string Repo = "JasperFx/marten";
    private const string Watch = "ready-to-run (runtime-async watch)";

    private CritterStackHost _host = null!;
    private readonly CheckCountsCache _counts = new();

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("may-fail", opts => opts.Services.AddSingleton(_counts));

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------- the rule, pure

    [Fact]
    public void a_failure_on_the_may_fail_list_reads_passed_and_is_still_named()
    {
        var read = MayCancelChecks.Effective("failure", [new FailedCheck(Watch, "failure")], new CheckCounts(0, 9, 1, 10), null, ["ready-to-run (*)"]);

        read.Checks.ShouldBe("success");
        read.MayFail.ShouldBe([new FailedCheck(Watch, "failure")]);
        read.MayCancel.ShouldBeEmpty();
    }

    [Fact]
    public void any_ending_may_fail_and_a_check_on_both_lists_counts_once()
    {
        var failed = new[] { new FailedCheck(Watch, "timed_out"), new FailedCheck("CIRabbitMQ", "cancelled") };
        var read = MayCancelChecks.Effective("failure", failed, new CheckCounts(1, 8, 2, 11), ["CIRabbitMQ", Watch], [Watch]);

        read.Checks.ShouldBe("pending");
        read.MayFail.ShouldBe([new FailedCheck(Watch, "timed_out")]);
        read.MayCancel.ShouldBe([new FailedCheck("CIRabbitMQ", "cancelled")]);
    }

    [Fact]
    public void a_failed_check_on_neither_list_keeps_the_failure()
    {
        var read = MayCancelChecks.Effective("failure", [new FailedCheck(Watch, "failure"), new FailedCheck("test", "failure")],
            new CheckCounts(0, 8, 2, 10), null, [Watch]);

        read.Checks.ShouldBe("failure");
        read.MayFail.ShouldBe([new FailedCheck(Watch, "failure")]);
    }

    [Fact]
    public void failed_checks_not_yet_read_leave_githubs_word()
        => MayCancelChecks.Effective("failure", null, null, null, [Watch]).Checks.ShouldBe("failure");

    [Fact]
    public void a_default_branch_red_only_on_checks_that_may_fail_is_not_red()
    {
        var health = new DefaultBranchHealth(Repo, "master", "abc1234", "Merge #6295", "failure", [Watch], []);

        var read = MayFailChecks.Read(health, ["ready-to-run (*)"]);
        read.Red.ShouldBeFalse();
        read.FailingChecks.ShouldBeEmpty();
        read.MayFail.ShouldBe([Watch]);

        // A real failure beside it is still red, naming only the real one.
        var both = MayFailChecks.Read(health with { FailingChecks = [Watch, "test"] }, [Watch]);
        both.Red.ShouldBeTrue();
        both.FailingChecks.ShouldBe(["test"]);

        MayFailChecks.Read(health, null).ShouldBeSameAs(health);
    }

    // ------------------------------------------------------------------- the default branch, as the sweep records it

    private sealed class Repositories(params RepositoryRecord[] records) : IRepositoryReader
    {
        public Task<RepositoryRegistry> LoadAsync(CancellationToken ct) => Task.FromResult(new RepositoryRegistry(records));
    }

    private sealed class Sweep(string response) : IGitHubQueryClient
    {
        public Task<string> PostQueryAsync(string query, CancellationToken ct) => Task.FromResult(response);
    }

    private static string sweepOf(string state, params string[] failing) =>
        $$"""
        {
          "data": {
            "rateLimit": { "cost": 3, "remaining": 4990, "resetAt": "2026-12-14T17:00:00Z" },
            "repository": {
              "defaultBranch": { "name": "master", "target": { "oid": "abc1234", "messageHeadline": "Merge #6295",
                "statusCheckRollup": { "state": "{{state}}", "contexts": { "nodes": [
                  { "__typename": "CheckRun", "id": "CR_build", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED" }
                  {{string.Concat(failing.Select((name, i) => $$""", { "__typename": "CheckRun", "id": "CR_{{i}}", "name": "{{name}}", "conclusion": "FAILURE", "status": "COMPLETED" }"""))}}
                ] } } } },
              "i6295": null
            }
          }
        }
        """;

    private static async Task<CheckCountsCache> sweptWith(string response, RepositoryRecord? marten)
    {
        var plans = Path.Combine(Path.GetTempPath(), "critterstack-may-fail-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(plans);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(plans, "plan.yaml"),
                $"schema: 1\nplan: m\nnodes:\n  - id: a\n    kind: pr\n    repo: {Repo}\n    pr: 6295\n", ct);
            var counts = new CheckCountsCache();
            var poller = new GitHubPoller(new FixedPlanReader(new PlanRegistry(plans)), new InMemoryObservationRecorder(ObservationStores.Empty()),
                new Sweep(response), NullLogger<GitHubPoller>.Instance, counts, repositories: marten is null ? new Repositories() : new Repositories(marten));
            await poller.SweepAsync(ct);
            return counts;
        }
        finally
        {
            try { Directory.Delete(plans, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public async Task a_check_that_may_fail_never_turns_the_default_branch_red()
    {
        var marten = new RepositoryRecord { Slug = Repo, MayFailChecks = [Watch] };

        // Red only on the watch: not red, and the watch is set aside where it can still be read.
        var known = (await sweptWith(sweepOf("FAILURE", Watch), marten)).BaseFor(Repo)!.Value;
        known.Red.ShouldBeNull();
        known.Health.MayFail.ShouldBe([Watch]);

        // With nobody's word on it, GitHub's red stands.
        (await sweptWith(sweepOf("FAILURE", Watch), null)).BaseFor(Repo)!.Value.Red.ShouldNotBeNull();

        // And a real failure beside it is red, naming the real one only.
        (await sweptWith(sweepOf("FAILURE", Watch, "test"), marten)).BaseFor(Repo)!.Value.Red!.Checks.ShouldBe(["test"]);
    }

    // ------------------------------------------------------------------- over a real host

    private async Task seed()
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(Repo, null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("p", """
            schema: 1
            plan: p
            nodes:
              - id: fix
                kind: issue
                repo: JasperFx/marten
                issue: 6294
            """, "seed"), ct)).Succeeded.ShouldBeTrue();

        await _host.Recorder.RecordAsync(new GitHubObservation($"{Repo}#6294", "issue", "open", "the fix", [], [],
            [new ClosingPr(6295, "open", false, "failure", Mergeable: "mergeable", HeadSha: "bbb2222bbb")], false, DateTimeOffset.UtcNow), ct);
        _counts.Record($"{Repo}#6295", new PullRequestLive(new CheckCounts(0, 9, 1, 10), [Watch], "unstable",
            FailedChecks: [new FailedCheck(Watch, "failure")]));
    }

    private async Task<NodeStatusView> fix()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"].Nodes.Single();

    private Task<RepositoryCommandResult> mayFail(string check, bool mayFail = true)
        => _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetCheckMayFail(Repo, check, mayFail, "jeremy"), ct);

    [Fact]
    public async Task a_failed_check_the_repository_lets_fail_no_longer_fails_the_pr_and_still_shows()
    {
        await seed();

        var before = (await fix()).Prs!.Single();
        before.CiFailing.ShouldBeTrue();
        before.MayFail.ShouldBeNull();

        (await mayFail("ready-to-run (*)")).EventsAppended.ShouldBe(1);
        (await mayFail("ready-to-run (*)")).EventsAppended.ShouldBe(0);

        var node = await fix();
        var pr = node.Prs!.Single();
        pr.Checks.ShouldBe("success");
        pr.ObservedChecks.ShouldBe("failure");
        pr.MayFail!.Single().ShouldBe(new FailedCheck(Watch, "failure"));
        pr.MayCancel.ShouldBeNull();
        pr.FailedChecks!.Single().Name.ShouldBe(Watch);
        pr.CiFailing.ShouldBeFalse();
        node.Checks.ShouldBe("success");
        node.StanceWhy.ShouldNotBe("CI failing");

        // Taken back, the failure blocks again.
        (await mayFail("ready-to-run (*)", false)).EventsAppended.ShouldBe(1);
        (await fix()).Prs!.Single().CiFailing.ShouldBeTrue();
    }

    [Fact]
    public async Task the_repository_carries_its_checks_that_may_fail()
    {
        await seed();
        (await mayFail(Watch)).Succeeded.ShouldBeTrue();

        var repository = (await _host.Repositories.LoadAsync(ct)).Find(Repo)!;
        repository.MayFailChecks.ShouldBe([Watch]);
        repository.MayCancelChecks.ShouldBeEmpty();
        RepositoryView.From(repository).MayFailChecks.ShouldBe([Watch]);
    }

    [Fact]
    public async Task naming_no_check_or_every_check_is_refused()
    {
        await seed();

        (await mayFail("  ")).Errors.Single().ShouldContain("name the check");
        (await mayFail("**")).Errors.Single().ShouldContain("every check");
    }

    [Fact]
    public async Task checks_passed_on_the_event_stream_means_what_the_repository_means()
    {
        await seed();
        await _host.Feed.PassAsync(ct);

        (await mayFail(Watch)).EventsAppended.ShouldBe(1);
        var said = await _host.Feed.PassAsync(ct);

        said.ShouldContain(x => x.Kind == SupervisorKinds.ChecksPassed && x.Pr == 6295);
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_let_a_check_fail()
    {
        // A person's control: an agent able to set it could have its own PR read green on any failure at all.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("may_fail")).ShouldBe(["set_check_may_fail"]);
    }
}
