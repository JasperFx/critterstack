using Shouldly;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#102: the resident plan runner's decisions (pure) and the registry that carries a person's
/// commands to it. The wire end to end is in PlanRunnerHttpSpecs.
/// </summary>
public class PlanRunnerTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private static PlanRunnerCommand command(string kind, string? node = null) => new(Guid.NewGuid(), kind, node, "jeremy", Noon);

    // ------------------------------------------------------------------- what a command does

    [Fact]
    public void a_paused_runner_starts_on_a_persons_start_and_says_who()
    {
        var decision = ResidentControl.Apply(new ResidentState(Paused: true), command("start"), []);

        decision.State.Paused.ShouldBeFalse();
        decision.Ack.Accepted.ShouldBeTrue();
        decision.Ack.Reason.ShouldBe("started by jeremy");
    }

    [Fact]
    public void a_paused_runner_resumes_and_says_so_in_words()
    {
        ResidentControl.Apply(new ResidentState(true), command("resume"), []).Ack.Reason.ShouldBe("resumed by jeremy");
    }

    [Fact]
    public void a_pause_stops_new_claims_and_says_agents_out_there_finish()
    {
        var decision = ResidentControl.Apply(new ResidentState(false), command("pause"), []);

        decision.State.Paused.ShouldBeTrue();
        decision.Ack.Reason!.ShouldContain("agents out there finish");
    }

    [Fact]
    public void resume_and_start_are_harmless_on_a_running_runner()
    {
        var decision = ResidentControl.Apply(new ResidentState(false), command("resume"), []);

        decision.State.Paused.ShouldBeFalse();
        decision.Ack.Accepted.ShouldBeTrue();
        decision.Ack.Reason.ShouldBe("already running");
    }

    [Fact]
    public void restarting_a_node_of_the_plan_names_it_for_the_loop_and_leaves_the_pause_alone()
    {
        var decision = ResidentControl.Apply(new ResidentState(true), command("restart-node", "core-mode"), ["core-mode", "ship"]);

        decision.RestartNode.ShouldBe("core-mode");
        decision.State.Paused.ShouldBeTrue();
    }

    [Fact]
    public void restarting_a_node_the_plan_does_not_have_is_refused()
    {
        var decision = ResidentControl.Apply(new ResidentState(false), command("restart-node", "nope"), ["core-mode"]);

        decision.RestartNode.ShouldBeNull();
        decision.Ack.Accepted.ShouldBeFalse();
    }

    // ------------------------------------------------------------------- callouts

    private static readonly RunnerConfig Here = new(2, 2, "JasperFx/wolverine", "stoat-runner");

    private static RunnerNode issue(string id, bool ready = true, bool approved = false, int openPrs = 0, string status = "open")
        => new(id, "issue", status, ready, null, Repo: "JasperFx/wolverine", Approved: approved, OpenPrs: openPrs, Ref: $"JasperFx/wolverine#{id.Length}");

    [Fact]
    public void a_ready_issue_without_a_go_ahead_is_a_callout_and_leaves_the_list_once_approved()
    {
        RunnerCallouts.For([issue("design")], Here, [], new Dictionary<string, string>(), null, Noon)
            .Single().Kind.ShouldBe("go-ahead");

        RunnerCallouts.For([issue("design", approved: true)], Here, [], new Dictionary<string, string>(), null, Noon)
            .ShouldBeEmpty();
    }

    [Fact]
    public void an_issue_with_its_pr_open_is_a_review_callout_until_it_is_done()
    {
        RunnerCallouts.For([issue("fix", approved: true, openPrs: 1)], Here, [], new Dictionary<string, string>(), null, Noon)
            .Single().Kind.ShouldBe("review");

        RunnerCallouts.For([issue("fix", approved: true, openPrs: 1, status: "done")], Here, [], new Dictionary<string, string>(), null, Noon)
            .ShouldBeEmpty();
    }

    [Fact]
    public void a_merge_on_green_pr_is_not_a_review_callout_but_a_held_merge_is_said()
    {
        var auto = issue("fix", approved: true, openPrs: 1, status: "pr-open") with { Merge = MergeOnGreen.Policy };

        RunnerCallouts.For([auto], Here, [], new Dictionary<string, string>(), null, Noon).ShouldBeEmpty();

        var held = RunnerCallouts.For([auto], Here, [], new Dictionary<string, string>(), null, Noon,
            new Dictionary<string, string> { ["fix"] = "its CI is failing" }).Single();
        held.Kind.ShouldBe("merge");
        held.Node.ShouldBe("fix");
    }

    // ------------------------------------------------------------------- merge-on-green

    private static RunnerNode autoIssue(string? checks, params int[] openPrs)
        => new("fix", "issue", "pr-open", false, null, Repo: "JasperFx/wolverine", Ref: "JasperFx/wolverine#7",
            Merge: MergeOnGreen.Policy, Checks: checks, OpenPrNumbers: openPrs, OpenPrs: openPrs.Length);

    [Fact]
    public void a_merge_on_green_issue_merges_its_one_open_pr_when_ci_is_green()
    {
        var step = MergeOnGreen.Decide(autoIssue("success", 12))!;
        step.Action.ShouldBe(MergeAction.Merge);
        step.PullRequest.ShouldBe("JasperFx/wolverine#12");
    }

    [Fact]
    public void a_merge_on_green_pr_is_never_merged_while_one_of_its_nodes_dependencies_is_not_done()
    {
        // nov-5-releases: pc-933 was linked under pc-release-pr after polecat#932 was open, and #932 merged anyway.
        var step = MergeOnGreen.Decide(autoIssue("success", 12) with { Unmet = ["pc-933", "other-plan/docs-lint"] })!;
        step.Action.ShouldBe(MergeAction.Hold);
        step.PullRequest.ShouldBe("JasperFx/wolverine#12");
        step.Why.ShouldContain("pc-933, other-plan/docs-lint");

        // CI off merges a card as it stands, but never past an unmet dependency.
        MergeOnGreen.Decide(autoIssue(null, 12) with { Unmet = ["pc-933"], CiOff = new Stoat.Coordination.Repositories.CiOffView("release week", "jeremy", Noon) })!
            .Action.ShouldBe(MergeAction.Hold);
        MergeOnGreen.Decide(autoIssue("success", 12) with { Unmet = [] })!.Action.ShouldBe(MergeAction.Merge);
    }

    // stoat#226: a consume node rides the runner's pin-bump PR, and its merge policy is that PR's.
    private static RunnerNode bumpRider(string id, string? merge, string checks = "success", int number = 40)
        => new(id, "consume", "waiting", true, null, Repo: "JasperFx/wolverine", Merge: merge, Checks: checks,
            Prs: [new Stoat.Coordination.GitHub.PullRequestView(number, $"https://github.com/JasperFx/wolverine/pull/{number}", "open", checks, null, [], null, "mergeable", "clean", "abc1234", null, "main")]);

    [Fact]
    public void a_merge_on_green_consume_merges_its_bump_pr_only_through_merge_on_green()
    {
        // Merge-on-green merges a green bump PR, through the first node riding it only.
        RunnerNode[] green = [bumpRider("wv-take-weasel", MergeOnGreen.Policy), bumpRider("wv-take-marten", MergeOnGreen.Policy)];
        var step = MergeOnGreen.Decide(green[0], green)!;
        step.Action.ShouldBe(MergeAction.Merge);
        step.PullRequest.ShouldBe("JasperFx/wolverine#40");
        MergeOnGreen.Decide(green[1], green).ShouldBeNull();

        // Manual review on any node riding it is a person's merge, for every one of them.
        RunnerNode[] mixed = [bumpRider("wv-take-weasel", MergeOnGreen.Policy), bumpRider("wv-take-marten", "manual-review")];
        var held = MergeOnGreen.Decide(mixed[0], mixed)!;
        held.Action.ShouldBe(MergeAction.Hold);
        held.Why.ShouldContain("'wv-take-marten'");
        MergeOnGreen.Decide(mixed[1], mixed).ShouldBeNull();

        // A consume with no pin-bump PR has nothing to merge, and red CI holds as for any PR.
        MergeOnGreen.Decide(bumpRider("wv-take-weasel", MergeOnGreen.Policy) with { Prs = null }).ShouldBeNull();
        MergeOnGreen.Decide(bumpRider("wv-take-weasel", MergeOnGreen.Policy, "failure"))!.Action.ShouldBe(MergeAction.Hold);
    }

    [Fact]
    public void running_ci_waits_and_failing_or_missing_ci_holds_for_a_person()
    {
        MergeOnGreen.Decide(autoIssue("pending", 12))!.Action.ShouldBe(MergeAction.Wait);
        MergeOnGreen.Decide(autoIssue("failure", 12))!.Action.ShouldBe(MergeAction.Hold);
        // No CI is no green: merging on nothing would be merging unreviewed and untested.
        MergeOnGreen.Decide(autoIssue(null, 12))!.Why.ShouldContain("reports no CI");
    }

    [Fact]
    public void two_open_prs_for_one_issue_are_never_picked_between()
    {
        var step = MergeOnGreen.Decide(autoIssue("success", 12, 13))!;
        step.Action.ShouldBe(MergeAction.Hold);
        step.PullRequest.ShouldBeNull();
    }

    [Fact]
    public void manual_review_is_never_the_runners_to_merge()
    {
        MergeOnGreen.Decide(autoIssue("success", 12) with { Merge = "manual-review" }).ShouldBeNull();
        MergeOnGreen.Decide(autoIssue("success", 12) with { Merge = null }).ShouldBeNull();
    }

    [Fact]
    public void a_merge_on_green_pr_node_merges_itself_and_a_closed_one_is_left_alone()
    {
        var pr = new RunnerNode("bump", "pr", "open", false, null, Repo: "JasperFx/wolverine", Ref: "JasperFx/wolverine#40",
            Merge: MergeOnGreen.Policy, Checks: "success");
        MergeOnGreen.Decide(pr)!.PullRequest.ShouldBe("JasperFx/wolverine#40");
        MergeOnGreen.Decide(pr with { Status = "merged" }).ShouldBeNull();
    }

    [Fact]
    public void an_issue_in_another_repository_is_not_this_runners_to_call_out()
    {
        var elsewhere = new RunnerNode("theirs", "issue", "open", true, null, Repo: "JasperFx/marten");

        RunnerCallouts.For([elsewhere], Here, [], new Dictionary<string, string>(), null, Noon).ShouldBeEmpty();
    }

    [Fact]
    public void give_ups_unmergeable_nodes_and_a_limit_are_each_said()
    {
        var callouts = RunnerCallouts.For([], Here,
            [new GiveUp("core-mode", 2, "failed")],
            new Dictionary<string, string> { ["marten"] = "done, but did not land on 'gh-5016': conflicts in Outbox.cs" },
            "the loop has run 60 minute(s), its --max-minutes limit", Noon);

        callouts.Select(x => (x.Kind, x.Node)).ShouldBe([("give-up", "core-mode"), ("unmergeable", "marten"), ("limit", (string?)null)]);
        callouts[1].Detail.ShouldContain("conflicts in Outbox.cs");
    }

    // ------------------------------------------------------------------- stoat#113: the way back into the agent

    private static readonly AgentResume Agent = new("0d7c6a3e-5b0f-4a6e-9f1e-2b8a7c9d4e11", "/code/wolverine-core-mode",
        "cd /code/wolverine-core-mode && claude --resume 0d7c6a3e-5b0f-4a6e-9f1e-2b8a7c9d4e11");

    [Fact]
    public void every_callout_about_a_node_an_agent_ran_carries_how_to_resume_it()
    {
        var agents = new Dictionary<string, AgentResume>
        {
            ["core-mode"] = Agent, ["marten"] = Agent with { Worktree = "/code/wolverine-marten" },
            ["fix"] = Agent with { Worktree = "/code/wolverine-fix" }, ["auto"] = Agent with { Worktree = "/code/wolverine-auto" },
        };

        var callouts = RunnerCallouts.For([issue("fix", approved: true, openPrs: 1)], Here,
            [new GiveUp("core-mode", 2, "failed")],
            new Dictionary<string, string> { ["marten"] = "conflicts in Outbox.cs" }, null, Noon,
            new Dictionary<string, string> { ["auto"] = "its CI is failing" }, agents);

        callouts.Select(x => (x.Kind, x.Resume?.Worktree)).ShouldBe([
            ("review", "/code/wolverine-fix"), ("give-up", "/code/wolverine-core-mode"),
            ("unmergeable", "/code/wolverine-marten"), ("merge", "/code/wolverine-auto")]);
        callouts.Single(x => x.Kind == "give-up").Resume!.Session.ShouldBe(Agent.Session);
    }

    [Fact]
    public void a_callout_for_a_node_whose_agent_never_ran_never_offers_a_resume()
    {
        // A go-ahead is about an agent that may not start yet and a limit about no node at all. Even with
        // an earlier agent on record for the node, a resume there would open a context the callout is not about.
        var agents = new Dictionary<string, AgentResume> { ["design"] = Agent };

        var callouts = RunnerCallouts.For([issue("design")], Here, [], new Dictionary<string, string>(),
            "the loop has run 60 minute(s), its --max-minutes limit", Noon, null, agents);

        callouts.Select(x => x.Kind).ShouldBe(["go-ahead", "limit"]);
        callouts.ShouldAllBe(x => x.Resume == null);
    }

    [Fact]
    public void a_question_an_agent_left_is_a_callout_with_its_words_and_the_way_back_into_it()
    {
        var callouts = RunnerCallouts.For([], Here, [], new Dictionary<string, string>(), null, Noon, null,
            new Dictionary<string, AgentResume> { ["pass-safety"] = Agent },
            new Dictionary<string, AgentQuestion> { ["pass-safety"] = new("Question for a person: 5 or 15 minutes?", true) });

        var question = callouts.ShouldHaveSingleItem();
        question.Kind.ShouldBe("question");
        question.Node.ShouldBe("pass-safety");
        question.Detail.ShouldBe("Question for a person: 5 or 15 minutes?");
        question.Asked.ShouldBeTrue();
        question.Resume.ShouldBe(Agent);
    }

    [Fact]
    public void a_person_dismissing_a_question_lets_the_node_go_and_says_who()
    {
        var decision = ResidentControl.Apply(new ResidentState(false), command("dismiss-question", "pass-safety"), ["pass-safety"]);

        decision.DismissQuestion.ShouldBe("pass-safety");
        decision.Ack.Reason.ShouldBe("jeremy dismissed the question on 'pass-safety'");
        ResidentControl.Apply(new ResidentState(false), command("dismiss-question", "nothing"), ["pass-safety"]).Ack.Accepted.ShouldBeFalse();
    }

    [Fact]
    public void a_node_this_runner_launched_no_agent_on_offers_no_resume()
    {
        RunnerCallouts.For([], Here, [new GiveUp("core-mode", 1, "failed")], new Dictionary<string, string>(), null, Noon,
                null, new Dictionary<string, AgentResume>())
            .Single().Resume.ShouldBeNull();
    }

    // ------------------------------------------------------------------- the registry

    private static PlanRunnerRegistration registration(string id = "outbox-1", bool paused = false)
        => new(id, "outbox", "/code/wolverine", "JasperFx/wolverine", "box", 4242, paused);

    private static async Task<PlanRunnerCommand?> next(IAsyncEnumerator<PlanRunnerCommand?> stream)
    {
        (await stream.MoveNextAsync()).ShouldBeTrue();
        return stream.Current;
    }

    [Fact]
    public async Task a_queued_command_reaches_the_runner_and_its_acknowledgement_shows_on_the_list()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var id = registry.Enqueue("outbox-1", "pause", null, "jeremy")!.Value;

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream))!.CommandId.ShouldBe(id);

        registry.Acknowledge("outbox-1", new PlanRunnerAck(id, true, "paused by jeremy")).ShouldBeTrue();
        var view = registry.Find("outbox-1")!;
        view.Commands.Single().State.ShouldBe("accepted");
        view.Connected.ShouldBeTrue();
    }

    [Fact]
    public async Task a_command_nobody_acknowledged_goes_again_to_a_replacement_stream()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var id = registry.Enqueue("outbox-1", "start", null, "jeremy")!.Value;

        await using (var first = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator())
        {
            (await next(first))!.CommandId.ShouldBe(id);
        }

        // The process died before acknowledging: its replacement hears the command again.
        await using var second = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(second))!.CommandId.ShouldBe(id);
    }

    [Fact]
    public async Task a_reconnecting_stream_resumes_after_the_last_event_it_had()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var first = registry.Enqueue("outbox-1", "pause", null, "jeremy")!.Value;
        var second = registry.Enqueue("outbox-1", "resume", null, "jeremy")!.Value;

        await using var stream = registry.Stream("outbox-1", first, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream))!.CommandId.ShouldBe(second);
    }

    [Fact]
    public async Task an_idle_stream_sends_a_keep_alive()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromMilliseconds(50), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream)).ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#112: runners that are gone

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PlanRunnerStatus runningNode(string node, params PlanRunnerCallout[] callouts)
        => new("running", [node], callouts);

    /// <summary>Open the runner's stream and close it again: a runner that was connected and is not now.</summary>
    private static async Task connectAndDrop(PlanRunnerRegistry registry, string runnerId)
    {
        await using var stream = registry.Stream(runnerId, null, TimeSpan.FromMilliseconds(20), CancellationToken.None).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task a_crashed_runner_never_reads_as_running_a_node()
    {
        // 05:38 on 2026-10-15: EMFILE killed the runner mid-oracle-outbox, and the list still said so hours later.
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("oracle-outbox"));
        await connectAndDrop(registry, "outbox-1");

        var view = registry.Find("outbox-1")!;
        view.Connected.ShouldBeFalse();
        view.State.ShouldBe("gone");
        view.Running.ShouldBeEmpty();
        view.Callouts.ShouldBeEmpty();
        view.Detail!.ShouldContain("was running oracle-outbox");
    }

    [Fact]
    public async Task a_replaced_runners_callouts_never_reach_the_plan_page()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration("outbox-1"));
        registry.Report("outbox-1", new PlanRunnerStatus("waiting", [],
            [new PlanRunnerCallout("give-up", "multi-tenant-outbox", "given up after 1 attempt(s)", Noon)]));
        await connectAndDrop(registry, "outbox-1");

        // The same plan, box and checkout starts a new runner: the old one is superseded, not a second runner.
        registry.Register(registration("outbox-2"));

        registry.All().Select(x => x.RunnerId).ShouldBe(["outbox-2"]);
    }

    [Fact]
    public async Task a_connected_runner_is_never_retired_by_another_registration()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration("outbox-1"));
        using var cancel = new CancellationTokenSource();
        var stream = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), cancel.Token).GetAsyncEnumerator();
        var waiting = stream.MoveNextAsync();

        // An open stream outranks the probe and any newer registration: it IS a live runner. The newcomer on its
        // checkout is the one turned away (stoat#198), and it is told which runner it met.
        registry.Register(registration("outbox-2"))!.RunnerId.ShouldBe("outbox-1");

        registry.All().Select(x => x.RunnerId).ShouldBe(["outbox-1"]);
        registry.Find("outbox-1")!.State.ShouldBe("running");

        await cancel.CancelAsync();
        (await waiting).ShouldBeFalse();
        await stream.DisposeAsync();
    }

    [Fact]
    public async Task a_dropped_stream_is_not_called_gone_while_it_may_still_reconnect()
    {
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("core-mode"));
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace - TimeSpan.FromSeconds(1);

        var view = registry.Find("outbox-1")!;
        view.State.ShouldBe("running");
        view.Running.ShouldBe(["core-mode"]);
        registry.Unreachable("outbox-1").ShouldBeNull();
    }

    [Fact]
    public async Task a_runner_disconnected_past_the_grace_is_disconnected_not_running()
    {
        // Another box's runner: the probe cannot see it, so only time can say it went quiet.
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("core-mode"));
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace + TimeSpan.FromSeconds(1);

        var view = registry.Find("outbox-1")!;
        view.State.ShouldBe("disconnected");
        view.Running.ShouldBeEmpty();
        view.Detail!.ShouldContain("was running core-mode");
    }

    [Fact]
    public async Task a_runner_quiet_past_the_retirement_age_is_dropped()
    {
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.RetireAfter + TimeSpan.FromMinutes(1);

        registry.All().ShouldBeEmpty();
        registry.Exists("outbox-1").ShouldBeFalse();
    }

    [Fact]
    public async Task a_command_to_a_runner_that_is_gone_is_refused_not_left_pending_forever()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration());
        await connectAndDrop(registry, "outbox-1");

        registry.Unreachable("outbox-1")!.ShouldContain("gone");
    }

    [Fact]
    public void a_runner_that_registered_and_has_not_connected_yet_still_takes_a_command()
    {
        // Registration comes a moment before the stream: that gap is not a disconnection.
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration());

        registry.Unreachable("outbox-1").ShouldBeNull();
    }

    [Theory]
    [InlineData("box", false, true)]
    [InlineData("BOX", false, true)]
    [InlineData("box", true, false)]
    [InlineData("other-box", false, false)]
    public void only_a_runner_on_this_machine_whose_process_is_gone_is_called_gone(string host, bool alive, bool expected)
    {
        var runner = registration() with { Host = host, ProcessStartedAt = Noon };

        PlanRunnerLiveness.IsGone(runner, "box", (_, _) => alive).ShouldBe(expected);
    }

    [Fact]
    public void a_runner_registering_again_keeps_its_commands_and_a_status_from_a_stranger_is_refused()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        registry.Enqueue("outbox-1", "pause", null, "jeremy");

        registry.Register(registration());

        registry.Find("outbox-1")!.Commands.Count.ShouldBe(1);
        registry.Report("nobody", new PlanRunnerStatus("running", [], [])).ShouldBeFalse();
        registry.Enqueue("nobody", "pause", null, "jeremy").ShouldBeNull();
    }
}
