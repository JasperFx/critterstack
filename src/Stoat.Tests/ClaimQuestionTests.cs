using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Live;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#114: an agent asks a person from inside its run and parks until answered. Each refusal has a test named for it.
/// </summary>
public class ClaimQuestionTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("questions");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("outbox", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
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

    private static readonly string Key = NodeClaim.KeyFor("outbox", "pass-safety");

    private Task claim(string agent = "claude")
        => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "outbox", "pass-safety", agent, NodeClaim.DefaultLease), ct);

    private Task<ClaimQuestionResult> ask(string text = "Should InboxStaleTime default to 5 minutes or 15?", string agent = "claude")
        => _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, agent, text, ["5 minutes", "15 minutes"]), ct);

    private Task<ClaimQuestionResult> answer(string id, string text = "15 minutes", string by = "jeremy")
        => _host.Bus.InvokeAsync<ClaimQuestionResult>(new AnswerQuestion(Key, id, text, by), ct);

    private async Task<NodeStatusView> node()
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("outbox")!, await _host.Reader.LoadAsync(ct)).Nodes.Single();

    [Fact]
    public async Task a_question_never_moves_derived_status()
    {
        await claim();
        var before = await node();

        var asked = (await ask()).Question!;

        var after = await node();
        (after.Status, after.Ready, after.Detail).ShouldBe((before.Status, before.Ready, before.Detail));
        after.Question.ShouldNotBeNull().Id.ShouldBe(asked.Id);
        after.Question!.Options.ShouldBe(["5 minutes", "15 minutes"]);
    }

    [Fact]
    public async Task only_the_live_holder_asks_and_one_question_at_a_time()
    {
        (await ask()).Errors.Single().ShouldContain("claim_node first");

        await claim();
        (await ask(agent: "gemini")).Errors.Single().ShouldContain("only the holder asks");

        var first = await ask();
        (await ask()).ShouldSatisfyAllConditions(x => x.Appended.ShouldBeFalse(), x => x.Question!.Id.ShouldBe(first.Question!.Id));
        (await ask("Something else entirely?")).Errors.Single().ShouldContain("one at a time");
    }

    [Fact]
    public async Task a_person_answers_once_and_the_card_stops_showing_it()
    {
        await claim();
        var id = (await ask()).Question!.Id;

        (await answer(id)).Question!.ShouldSatisfyAllConditions(x => x.Answer.ShouldBe("15 minutes"), x => x.AnsweredBy.ShouldBe("jeremy"));
        (await answer(id)).Appended.ShouldBeFalse();
        (await answer(id, "5 minutes")).Errors.Single().ShouldContain("already answered by jeremy");
        (await node()).Question.ShouldBeNull();
    }

    [Fact]
    public async Task a_question_dies_with_its_claim()
    {
        await claim();
        var id = (await ask()).Question!.Id;
        await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(Key, "claude"), ct);

        // Answering it now answers no one, and the next agent on the node does not inherit it.
        (await answer(id)).Errors.Single().ShouldContain("gone");
        await claim("codex");
        (await node()).Question.ShouldBeNull();
        (await answer(id)).Errors.Single().ShouldContain("died with the claim");
    }

    [Fact]
    public async Task ask_person_parks_until_a_person_answers()
    {
        await claim();
        var parked = PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Signal, "outbox", "pass-safety", "claude",
            "Should InboxStaleTime default to 5 minutes or 15?", timeoutSeconds: 60, cancellationToken: ct);

        NodeStatusView waiting;
        do waiting = await node();
        while (waiting.Question is null);
        parked.IsCompleted.ShouldBeFalse();

        await answer(waiting.Question.Id);

        var said = JsonDocument.Parse(await parked.WaitAsync(TimeSpan.FromSeconds(30), ct)).RootElement;
        said.GetProperty("outcome").GetString().ShouldBe("answered");
        said.GetProperty("answer").GetString().ShouldBe("15 minutes");
        said.GetProperty("by").GetString().ShouldBe("jeremy");
    }

    [Fact]
    public async Task ask_person_comes_back_unanswered_at_its_timeout()
    {
        await claim();

        var said = JsonDocument.Parse(await PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Signal, "outbox", "pass-safety", "claude",
            "Anyone there?", timeoutSeconds: 1, cancellationToken: ct)).RootElement;

        said.GetProperty("outcome").GetString().ShouldBe("unanswered");
        (await node()).Question.ShouldNotBeNull().Text.ShouldBe("Anyone there?");
    }

    [Fact]
    public async Task ask_person_never_outlasts_the_clients_tool_timeout()
    {
        // stoat#264: the 300s workers hit was their client's tool timeout, and a worker cut off there went with its recommendation.
        AskPersonWait.Default.Limit.ShouldBeLessThan(TimeSpan.FromSeconds(300));
        await claim();
        var wait = new AskPersonWait(TimeSpan.FromSeconds(1));

        // The default timeout is four hours: the call still comes back, pending, at the park limit.
        var started = DateTimeOffset.UtcNow;
        var said = JsonDocument.Parse(await PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Signal, "outbox", "pass-safety", "claude",
            "Should InboxStaleTime default to 5 minutes or 15?", recommended: "15 minutes", wait: wait, cancellationToken: ct)).RootElement;
        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(30));

        said.GetProperty("outcome").GetString().ShouldBe("pending");
        said.GetProperty("pending").GetBoolean().ShouldBeTrue();
        var id = said.GetProperty("questionId").GetString()!;
        var next = said.GetProperty("next").GetString()!;
        next.ShouldContain($"questionId '{id}'");
        next.ShouldContain("Do not carry on");

        // Pending is not a timeout: nobody stopped listening, the question stays open and the claim is kept.
        var question = (await node()).Question.ShouldNotBeNull();
        (question.Id, question.Open, question.TimedOutAt).ShouldBe((id, true, (DateTimeOffset?)null));
        (await _host.Reader.LoadAsync(ct)).Claims.Find("outbox", "pass-safety").ShouldNotBeNull();

        // Called again with its questionId, it parks on the same question until a person answers.
        var parked = PlanTools.AskPerson(_host.Bus, _host.Reader, _host.Signal, "outbox", "pass-safety", "claude",
            "Should InboxStaleTime default to 5 minutes or 15?", questionId: id, wait: new AskPersonWait(TimeSpan.FromSeconds(60)), cancellationToken: ct);
        await answer(id);
        var answered = JsonDocument.Parse(await parked.WaitAsync(TimeSpan.FromSeconds(30), ct)).RootElement;
        answered.GetProperty("outcome").GetString().ShouldBe("answered");
        answered.GetProperty("answer").GetString().ShouldBe("15 minutes");
    }

    [Fact]
    public async Task an_answer_is_never_accepted_from_an_agent_that_is_not_the_plans_live_lead()
    {
        // stoat#120 relaxed #114's "no MCP tool answers" to exactly one: the plan lead's, and only for a question marked for
        // an agent (PlanLeadTests pins both halves). Any other answering tool would let a node approve its own question.
        typeof(PlanTools).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(x => x.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(x => x is not null && x.Contains("answer"))
            .ShouldBe(["answer_question"]);

        await claim();
        var id = (await _host.Bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(Key, "claude", "Retry?", Needs: QuestionNeeds.Agent), ct)).Question!.Id;

        // This plan has no lead, so the holder answering itself is refused.
        var said = JsonDocument.Parse(await Coordination.Leads.LeadTools.AnswerQuestion(
            _host.Bus, _host.Plans, _host.Reader, new Stoat.Coordination.PlanRunners.PlanRunnerRegistry(),
            "outbox", "pass-safety", "yes", "claude", "claude-session", id, cancellationToken: ct)).RootElement;
        said.GetProperty("errors")[0].GetString().ShouldContain("has no lead");
        (await node()).Question.ShouldNotBeNull().Open.ShouldBeTrue();
    }
}
