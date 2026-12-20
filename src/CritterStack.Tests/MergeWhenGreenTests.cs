using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Merging;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Supervisor;
using Wolverine;

namespace CritterStack.Tests;

/// <summary>
/// Merge-when-green as a service an agent requests (critterstack#39). critterstack merges only at an agent's request, only a node a person
/// set to merge-on-green, only exactly the head that went green, and never retries: what it cannot get past is a person's. The merge itself
/// is a fake here; nothing in a test runs gh.
/// </summary>
public class MergeWhenGreenTests : IAsyncLifetime
{
    private const string Repo = "JasperFx/wolverine";
    private const string Head = "aaa1111aaa";

    private sealed class FakeMerger : IPullRequestMerger
    {
        public List<(string Repository, int Pr, string Head, string Method)> Merges { get; } = [];
        public MergeAttemptResult Answer { get; set; } = new(true, "merged");

        public Task<MergeAttemptResult> MergeAsync(string repository, int pr, string head, string method, CancellationToken ct)
        {
            Merges.Add((repository, pr, head, method));
            return Task.FromResult(Answer);
        }
    }

    private readonly CheckCountsCache _counts = new();
    private readonly FakeMerger _merger = new();
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("merge-when-green", opts => opts.Services.AddSingleton(_counts));

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private MergeWhenGreenService service() => new(_host.Derivations, _host.Runtime, _merger, NullLogger<MergeWhenGreenService>.Instance);

    private async Task<IReadOnlyList<string>> pass() => await service().PassAsync(await _host.Derivations.DeriveAsync(ct), ct);

