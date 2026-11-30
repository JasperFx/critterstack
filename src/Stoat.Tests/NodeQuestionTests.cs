using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#230: the words an agent's attempt ended on are kept on the plan, not in the runner. Seen on nov-5-releases: question callouts
/// and agent sessions were runner memory, so a Stoat redeploy or Docker going down lost them, and only a person could resume an agent.
/// </summary>
public class NodeQuestionTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("node-questions");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("train", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: train
        nodes:
          - id: fisher-519
            kind: test-run-gate
          - id: fisher-publish
            kind: test-run-gate
            depends_on: [fisher-519]
        """;

    private const string Asked = "Question for a person: (a) keep the old overload, (b) drop it, or (c) obsolete it for one release?";

    private async Task<string> raise(string text = Asked, bool asked = true, string needs = QuestionNeeds.Person)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new RaiseNodeQuestion("train", "fisher-519", id, text, asked, "stoat-runner",
            "session-1", "/code/fisher-fisher-519", Environment.MachineName, "cd /code/fisher-fisher-519 && claude --resume session-1", needs), ct))
            .Succeeded.ShouldBeTrue();
        return id;
    }

    private async Task<NodeStatusView> node(string id = "fisher-519")
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("train")!, await _host.Reader.LoadAsync(ct)).Nodes.Single(x => x.Id == id);

    [Fact]
    public async Task a_question_an_agent_ended_on_is_never_lost_when_its_runner_restarts()
    {
        await raise();

        // No runner is registered at all: everything below is read from the store.
        var gate = await node();
        gate.Question.ShouldNotBeNull().Text.ShouldBe(Asked);
        gate.QuestionSource.ShouldBe("runner");
        gate.QuestionAsked.ShouldBe(true);
        gate.QuestionRoute.ShouldBe(QuestionRoutes.Person);
        gate.Needs.ShouldContain(NodeNeeds.Question);
        gate.AgentQuestion.ShouldNotBeNull().Resume.ShouldBe("cd /code/fisher-fisher-519 && claude --resume session-1");

        var routed = QuestionRouting.Open(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct), DateTimeOffset.UtcNow);
        routed.ShouldHaveSingleItem().Node.ShouldBe("fisher-519");
    }

    [Fact]
    public async Task a_node_holding_an_unanswered_question_is_never_relaunched()
    {
        await raise();

        (await node()).Ready.ShouldBeFalse();

        // And the runner, reading the node as the status serves it, skips it for the question, never for a lack of attempts.
        var held = new RunnerNode("fisher-519", "test-run-gate", "waiting", true, null, AgentQuestion: (await node()).AgentQuestion);
        var decision = ChapterRun.Decide([held], new HashSet<string>(), new Dictionary<string, int> { ["fisher-519"] = 1 }, new HashSet<string>(),
            new RunnerConfig(2, 3));
        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().ShouldBe(new SkippedNode("fisher-519", ChapterRun.AwaitingAnswer));
    }

    [Fact]
    public async Task an_attempt_that_ended_on_a_persons_question_is_never_counted_as_failed()
    {
        // stoat#264: #5472 spent its budget on a question that timed out twice, and 43 nodes waited on it.
        RunnerNode asRunnerSees(NodeStatusView view)
            => new(view.Id, view.Kind, view.Status, view.Ready, null, AgentQuestion: view.AgentQuestion, QuestionRoute: view.QuestionRoute,
                QuestionSource: view.QuestionSource);

        // Before the agent asked anything, an attempt that did not finish the node is a failure.
        QuestionAttempts.Judge(asRunnerSees(await node())).ShouldBe(AttemptOutcome.Failed);

        // Kept on the plan for a person (an agent's "Question for a person:", or its open ask_person question carried as it exited).
        await raise();
        var held = await node();
        (held.QuestionSource, held.QuestionRoute).ShouldBe(("runner", QuestionRoutes.Person));
        QuestionAttempts.Judge(asRunnerSees(held)).ShouldBe(AttemptOutcome.AwaitingPerson);

        // Just raised and not yet on the status the runner read, or held only in its memory: the route it was raised with says.
        QuestionAttempts.Judge(asRunnerSees(await node("fisher-publish")), QuestionRoutes.Person).ShouldBe(AttemptOutcome.AwaitingPerson);

        // Closing words are not a question, and one waiting on the plan's live lead is answered while the agent waits.
        await raise("I stopped: the fixture would not start.", asked: false);
        QuestionAttempts.Judge(asRunnerSees(await node())).ShouldBe(AttemptOutcome.Failed);
        QuestionAttempts.Judge(asRunnerSees(held) with { QuestionRoute = QuestionRoutes.Lead }).ShouldBe(AttemptOutcome.Failed);

        // The node's own evidence still comes first.
        QuestionAttempts.Judge(asRunnerSees(held) with { Status = "done" }).ShouldBe(AttemptOutcome.Succeeded);
    }

    [Fact]
    public async Task an_answer_frees_the_node_and_waits_on_the_plan_until_a_runner_delivers_it()
    {
        var id = await raise();

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion("train", "fisher-519", id, "(c), obsolete it", "jeremy"), ct))
            .Succeeded.ShouldBeTrue();

        var answered = await node();
        answered.Ready.ShouldBeTrue();
        answered.Question.ShouldBeNull();
        answered.AgentQuestion.ShouldNotBeNull().AwaitingDelivery.ShouldBeTrue();
        answered.AgentQuestion.Answer.ShouldBe("(c), obsolete it");

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new DeliverNodeAnswer("train", "fisher-519", id, "resumed", "stoat-runner"), ct))
            .EventsAppended.ShouldBe(1);
        (await node()).AgentQuestion.ShouldBeNull();
    }

    [Fact]
    public async Task a_question_marked_for_a_person_is_never_answered_by_the_lead()
    {
        var id = await raise(needs: QuestionNeeds.Person);

        var refused = await _host.Bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion("train", "fisher-519", id, "(b)", "lead", ByLead: true), ct);

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("marked for a person");
        (await node()).Question.ShouldNotBeNull();
    }

    [Fact]
    public async Task a_dismissed_question_frees_the_node()
    {
        await raise();

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new DismissNodeQuestion("train", "fisher-519", null, "jeremy"), ct)).EventsAppended.ShouldBe(1);

        var gate = await node();
        gate.Ready.ShouldBeTrue();
        gate.Question.ShouldBeNull();
        gate.AgentQuestion.ShouldBeNull();
    }

    [Fact]
    public async Task closing_words_never_hold_a_node_and_a_newer_attempt_retires_them()
    {
        await raise("I could not get the Docker container to start.", asked: false);

        var shown = await node();
        shown.Ready.ShouldBeTrue();
        shown.Question.ShouldNotBeNull();
        shown.QuestionAsked.ShouldBe(false);

        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("train", "fisher-519"), "train", "fisher-519", "stoat-runner",
            NodeClaim.DefaultLease), ct)).Succeeded.ShouldBeTrue();

        (await node()).Question.ShouldBeNull();
    }

    [Fact]
    public async Task a_question_parked_on_the_claim_comes_before_a_kept_one()
    {
        await raise();
        var key = NodeClaim.KeyFor("train", "fisher-519");
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "train", "fisher-519", "worker", NodeClaim.DefaultLease), ct);
        await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(key, "worker", "Which port?", Needs: QuestionNeeds.Person), ct);

        var gate = await node();
        gate.Question.ShouldNotBeNull().Text.ShouldBe("Which port?");
        gate.QuestionSource.ShouldBe("claim");
    }

    [Fact]
    public async Task the_resume_line_survives_in_the_conversation_without_a_runner()
    {
        await raise();
        var registered = (await _host.Plans.LoadAsync(ct)).Find("train")!;

        var view = NodeConversation.Build("train", registered.Document!.FindNode("fisher-519")!, await node(), [], [], runner: null);

        view.Waiting.ShouldNotBeNull().Source.ShouldBe("runner");
        view.Waiting.Asked.ShouldBeTrue();
        view.Context.Resume.ShouldBe("cd /code/fisher-fisher-519 && claude --resume session-1");
    }

    // ------------------------------------------------------------------- delivery, pure

    private static NodeQuestion answered(string? host = "box", string? session = "s1", string? worktree = "/code/x")
        => new NodeQuestion("q1", "n", "Which?", true, "stoat-runner", session, worktree, host, null, QuestionNeeds.Person, DateTimeOffset.UtcNow)
            { Answer = "this one", AnsweredBy = "jeremy" };

    [Fact]
    public void an_answer_resumes_the_agents_own_session_on_its_own_machine()
        => NodeQuestions.Delivery(answered(), "box", canResume: true, _ => true).ShouldBe(AnswerDelivery.Resume);

    [Fact]
    public void an_answer_whose_session_cannot_be_resumed_here_rides_the_next_attempts_prompt()
    {
        NodeQuestions.Delivery(answered(host: "other-box"), "box", canResume: true, _ => true).ShouldBe(AnswerDelivery.Prompt);
        NodeQuestions.Delivery(answered(), "box", canResume: false, _ => true).ShouldBe(AnswerDelivery.Prompt);
        NodeQuestions.Delivery(answered(), "box", canResume: true, _ => false).ShouldBe(AnswerDelivery.Prompt);
        NodeQuestions.Delivery(answered(session: null), "box", canResume: true, _ => true).ShouldBe(AnswerDelivery.Prompt);

        var prompt = NodeQuestions.PromptSection(answered());
        prompt.ShouldContain("Which?");
        prompt.ShouldContain("this one");
    }

    [Fact]
    public async Task an_answer_for_a_done_node_is_never_redelivered_forever()
    {
        // stoat#258, overnight 11/12: wv-restore-v6-defaults went done, then its answer was tried every poll, a claim refused (400)
        // each time, 3,677 times. A done node takes no claim and has no next attempt: nothing is delivered, resumable or not.
        NodeQuestions.Delivery(answered(), "box", canResume: true, _ => true, nodeDone: true).ShouldBe(AnswerDelivery.None);
        NodeQuestions.Delivery(answered(host: "other-box"), "box", canResume: false, _ => false, nodeDone: true).ShouldBe(AnswerDelivery.None);

        // And the runner closes it on the plan once, so no runner, this one after a restart or another, tries it again.
        var id = await raise();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion("train", "fisher-519", id, "(c), obsolete it", "jeremy"), ct))
            .Succeeded.ShouldBeTrue();
        (await node()).AgentQuestion.ShouldNotBeNull().AwaitingDelivery.ShouldBeTrue();

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new DeliverNodeAnswer("train", "fisher-519", id, NodeQuestions.NodeDone, "stoat-runner"), ct))
            .EventsAppended.ShouldBe(1);
        (await node()).AgentQuestion.ShouldBeNull();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new DeliverNodeAnswer("train", "fisher-519", id, NodeQuestions.NodeDone, "stoat-runner"), ct))
            .EventsAppended.ShouldBe(0);
    }
}
