using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// An agent waiting on a person can be answered from critterstack. A parked agent on its claim; an exited one by the
/// runner resuming its session with the answer; through one chat per node and, relayed by the plan's lead, over MCP. And a
/// question that times out says so, with the agent's own default, instead of looking parked while nobody listens.
/// </summary>
public class PersonAnswerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("person-answers");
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
            _host.Bus, ct);

        answered.ShouldBeAssignableTo<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>()!.StatusCode.ShouldBe(200);
        (await node()).Question.ShouldBeNull();
        (await stream(Key)).OfType<TimelineEvent>().Select(x => x.Data).OfType<QuestionAnswered>().Single().By.ShouldBe("jeremy");
    }

    [Fact]
    public async Task a_reply_with_nothing_waiting_is_refused_and_records_nothing()
    {
        var refused = await ConversationEndpoints.Reply("bobcat", "dogfood", new ConversationReplyRequest("v2", "jeremy"), _host.Plans, _host.Reader,
            _host.Bus, ct);

        refused.ShouldBeAssignableTo<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>()!.StatusCode.ShouldBe(409);
        (await stream(Key)).ShouldBeEmpty();
    }
}

/// <summary>The answering rules that need no host. Apart from <see cref="PersonAnswerTests"/> so they boot no host each.</summary>
public class PersonAnswerRuleTests
{
    [Fact]
    public void one_conversation_holds_every_question_and_answer_in_order()
    {
        var node = new PlanNode { Id = "dogfood", Kind = PlanNodeKind.TestRunGate, Title = "Dogfood", DependsOn = [] };
        var t = DateTimeOffset.Parse("2026-10-16T18:00:00Z");
        var claims = new List<TimelineEvent>
        {
            new(new QuestionAsked("q1", "Which shape?", ["v1", "v2"], "worker", null, t, QuestionNeeds.Person, "v2"), t),
            new(new QuestionWaitTimedOut("q1", "worker", t.AddHours(1)), t.AddHours(1)),
            new(new QuestionAnswered("q1", "v2", "jeremy", t.AddHours(2)), t.AddHours(2)),
        };

        var view = NodeConversation.Build("bobcat", node, null, claims);

        view.Entries.Select(x => (x.Role, x.Kind)).ShouldBe([
            ("agent", "asked"), ("agent", "stopped-waiting"), ("person", "answered")]);
        view.Entries[0].Text.ShouldContain("If nobody answers: v2");
        view.Waiting.ShouldBeNull();
    }
}