    private async Task seed(string merge = "merge-on-green", string? extra = null)
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(Repo, null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("p", $"""
            schema: 1
            plan: p
            nodes:
              - id: up
                kind: issue
                repo: JasperFx/wolverine
                issue: 100
              - id: fix
                kind: issue
                repo: JasperFx/wolverine
                issue: 5069
            {extra ?? ""}
            """, "seed"), ct)).Succeeded.ShouldBeTrue();
        await issue(100, "closed");
        if (merge != "manual-review")
            (await _host.Bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy("p", "fix", merge, "jeremy"), ct)).Succeeded.ShouldBeTrue();
    }

    private Task issue(int number, string state, params ClosingPr[] prs)
        => _host.Recorder.RecordAsync(new GitHubObservation($"{Repo}#{number}", "issue", state, $"issue {number}", [], [], prs, false,
            DateTimeOffset.UtcNow), ct);

    private Task pr(string checks, string? mergeable = "mergeable", string state = "open", bool merged = false, bool draft = false,
        string head = Head, string? review = null, int number = 5070)
        => issue(5069, merged ? "closed" : "open",
            new ClosingPr(number, state, merged, checks, Draft: draft, Mergeable: mergeable, Review: review, HeadSha: head, Base: "main"));

    private Task<MergeRequestResult> request(int? number = null)
        => _host.Bus.InvokeAsync<MergeRequestResult>(new RequestMerge("p", "fix", number, "lead", "s-1"), ct);

    private async Task<MergeRequestView?> view()
        => (await MergeRequestViews.ForAsync("p", "fix", _host.Plans, _host.Reader, ct));

    private async Task<NodeStatusView> fix()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"].Nodes.Single(x => x.Id == "fix");

    [Fact]
    public async Task a_node_no_person_set_to_merge_on_green_is_never_merged_on_request()
    {
        await seed(merge: "manual-review");

        var refused = await request();

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("not set to merge-on-green");
        (await view()).ShouldBeNull();
    }

    [Fact]
    public async Task a_green_mergeable_pr_is_merged_at_exactly_its_green_head_with_the_repositorys_method()
    {
        await seed();
        await pr("success");
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryMergeMethod(Repo, "squash", "agent"), ct)).Succeeded.ShouldBeTrue();

        (await request()).Recorded.ShouldBeTrue();
        (await request()).Recorded.ShouldBeFalse();

        (await pass()).ShouldBe(["p/fix: merged #5070"]);
        _merger.Merges.ShouldBe([(Repo, 5070, Head, "squash")]);
        (await view())!.State.ShouldBe(MergeRequestStates.Merged);

        // Done is done: another pass merges nothing again.
        (await pass()).ShouldBeEmpty();
        _merger.Merges.Count.ShouldBe(1);
    }

    [Fact]
    public async Task a_request_waits_while_ci_runs_and_a_new_push_keeps_it_waiting_for_the_new_head()
    {
        await seed();
        await pr("pending");
        await request();

        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("CI running on aaa1111");

        // Red, then a push: still waiting, now on the new head.
        await pr("failure");
        (await pass()).ShouldBeEmpty();
        (await view())!.Why!.ShouldStartWith("CI failing on aaa1111");

        await pr("pending", head: "bbb2222bbb");
        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("CI running on bbb2222");

        await pr("success", head: "bbb2222bbb");
        await pass();
        _merger.Merges.Single().Head.ShouldBe("bbb2222bbb");
    }

    [Fact]
    public async Task a_draft_a_conflict_an_unknown_mergeability_or_requested_changes_wait()
    {
        await seed();
        await request();

        // GitHub has not said yet; once it has, an unknown answer keeps the last one (KeepingKnownFacts).
        await pr("success", mergeable: null);
        (await pass()).ShouldBeEmpty();
        (await view())!.Why!.ShouldContain("working out whether #5070 can merge");

        await pr("success", draft: true);
        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("#5070 is a draft");

        await pr("success", mergeable: "conflicting");
        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("#5070 conflicts with main");
        await pr("success", mergeable: "mergeable");

        await pr("success", review: "changes_requested");
        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("changes requested on #5070");
        _merger.Merges.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_merge_waits_for_its_dependencies_and_never_goes_ahead_of_an_open_upstream_pr()
    {
        await seed(extra: """
              - id: base
                kind: issue
                repo: JasperFx/wolverine
                issue: 200
            """);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new LinkPlanNodes("p", "fix", "base", "seed"), ct)).Succeeded.ShouldBeTrue();
        await issue(200, "open", new ClosingPr(201, "open", false, "pending", Mergeable: "mergeable", HeadSha: "ccc", Base: "main"));
        await pr("success");
        await request();

        (await pass()).ShouldBeEmpty();
        (await view())!.Why.ShouldBe("waits on base");
        _merger.Merges.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_merge_the_command_refuses_is_handed_to_a_person_and_never_retried()
    {
        await seed();
        await pr("success");
        await request();
        _merger.Answer = new MergeAttemptResult(false, "Pull request is not mergeable: the base branch policy prohibits the merge.");

        (await pass()).Single().ShouldStartWith("p/fix: refused: gh pr merge refused: Pull request is not mergeable");
        var node = await fix();
        node.MergeRequest!.State.ShouldBe(MergeRequestStates.Refused);
        node.Needs.ShouldContain(NodeNeeds.MergeRefused);
        node.Stance.ShouldBe("you");

        (await pass()).ShouldBeEmpty();
        _merger.Merges.Count.ShouldBe(1);

        // Asking again is a new request.
        (await request()).Recorded.ShouldBeTrue();
        (await fix()).Needs.ShouldNotContain(NodeNeeds.MergeRefused);
    }

    [Fact]
    public async Task a_person_taking_the_node_off_merge_on_green_stops_the_request()
    {
        await seed();
        await pr("pending");
        await request();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy("p", "fix", "manual-review", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        (await pass()).Single().ShouldContain("not set to merge-on-green");
        (await view())!.State.ShouldBe(MergeRequestStates.Refused);
        _merger.Merges.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_pr_merged_by_anyone_ends_the_request()
    {
        await seed();
        await pr("pending");
        await request();
        await pr("success", state: "closed", merged: true);

        (await pass()).ShouldBe(["p/fix: merged #5070"]);
        _merger.Merges.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_merge_cut_off_by_a_restart_is_never_run_again()
    {
        await seed();
        await pr("success");
        await request();
        (await _host.Bus.InvokeAsync<MergeRequestResult>(new RecordMergeAttempt("p", "fix", Repo, 5070, Head, "merge"), ct)).Succeeded.ShouldBeTrue();

        (await pass()).Single().ShouldContain("critterstack stopped while merging #5070");
        _merger.Merges.ShouldBeEmpty();
    }

    [Fact]
    public async Task several_open_prs_and_none_named_is_refused_and_naming_one_merges_it()
    {
        await seed();
        await issue(5069, "open",
            new ClosingPr(5070, "open", false, "success", Mergeable: "mergeable", HeadSha: Head, Base: "main"),
            new ClosingPr(5071, "open", false, "success", Mergeable: "mergeable", HeadSha: "ddd4444ddd", Base: "main"));
        await request();

        (await pass()).Single().ShouldContain("2 open PRs");

        await request(5071);
        await pass();
        _merger.Merges.Single().Pr.ShouldBe(5071);
    }

    [Fact]
    public async Task a_withdrawn_request_is_never_merged()
    {
        await seed();
        await pr("pending");
        await request();
        (await _host.Bus.InvokeAsync<MergeRequestResult>(new WithdrawMergeRequest("p", "fix", "jeremy"), ct)).Recorded.ShouldBeTrue();
        await pr("success");

        (await pass()).ShouldBeEmpty();
        (await view())!.State.ShouldBe(MergeRequestStates.Withdrawn);
    }

    [Fact]
    public async Task a_cancelled_check_the_repository_lets_cancel_counts_as_green()
    {
        await seed();
        await pr("failure");
        _counts.Record($"{Repo}#5070", new PullRequestLive(new CheckCounts(0, 9, 1, 10), ["CIRabbitMQ"], "unstable",
            FailedChecks: [new FailedCheck("CIRabbitMQ", "timed_out")]));
        await request();
        (await pass()).ShouldBeEmpty();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetCheckMayCancel(Repo, "CIRabbitMQ", true, "jeremy"), ct)).Succeeded.ShouldBeTrue();
        await pass();
        _merger.Merges.Single().Pr.ShouldBe(5070);
    }

    [Fact]
    public async Task a_pr_whose_only_red_check_may_fail_merges_on_green()
    {
        // Marten's case (critterstack#88): a continue-on-error job that ends red on every PR, a plain failure, not a cancellation.
        await seed();
        await pr("failure");
        _counts.Record($"{Repo}#5070", new PullRequestLive(new CheckCounts(0, 9, 1, 10), ["ready-to-run (runtime-async watch)"], "unstable",
            FailedChecks: [new FailedCheck("ready-to-run (runtime-async watch)", "failure")]));
        await request();
        (await pass()).ShouldBeEmpty();

        // May-cancel does not cover a failure.
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetCheckMayCancel(Repo, "ready-to-run (*)", true, "jeremy"), ct)).Succeeded.ShouldBeTrue();
        (await pass()).ShouldBeEmpty();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetCheckMayFail(Repo, "ready-to-run (*)", true, "jeremy"), ct)).Succeeded.ShouldBeTrue();
        await pass();
        _merger.Merges.Single().Pr.ShouldBe(5070);
    }

    [Fact]
    public async Task the_event_stream_says_a_merge_was_requested_and_merged()
    {
        await seed();
        await pr("pending");
        await _host.Feed.PassAsync(ct);

        await request();
        (await _host.Feed.PassAsync(ct)).ShouldContain(x => x.Kind == SupervisorKinds.MergeRequested && x.Pr == 5070 && x.By == "lead");

        await pr("success");
        await pass();
        var merged = (await _host.Feed.PassAsync(ct)).Single(x => x.Kind == SupervisorKinds.Merged);
        merged.Sha.ShouldBe(Head);
        merged.Nodes.Single().Node.ShouldBe("fix");
    }

    [Fact]
    public async Task the_request_tool_answers_what_the_request_waits_for()
    {
        await seed();
        await pr("pending");

        var answer = JsonDocument.Parse(await MergeTools.RequestMerge(_host.Bus, _host.Plans, _host.Reader, "p", "fix", "lead", cancellationToken: ct)).RootElement;

        answer.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        answer.GetProperty("mergeRequest").GetProperty("state").GetString().ShouldBe("waiting");
        answer.GetProperty("mergeRequest").GetProperty("why").GetString().ShouldBe("CI running on aaa1111");
    }

    [Fact]
    public void merging_runs_gh_with_the_head_that_went_green()
        => GhPullRequestMerger.Arguments(Repo, 5070, Head, "merge")
            .ShouldBe(["pr", "merge", "5070", "--repo", Repo, "--merge", "--match-head-commit", Head]);

    [Fact]
    public async Task a_repository_declares_only_a_merge_method_gh_takes()
    {
        await seed();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryMergeMethod(Repo, "octopus", "agent"), ct))
            .Errors.Single().ShouldContain("not one of merge, squash, rebase");
    }
}
