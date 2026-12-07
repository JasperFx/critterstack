using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace CritterStack.Tests;

/// <summary>
/// A lead agent owns a plan run, the first responder for its workers' questions and never the authority. Each
/// refusal has a test named for it.
/// </summary>
public class PlanLeadTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("leads");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("outbox", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        heard(Lead);
        heard(Other);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: pass-safety
            kind: test-run-gate
        """;

    private const string Lead = "lead-session";
    private const string Other = "other-session";
    private static readonly string Key = NodeClaim.KeyFor("outbox", "pass-safety");

    /// <summary>The session called just now: it is alive.</summary>
    private void heard(string id) => _host.Services.GetRequiredService<LeadPresence>().Heard(id, DateTimeOffset.UtcNow);

    /// <summary>The session last called longer ago than the window: it is gone.</summary>
    private void silent(string id) => _host.Services.GetRequiredService<LeadPresence>().Heard(id, DateTimeOffset.UtcNow - LeadPresence.Window - TimeSpan.FromMinutes(1));

    /// <summary>The session probe saw the session in <paramref name="state"/> just now (critterstack#17).</summary>
    private Task<bool> session(string id, string state)
        => _host.Recorder.RecordAsync(new AgentSessionObservation(id, "a session", "/code/wolverine", "/code/wolverine", "wolverine", true,
            "main", 100, "2.1.238", "cli", state, state == SessionStates.Stopped ? StopCauses.EndedIdle : null,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow), ct);

    private Task<PlanCommandResult> takeLead(string sessionId = Lead, string agent = "lead")
        => _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead("outbox", sessionId, agent), ct);

    private async Task<ClaimQuestion> ask(string? needs, string text = "The step says net9.0 but the project is net10.0-only. Fix the step?")
    {
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "outbox", "pass-safety", "worker", NodeClaim.DefaultLease), ct);
        var asked = await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, "worker", text, Needs: needs), ct);
        asked.Errors.ShouldBeEmpty();
        return asked.Question!;
    }

    private async Task<JsonElement> leadAnswers(string questionId, string session = Lead, string answer = "yes, net10.0")
        => JsonDocument.Parse(await LeadTools.AnswerQuestion(_host.Bus, _host.Services.GetRequiredService<LeadPresence>(),
            "outbox", "pass-safety", answer, "lead", session, questionId, cancellationToken: ct)).RootElement;

    private async Task<NodeStatusView> node()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("outbox")!, await _host.Reader.LoadAsync(ct)).Nodes.Single();

    private async Task<PlanStatusView> plan()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("outbox")!, await _host.Reader.LoadAsync(ct));

    [Fact]
    public async Task a_question_marked_person_is_never_answerable_over_mcp()
    {
        (await takeLead()).Succeeded.ShouldBeTrue();
        var asked = await ask(QuestionNeeds.Person);
        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Person);

        var refused = await leadAnswers(asked.Id);
        refused.GetProperty("errors")[0].GetString().ShouldContain("a person's to answer");
        (await node()).Question.ShouldNotBeNull().Open.ShouldBeTrue();

        // Not from await_questions either: it is never even handed to the lead.
        var waited = JsonDocument.Parse(await LeadTools.AwaitQuestions(_host.Plans, _host.Reader, _host.Signal, "outbox", "lead", Lead, 1, ct)).RootElement;
        waited.GetProperty("outcome").GetString().ShouldBe("quiet");

        // A person answers it, as ever.
        (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AnswerQuestion(Key, asked.Id, "yes", "jeremy"), ct)).Appended.ShouldBeTrue();
    }

    [Fact]
    public async Task a_lead_whose_session_is_gone_never_leaves_a_question_unrouted()
    {
        await takeLead();
        var asked = await ask(QuestionNeeds.Agent);
        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Lead);

        silent(Lead);

        // The person has it at once: on the card and the strip.
        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Person);
        (await plan()).Lead.ShouldNotBeNull().Live.ShouldBeFalse();
        QuestionRouting.Open(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct), DateTimeOffset.UtcNow)
            .Single().Route.ShouldBe(QuestionRoutes.Person);

        // A lead that calls again is there again, and the question marked for an agent is its once more.
        (await leadAnswers(asked.Id)).GetProperty("answered").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task a_question_that_does_not_say_goes_to_the_live_lead_and_otherwise_to_a_person()
    {
        (await ask(null)).Needs.ShouldBe(QuestionNeeds.Person);
        await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(Key, "worker"), ct);

        await takeLead();
        (await ask(null)).Needs.ShouldBe(QuestionNeeds.Agent);
    }

    [Fact]
    public async Task the_lead_answers_a_question_marked_for_an_agent_and_the_parked_worker_hears_it_was_the_lead()
    {
        await takeLead();
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "outbox", "pass-safety", "worker", NodeClaim.DefaultLease), ct);
        var parked = PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Signal, "outbox", "pass-safety", "worker",
            "Retry after the flaky Kafka test?", timeoutSeconds: 60, needs: QuestionNeeds.Agent, cancellationToken: ct);

        var waited = JsonDocument.Parse(await LeadTools.AwaitQuestions(_host.Plans, _host.Reader, _host.Signal, "outbox", "lead", Lead, 60, ct)).RootElement;
        waited.GetProperty("outcome").GetString().ShouldBe("questions");
        var question = waited.GetProperty("questions")[0];
        question.GetProperty("node").GetString().ShouldBe("pass-safety");
        question.GetProperty("askedBy").GetString().ShouldBe("worker");

        (await leadAnswers(question.GetProperty("questionId").GetString()!, answer: "yes, once")).GetProperty("answered").GetBoolean().ShouldBeTrue();

        var said = JsonDocument.Parse(await parked.WaitAsync(TimeSpan.FromSeconds(30), ct)).RootElement;
        said.GetProperty("outcome").GetString().ShouldBe("answered");
        said.GetProperty("answer").GetString().ShouldBe("yes, once");
        said.GetProperty("by").GetString().ShouldBe("lead");
        said.GetProperty("byLead").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task escalating_hands_the_question_to_a_person_for_good()
    {
        await takeLead();
        var asked = await ask(QuestionNeeds.Agent);

        var escalated = await _host.Bus.InvokeAsync<ClaimQuestionResult>(
            new EscalateQuestion(Key, asked.Id, "lead", Lead, "it changes the public API"), ct);
        escalated.Question!.ShouldSatisfyAllConditions(
            x => x.Needs.ShouldBe(QuestionNeeds.Person),
            x => x.EscalatedBy.ShouldBe("lead"),
            x => x.EscalationReason.ShouldBe("it changes the public API"));

        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Person);
        (await leadAnswers(asked.Id)).GetProperty("errors")[0].GetString().ShouldContain("a person's to answer");

        // Only the lead escalates.
        await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AnswerQuestion(Key, asked.Id, "keep the old name", "jeremy"), ct);
        var second = await ask(QuestionNeeds.Agent, "Something else?");
        (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new EscalateQuestion(Key, second.Id, "worker", Other), ct))
            .Errors.Single().ShouldContain("led by lead");
    }

    [Fact]
    public async Task an_answer_from_an_agent_that_is_not_the_plans_lead_is_refused()
    {
        await takeLead();
        var asked = await ask(QuestionNeeds.Agent);

        (await leadAnswers(asked.Id, session: Other)).GetProperty("errors")[0].GetString().ShouldContain("only its lead answers");
        (await node()).Question.ShouldNotBeNull().Open.ShouldBeTrue();
    }

    [Fact]
    public async Task a_second_lead_is_refused_while_the_first_is_alive_and_takes_over_once_it_is_gone()
    {
        (await takeLead()).EventsAppended.ShouldBe(1);
        (await takeLead()).EventsAppended.ShouldBe(0);

        (await takeLead(Other, "usurper")).Errors.Single().ShouldContain("which is alive");

        silent(Lead);
        (await takeLead(Other, "successor")).EventsAppended.ShouldBe(1);
        (await plan()).Lead.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Agent.ShouldBe("successor"), x => x.Session.ShouldBe(Other), x => x.Live.ShouldBeTrue());
    }

    [Fact]
    public async Task only_the_lead_steps_down_and_a_person_clears_it()
    {
        await takeLead();

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ClearPlanLead("outbox", "worker", Other), ct)).Errors.Single().ShouldContain("only the lead steps down");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ClearPlanLead("outbox", "lead", Lead, "context is full"), ct)).EventsAppended.ShouldBe(1);
        (await plan()).Lead.ShouldBeNull();

        await takeLead();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ClearPlanLead("outbox", "jeremy"), ct)).EventsAppended.ShouldBe(1);
        (await plan()).Lead.ShouldBeNull();
    }

    [Fact]
    public async Task the_lead_is_never_part_of_an_export()
    {
        await takeLead();
        var exported = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("outbox")!.Document!);

        exported.ShouldNotContain(Lead);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("outbox", exported, "round-trip"), ct)).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void a_lead_holds_no_persons_checkpoint_of_its_own()
    {
        var tools = typeof(PlanTools).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(x => x.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .ToList();

        // Merge policy, allow-asserted and re-verify have a twin only as the live lead RELAYING a person's word (LeadRelayTests
        // refuses everyone else); dismissing a question and the runner's commands have none at all, nor the go-ahead (critterstack#41).
        // The merge-when-green tools (critterstack#39) are an agent's request, never a person's merge policy: they act only on a node a
        // person set to merge-on-green (MergeWhenGreenTests.a_node_no_person_set_to_merge_on_green_is_never_merged_on_request), and the
        // merge method is how, never whether.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("approve") || x.Contains("allow") || x.Contains("reverify")
                                               || (x.Contains("merge") && x is not ("request_merge" or "withdraw_merge_request" or "declare_repository_merge_method")))
            .Order().ShouldBe(["allow_asserted_results", "reverify_gate", "set_merge_policy"]);
        tools.ShouldNotContain(x => x.Contains("dismiss") || x.Contains("runner_command"));

        typeof(LeadTools).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(x => x.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .Order()
            .ShouldBe(["answer_question", "await_questions", "escalate_question", "lead_plan", "release_plan_lead"]);
    }

    // ------------------------------------------------------------------- the session probe's word (restored with critterstack#17)

    [Fact]
    public async Task a_lead_the_probe_sees_gone_never_leaves_a_question_unrouted_however_lately_it_called()
    {
        await takeLead();
        var asked = await ask(QuestionNeeds.Agent);
        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Lead);

        // Heard from a moment ago, and its session stopped since: the probe's word wins.
        await session(Lead, SessionStates.Stopped);

        // The person has it at once: on the card and the strip.
        (await node()).QuestionRoute.ShouldBe(QuestionRoutes.Person);
        (await plan()).Lead.ShouldNotBeNull().ShouldSatisfyAllConditions(x => x.Live.ShouldBeFalse(), x => x.State.ShouldBe(SessionStates.Stopped));
        QuestionRouting.Open(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct), DateTimeOffset.UtcNow)
            .Single().Route.ShouldBe(QuestionRoutes.Person);

        // And a lead critterstack sees as gone can no longer answer what it was holding, though answering is itself a call.
        (await leadAnswers(asked.Id)).GetProperty("errors")[0].GetString().ShouldContain("neither sees");
    }

    [Fact]
    public async Task a_successor_takes_over_from_a_lead_the_probe_sees_gone()
    {
        (await takeLead()).EventsAppended.ShouldBe(1);
        (await takeLead(Other, "usurper")).Errors.Single().ShouldContain("which is alive");

        await session(Lead, SessionStates.Stopped);
        (await takeLead(Other, "successor")).EventsAppended.ShouldBe(1);
        (await plan()).Lead.ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Agent.ShouldBe("successor"), x => x.Session.ShouldBe(Other), x => x.Live.ShouldBeTrue());
    }
}
