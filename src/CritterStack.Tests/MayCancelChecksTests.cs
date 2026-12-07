using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Supervisor;
using Wolverine;

namespace CritterStack.Tests;

/// <summary>
/// Checks a repository lets end cancelled or timed out without blocking a merge (critterstack#44): a job cancelled at its workflow's
/// time cap on a suite the change does not touch. With every failed check one of them, the PR's CI reads passed, so the card,
/// merge-on-green and checks-passed on the event stream mean what the repository means. A person's word, like a stand-in.
/// </summary>
public class MayCancelChecksTests : IAsyncLifetime
{
    private const string Repo = "JasperFx/wolverine";

    private CritterStackHost _host = null!;

    // The sweep's memory, as Program.cs registers it: the observation reader hands it to every read.
    private readonly CheckCountsCache _counts = new();

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("may-cancel", opts => opts.Services.AddSingleton(_counts));

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private CheckCountsCache counts => _counts;

    // ------------------------------------------------------------------- the rule, pure

    [Theory]
    [InlineData("CIRabbitMQ", "CIRabbitMQ", true)]
    [InlineData("cirabbitmq", "CIRabbitMQ", true)]
    [InlineData("CIRabbitMQ", "CIRabbitMQLeader", false)]
    [InlineData("test (*)", "test (net10.0)", true)]
    [InlineData("CI*", "CIKafka", true)]
    [InlineData("*Leader", "CIAzureServiceBusLeader", true)]
    [InlineData("CI*Bus*", "CIAzureServiceBusLeader", true)]
    [InlineData("CI*Bus*", "CIKafka", false)]
    public void a_pattern_matches_a_check_by_name_with_a_wildcard(string pattern, string name, bool matches)
        => MayCancelChecks.Matches(pattern, name).ShouldBe(matches);

    [Fact]
    public void a_check_that_failed_never_passes_because_it_may_be_cancelled()
    {
        var (checks, tolerated) = MayCancelChecks.Effective("failure", [new FailedCheck("CIRabbitMQ", "failure")], new CheckCounts(0, 5, 1, 6), ["CIRabbitMQ"]);

        checks.ShouldBe("failure");
        tolerated.ShouldBeEmpty();
    }

    [Fact]
    public void every_failed_check_cancelled_or_timed_out_on_the_list_reads_passed()
    {
        MayCancelChecks.Effective("failure", [new FailedCheck("CIRabbitMQ", "cancelled"), new FailedCheck("CIKafka", "timed_out")],
            new CheckCounts(0, 5, 2, 7), ["CIRabbitMQ", "CIKafka"]).Checks.ShouldBe("success");

        // Something still running: not passed yet.
        MayCancelChecks.Effective("failure", [new FailedCheck("CIRabbitMQ", "cancelled")], new CheckCounts(2, 5, 1, 8), ["CIRabbitMQ"])
            .Checks.ShouldBe("pending");
    }

    [Fact]
    public void one_failed_check_off_the_list_keeps_the_failure()
    {
        var (checks, tolerated) = MayCancelChecks.Effective("failure",
            [new FailedCheck("CIRabbitMQ", "cancelled"), new FailedCheck("CIKafka", "cancelled")], new CheckCounts(0, 5, 2, 7), ["CIRabbitMQ"]);

        checks.ShouldBe("failure");
        tolerated.Single().Name.ShouldBe("CIRabbitMQ");
    }

    [Fact]
    public void failed_checks_not_yet_read_leave_githubs_word()
        => MayCancelChecks.Effective("failure", null, null, ["CIRabbitMQ"]).Checks.ShouldBe("failure");

    // ------------------------------------------------------------------- the person's word, and what reads it

    private async Task seed()
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(Repo, null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("p", """
            schema: 1
            plan: p
            nodes:
              - id: fix
                kind: issue
                repo: JasperFx/wolverine
                issue: 5069
            """, "seed"), ct)).Succeeded.ShouldBeTrue();

        await _host.Recorder.RecordAsync(new GitHubObservation($"{Repo}#5069", "issue", "open", "the fix", [], [],
            [new ClosingPr(5070, "open", false, "failure", Mergeable: "mergeable", HeadSha: "aaa1111aaa")], false, DateTimeOffset.UtcNow), ct);
        counts.Record($"{Repo}#5070", new PullRequestLive(new CheckCounts(0, 9, 1, 10), ["CIRabbitMQ"], "unstable",
            FailedChecks: [new FailedCheck("CIRabbitMQ", "cancelled")]));
    }

    private async Task<NodeStatusView> fix()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"].Nodes.Single();

    private Task<RepositoryCommandResult> mayCancel(string check, bool mayCancel = true)
        => _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetCheckMayCancel(Repo, check, mayCancel, "jeremy"), ct);

    [Fact]
    public async Task a_cancelled_check_the_repository_lets_cancel_no_longer_fails_the_pr()
    {
        await seed();

        var before = (await fix()).Prs!.Single();
        before.CiFailing.ShouldBeTrue();
        before.MayCancel.ShouldBeNull();

        (await mayCancel("CIRabbitMQ")).EventsAppended.ShouldBe(1);
        (await mayCancel("CIRabbitMQ")).EventsAppended.ShouldBe(0);

        var node = await fix();
        var pr = node.Prs!.Single();
        pr.Checks.ShouldBe("success");
        pr.ObservedChecks.ShouldBe("failure");
        pr.MayCancel!.Single().ShouldBe(new FailedCheck("CIRabbitMQ", "cancelled"));
        pr.CiFailing.ShouldBeFalse();
        pr.ReadyForReview.ShouldBeTrue();
        node.Checks.ShouldBe("success");
        node.StanceWhy.ShouldNotBe("CI failing");

        // Taken back, the cancellation blocks again.
        (await mayCancel("CIRabbitMQ", false)).EventsAppended.ShouldBe(1);
        (await fix()).Prs!.Single().CiFailing.ShouldBeTrue();
    }

    [Fact]
    public async Task the_repository_carries_its_checks_that_may_cancel()
    {
        await seed();
        (await mayCancel("test (*)")).Succeeded.ShouldBeTrue();

        var repository = (await _host.Repositories.LoadAsync(ct)).Find(Repo)!;
        repository.MayCancelChecks.ShouldBe(["test (*)"]);
        RepositoryView.From(repository).MayCancelChecks.ShouldBe(["test (*)"]);
    }

    [Fact]
    public async Task naming_no_check_or_every_check_is_refused()
    {
        await seed();

        (await mayCancel("  ")).Errors.Single().ShouldContain("name the check");
        (await mayCancel("*")).Errors.Single().ShouldContain("every check");
    }

    [Fact]
    public async Task checks_passed_on_the_event_stream_means_what_the_repository_means()
    {
        await seed();
        await _host.Feed.PassAsync(ct);

        (await mayCancel("CIRabbitMQ")).EventsAppended.ShouldBe(1);
        var said = await _host.Feed.PassAsync(ct);

        said.ShouldContain(x => x.Kind == SupervisorKinds.ChecksPassed && x.Pr == 5070);
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_let_a_check_cancel()
    {
        // A person's control: an agent able to set it could have its own PR read green on a suite that never finished.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("cancel")).ShouldBe(["set_check_may_cancel"]);
    }
}
