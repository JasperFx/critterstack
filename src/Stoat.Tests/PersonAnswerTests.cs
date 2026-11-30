using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;
using Stoat.Coordination.Sessions;
using Stoat.Coordination.Notifications;

namespace Stoat.Tests;

/// <summary>
/// stoat#141: an agent waiting on a person can be answered from Stoat. A parked agent on its claim; an exited one by the
/// runner resuming its session with the answer; through one chat per node and, relayed by the plan's lead, over MCP. And a
/// question that times out says so, with the agent's own default, instead of looking parked while nobody listens.
/// </summary>
public class PersonAnswerTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("person-answers");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("bobcat", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: bobcat
        nodes:
          - id: dogfood
            kind: test-run-gate
        """;

    private static readonly string Key = NodeClaim.KeyFor("bobcat", "dogfood");

    private Task<ClaimResult> claim() => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "bobcat", "dogfood", "worker", NodeClaim.DefaultLease), ct);

    private async Task<NodeStatusView> node()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("bobcat")!, await _host.Reader.LoadAsync(ct)).Nodes.Single();

    private async Task<IReadOnlyList<TimelineEvent>> stream(string key)
    {
        await using var session = _host.Services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        return (await session.Events.FetchStreamAsync(key, token: ct)).Select(e => new TimelineEvent(e.Data, e.Timestamp)).ToList();
    }

    // ------------------------------------------------------------------- ask_person: a default, and a timeout said

    [Fact]
    public async Task an_unanswered_question_says_it_timed_out_stays_open_and_tells_the_agent_to_keep_waiting_on_it()
    {
        await claim();

        var said = JsonDocument.Parse(await PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Services.GetRequiredService<Coordination.Live.CoordinationChangeSignal>(),
            "bobcat", "dogfood", "worker", "Keep the v1 JSON shape or move to v2?", ["keep v1", "move to v2"], timeoutSeconds: 1,
            recommended: "move to v2", cancellationToken: ct)).RootElement;

        said.GetProperty("outcome").GetString().ShouldBe("unanswered");
        var id = said.GetProperty("questionId").GetString()!;
        var next = said.GetProperty("next").GetString()!;
        next.ShouldContain($"questionId '{id}'");
        next.ShouldContain("move to v2");

        var question = (await node()).Question.ShouldNotBeNull();
        question.Open.ShouldBeTrue();
        question.Recommended.ShouldBe("move to v2");
        question.TimedOutAt.ShouldNotBeNull();

        // Parked on again: listened to once more, and nothing is asked twice.
        (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new ResumeQuestionWait(Key, id, "worker"), ct)).Appended.ShouldBeTrue();
        (await node()).Question.ShouldNotBeNull().TimedOutAt.ShouldBeNull();
        (await stream(Key)).Count(x => x.Data is QuestionAsked).ShouldBe(1);
    }

    [Fact]
    public async Task only_the_asker_stops_or_resumes_waiting_on_its_question()
    {
        await claim();
        var id = (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, "worker", "Which?"), ct)).Question!.Id;

        (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new NoteQuestionTimeout(Key, id, "someone-else"), ct)).Succeeded.ShouldBeFalse();
        (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new ResumeQuestionWait(Key, id, "someone-else"), ct)).Succeeded.ShouldBeFalse();
        (await node()).Question.ShouldNotBeNull().TimedOutAt.ShouldBeNull();
    }

    // ------------------------------------------------------------------- the chat

    [Fact]
    public async Task a_reply_to_a_parked_agent_answers_it_on_its_claim()
    {
        await claim();
        await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, "worker", "Which?", Needs: QuestionNeeds.Person), ct);

        var answered = await ConversationEndpoints.Reply("bobcat", "dogfood", new ConversationReplyRequest("v2", "jeremy"), _host.Plans, _host.Reader,
            _host.Bus, new PlanRunnerRegistry(), ct);

        answered.ShouldBeAssignableTo<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>()!.StatusCode.ShouldBe(200);
        (await node()).Question.ShouldBeNull();
        (await stream(Key)).OfType<TimelineEvent>().Select(x => x.Data).OfType<QuestionAnswered>().Single().By.ShouldBe("jeremy");
    }

    [Fact]
    public async Task a_reply_to_an_exited_agent_goes_to_the_runner_holding_its_question_and_is_kept_on_the_plan()
    {
        var registry = new PlanRunnerRegistry(gone: _ => false);
        registry.Register(new PlanRunnerRegistration("bobcat-1", "bobcat", "/code/bobcat", "JasperFx/bobcat", "box", 1, false));
        registry.Report("bobcat-1", new PlanRunnerStatus("running", [],
            [new PlanRunnerCallout("question", "dogfood", "Question for a person: keep v1 or move to v2?", DateTimeOffset.UtcNow, Asked: true)]));
        await using var listening = registry.Stream("bobcat-1", null, TimeSpan.FromMinutes(1), ct).GetAsyncEnumerator(ct);
        var next = listening.MoveNextAsync();

        var (commandId, error) = await NodeConversation.AnswerExitedAgentAsync(_host.Plans, registry, _host.Bus, "bobcat", "dogfood", "move to v2", "jeremy", ct);

        error.ShouldBeNull();
        (await next).ShouldBeTrue();
        var command = listening.Current.ShouldNotBeNull();
        command.CommandId.ShouldBe(commandId!.Value);
        command.Kind.ShouldBe(PlanRunnerCommands.AnswerQuestion);
        command.Node.ShouldBe("dogfood");
        command.Text.ShouldBe("move to v2");

        var relayed = (await stream(PlanRecord.KeyFor("bobcat"))).Select(x => x.Data).OfType<AgentAnswerRelayed>().Single();
        relayed.Question.ShouldContain("keep v1 or move to v2");
        relayed.By.ShouldBe("jeremy");
    }

    [Fact]
    public async Task a_reply_with_nothing_waiting_is_refused_and_records_nothing()
    {
        var (commandId, error) = await NodeConversation.AnswerExitedAgentAsync(_host.Plans, new PlanRunnerRegistry(), _host.Bus, "bobcat", "dogfood", "v2", "jeremy", ct);

        commandId.ShouldBeNull();
        error.ShouldNotBeNull().ShouldContain("nothing on 'bobcat/dogfood' is waiting");
        (await stream(PlanRecord.KeyFor("bobcat"))).ShouldNotContain(x => x.Data is AgentAnswerRelayed);
    }

    // ------------------------------------------------------------------- the runner

    // ------------------------------------------------------------------- the lead relays

    [Fact]
    public async Task a_lead_relays_only_with_a_persons_name_and_only_as_the_plans_live_lead()
    {
        var registry = new PlanRunnerRegistry();

        var unnamed = JsonDocument.Parse(await LeadTools.AnswerQuestion(_host.Bus, _host.Plans, _host.Reader, registry,
            "bobcat", "dogfood", "v2", "lead", "lead-session", cancellationToken: ct)).RootElement;
        unnamed.GetProperty("errors")[0].GetString()!.ShouldContain("relayFor");

        var leaderless = JsonDocument.Parse(await LeadTools.AnswerQuestion(_host.Bus, _host.Plans, _host.Reader, registry,
            "bobcat", "dogfood", "v2", "lead", "lead-session", relayFor: "jeremy", cancellationToken: ct)).RootElement;
        leaderless.GetProperty("errors")[0].GetString()!.ShouldContain("has no lead");
    }

    [Fact]
    public async Task a_relay_never_answers_a_parked_question_marked_for_a_person()
    {
        await _host.Recorder.RecordAsync(new AgentSessionObservation("lead-session", "lead", "/code/bobcat", "/code/bobcat", "bobcat", true,
            "main", 100, "2.1.238", "cli", SessionStates.Running, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow), ct);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead("bobcat", "lead-session", "lead"), ct)).Succeeded.ShouldBeTrue();
        await claim();
        await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, "worker", "Ship it?", Needs: QuestionNeeds.Person), ct);

        var relayed = JsonDocument.Parse(await LeadTools.AnswerQuestion(_host.Bus, _host.Plans, _host.Reader, new PlanRunnerRegistry(),
            "bobcat", "dogfood", "yes", "lead", "lead-session", relayFor: "jeremy", cancellationToken: ct)).RootElement;

        relayed.TryGetProperty("error", out _).ShouldBeTrue();
        (await node()).Question.ShouldNotBeNull().Open.ShouldBeTrue();
    }

    // ------------------------------------------------------------------- notifications

}

/// <summary>stoat#141's rules that need no host. Apart from <see cref="PersonAnswerTests"/> so they boot no host each.</summary>
public class PersonAnswerRuleTests
{
    private static PlanRunnerCommand answer(string? node = "dogfood", string? text = "v2")
        => new(Guid.NewGuid(), PlanRunnerCommands.AnswerQuestion, node, "jeremy", DateTimeOffset.UtcNow, text);

    [Fact]
    public void one_conversation_holds_every_question_and_answer_and_the_agents_reply_in_order()
    {
        var node = new PlanNode { Id = "dogfood", Kind = PlanNodeKind.TestRunGate, Title = "Dogfood", DependsOn = [] };
        var t = DateTimeOffset.Parse("2026-10-16T18:00:00Z");
        var claims = new List<TimelineEvent>
        {
            new(new QuestionAsked("q1", "Which shape?", ["v1", "v2"], "worker", null, t, QuestionNeeds.Person, "v2"), t),
            new(new QuestionWaitTimedOut("q1", "worker", t.AddHours(1)), t.AddHours(1)),
        };
        var plan = new List<TimelineEvent>
        {
            new(new AgentAnswerRelayed("dogfood", "Question for a person: which shape?", "v2", "jeremy", t.AddHours(2)), t.AddHours(2)),
        };
        var runner = new PlanRunnerView("bobcat-1", "bobcat", "/code", null, "box", 1, "running", true, t, t, [], [], null, [],
            Conversations: [new AgentConversation("dogfood", "which shape?", "v2", "jeremy", t.AddHours(2), false, "log tail", "Moved to v2.", t.AddHours(3))]);

        var view = NodeConversation.Build("bobcat", node, null, claims, plan, runner);

        view.Entries.Select(x => (x.Role, x.Kind)).ShouldBe([
            ("agent", "asked"), ("agent", "stopped-waiting"), ("agent", "asked"), ("person", "answered"), ("agent", "reply")]);
        view.Entries[0].Text.ShouldContain("If nobody answers: v2");
        view.Entries[^1].Text.ShouldBe("Moved to v2.");
        view.Waiting.ShouldBeNull();
        view.Context.Tail.ShouldBe("log tail");
    }

    [Fact]
    public void the_runner_resumes_the_agent_with_the_answer_only_when_it_can()
    {
        var accepted = ResidentControl.Apply(new ResidentState(false), answer(), ["dogfood"], _ => null);
        accepted.Ack.Accepted.ShouldBeTrue();
        accepted.Answer.ShouldBe(new AnswerForAgent("dogfood", "v2", "jeremy"));

        var refused = ResidentControl.Apply(new ResidentState(false), answer(), ["dogfood"], _ => "an agent is on 'dogfood' right now");
        refused.Ack.Accepted.ShouldBeFalse();
        refused.Ack.Reason.ShouldBe("an agent is on 'dogfood' right now");
        refused.Answer.ShouldBeNull();

        ResidentControl.Apply(new ResidentState(false), answer(text: " "), ["dogfood"], _ => null).Ack.Accepted.ShouldBeFalse();
        ResidentControl.Apply(new ResidentState(false), answer(node: "nope"), ["dogfood"], _ => null).Ack.Accepted.ShouldBeFalse();
    }

    [Fact]
    public void the_resumed_agent_is_told_what_it_asked_who_answered_and_that_nothing_else_changed()
    {
        var text = AgentFinalMessage.AnswerPrompt("Question for a person: keep v1?", "move to v2", "jeremy");

        text.ShouldContain("jeremy answered the question you left");
        text.ShouldContain("<question>\nQuestion for a person: keep v1?\n</question>");
        text.ShouldContain("<answer>\nmove to v2\n</answer>");
        text.ShouldContain("same worktree");
        AgentFinalMessage.AskInstruction.ShouldContain("call it again with the questionId");
    }

    [Fact]
    public void the_chat_reads_the_end_of_an_agents_log_while_it_writes()
    {
        var log = Path.Combine(Path.GetTempPath(), $"agent-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllText(log, new string('x', 4000) + "\nrunning dotnet test\n");
            using var writer = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            var tail = RunPlanCommand.tailOf(log).ShouldNotBeNull();
            tail.ShouldEndWith("running dotnet test");
            tail.Length.ShouldBeLessThanOrEqualTo(1536);
            RunPlanCommand.tailOf(null).ShouldBeNull();
        }
        finally
        {
            File.Delete(log);
        }
    }

    [Fact]
    public void on_a_mac_with_nothing_configured_a_question_notifies_on_the_desktop_and_nothing_leaves_the_box()
    {
        var mac = NotificationSettings.From(new ConfigurationBuilder().Build(), macOS: true);
        mac.Desktop.ShouldBeTrue();
        mac.Webhook.ShouldBeNull();
        mac.Discord.ShouldBeNull();
        // stoat#222: a question still notifies, among everything else that waits on a person.
        mac.Kinds.ShouldContain("question");
        mac.Kinds.ShouldBe(NotificationSettings.DefaultKinds, ignoreOrder: true);

        var off = NotificationSettings.From(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Stoat:Notifications:Desktop"] = "false" }).Build(), macOS: true);
        off.Enabled.ShouldBeFalse();

        var named = NotificationSettings.From(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Stoat:Notifications:Kinds:0"] = "give-up" }).Build(), macOS: true);
        named.Kinds.ShouldBe(["give-up"]);
    }
}
