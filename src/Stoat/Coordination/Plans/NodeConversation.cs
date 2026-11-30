using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination.Plans;

/// <summary>One line of a node's conversation with its agents (stoat#141).</summary>
/// <param name="Role"><c>agent</c>, <c>person</c> or <c>lead</c>: whose words they are.</param>
/// <param name="Kind"><c>asked</c>, <c>answered</c>, <c>escalated</c>, <c>stopped-waiting</c> or <c>reply</c>.</param>
public record ConversationEntry(DateTimeOffset At, string Who, string Role, string Kind, string Text);

/// <summary>What is waiting on an answer on the node now, if anything (stoat#141).</summary>
/// <param name="Source"><c>claim</c>: an agent parked in <c>ask_person</c>, answered on its claim. <c>runner</c>: an exited
/// agent's question kept on the plan.</param>
/// <param name="Asked">A kept question the agent asked in the agreed form; false for its closing words, shown because its
/// node did not go done.</param>
public record WaitingQuestion(
    string Source, string? QuestionId, string Text, IReadOnlyList<string> Options, string? Recommended, string? Agent,
    DateTimeOffset? AskedAt, string? Route, DateTimeOffset? TimedOutAt, bool Asked);

/// <summary>What a person needs beside the question: who holds the node and what it last said.</summary>
public record ConversationContext(string? ClaimedBy, string? Note, string? Session, string? Link, string? Resume);

public record NodeConversationView(
    string Plan, string Node, string Title, WaitingQuestion? Waiting, ConversationContext Context,
    IReadOnlyList<ConversationEntry> Entries);

/// <summary>A person's reply in the chat.</summary>
public record ConversationReplyRequest(string Text, string? By);

/// <summary>
/// One conversation per node between a person and its agents (stoat#141): what they asked and who answered. Built from the
/// claim stream's questions and the plan stream's kept ones, so it outlives any one claim. Pure in <see cref="Build"/>; the
/// endpoints only read and send.
/// </summary>
/// <remarks>
/// A reply goes wherever the question is waiting: an agent parked in <c>ask_person</c> gets it on its claim; a question kept on
/// the plan is answered there. A cloud agent (stoat#140) asks through <c>ask_person</c> or the REST twin like any other.
/// </remarks>
public static class NodeConversation
{
    public static NodeConversationView Build(
        string plan, PlanNode node, NodeStatusView? status, IReadOnlyList<TimelineEvent> claimEvents, IReadOnlyList<TimelineEvent> planEvents)
    {
        var entries = new List<ConversationEntry>();
        var agents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in claimEvents)
        {
            switch (e.Data)
            {
                case QuestionAsked x:
                    agents[x.QuestionId] = x.Agent;
                    entries.Add(new ConversationEntry(x.At, x.Agent, "agent", "asked",
                        x.Text + (x.Options is { Count: > 0 } options ? $"\nOptions: {string.Join(" · ", options)}" : "")
                               + (x.Recommended is { } recommended ? $"\nIf nobody answers: {recommended}" : "")));
                    break;
                case QuestionAnswered x:
                    entries.Add(new ConversationEntry(x.At, x.By, x.ByLead ? "lead" : "person", "answered", x.Answer));
                    break;
                case QuestionEscalated x:
                    entries.Add(new ConversationEntry(x.At, x.By, "lead", "escalated",
                        $"handed it to a person{(x.Reason is { Length: > 0 } why ? $": {why}" : "")}"));
                    break;
                case QuestionWaitTimedOut x:
                    entries.Add(new ConversationEntry(x.At, x.Agent, "agent", "stopped-waiting", "stopped waiting for an answer"));
                    break;
            }
        }

        foreach (var e in planEvents)
        {
            switch (e.Data)
            {
                case AgentAnswerRelayed x when x.NodeId == node.Id:
                    entries.Add(new ConversationEntry(x.At, "agent", "agent", "asked", x.Question));
                    entries.Add(new ConversationEntry(x.At, x.By, "person", "answered", x.Answer));
                    break;
                // stoat#230: the words an exited agent ended on, and what became of them, kept on the plan.
                case NodeQuestionRaised x when x.NodeId == node.Id:
                    entries.Add(new ConversationEntry(x.At, "agent", "agent", "asked", x.Text));
                    break;
                case NodeQuestionAnswered x when x.NodeId == node.Id:
                    entries.Add(new ConversationEntry(x.At, x.By, x.ByLead ? "lead" : "person", "answered", x.Answer));
                    break;
                case NodeQuestionEscalated x when x.NodeId == node.Id:
                    entries.Add(new ConversationEntry(x.At, x.By, "lead", "escalated", $"handed it to a person{(x.Reason is { Length: > 0 } why ? $": {why}" : "")}"));
                    break;
                case NodeQuestionDismissed x when x.NodeId == node.Id:
                    entries.Add(new ConversationEntry(x.At, x.By, "person", "dismissed", "let the question go"));
                    break;
            }
        }

        // A question kept on the plan (stoat#230) rides the status's Question like a claim's, with its source saying which.
        WaitingQuestion? waiting = status?.Question is { } open
            ? status.QuestionSource == "runner"
                ? new WaitingQuestion("runner", open.Id, open.Text, [], null, null, open.AskedAt, status.QuestionRoute, null, status.QuestionAsked ?? true)
                : new WaitingQuestion("claim", open.Id, open.Text, open.Options, open.Recommended, open.Agent, open.AskedAt, status.QuestionRoute,
                    open.TimedOutAt, true)
            : null;

        var context = new ConversationContext(
            status?.ClaimedBy, status?.Note, status?.ClaimSession, status?.ClaimLink, status?.AgentQuestion?.Resume);

        // Stable: a relayed question and its answer share a moment and keep the order they were said in.
        return new NodeConversationView(plan, node.Id, node.Title, waiting, context, entries.OrderBy(x => x.At).ToList());
    }

    /// <summary>
    /// Record a person's answer to the question kept on the plan for the node (stoat#230). Null when it was recorded; else why not.
    /// </summary>
    public static async Task<string?> AnswerKeptQuestionAsync(
        IPlanReader plans, IMessageBus bus, string plan, string node, string answer, string by, CancellationToken ct)
    {
        if ((await plans.LoadAsync(ct)).Find(plan)?.Document?.Questions.GetValueOrDefault(node) is not { Open: true } kept)
            return $"nothing on '{plan}/{node}' is waiting for an answer: no agent is parked on a question";

        var answered = await bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion(plan, node, kept.Id, answer, by), ct);
        return answered.Succeeded ? null : string.Join(" ", answered.Errors);
    }
}

/// <summary>
/// The chat's endpoints (stoat#141), under <c>/api/plans</c>.
/// A person's: an agent answers through <c>answer_question</c>, which keeps the lead's rules.
/// </summary>
public static class ConversationEndpoints
{
    [WolverineGet("/api/plans/{slug}/nodes/{id}/conversation")]
    public static async Task<IResult> Read(
        string slug, string id, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store, CancellationToken ct)
    {
        var registered = (await plans.LoadAsync(ct)).Find(slug);
        if (registered?.Document?.FindNode(id) is not { } node) return Results.NotFound(new { errors = new[] { $"plan '{slug}' has no node '{id}'" } });

        var status = PlanStatus.For(registered, await observations.LoadAsync(ct)).Nodes.FirstOrDefault(x => x.Id == id);
        await using var session = store.QuerySession();
        var claim = (await session.Events.FetchStreamAsync(NodeClaim.KeyFor(slug, id), token: ct)).Select(e => new TimelineEvent(e.Data, e.Timestamp)).ToList();
        var planEvents = (await session.Events.FetchStreamAsync(PlanRecord.KeyFor(slug), token: ct))
            .Where(e => e.Data is AgentAnswerRelayed or NodeQuestionRaised or NodeQuestionAnswered or NodeQuestionEscalated or NodeQuestionDismissed)
            .Select(e => new TimelineEvent(e.Data, e.Timestamp)).ToList();

        return Results.Ok(NodeConversation.Build(slug, node, status, claim, planEvents));
    }

    /// <summary>A person's reply: to the agent parked on the claim's question, else to the question kept on the plan. 409 when
    /// nothing is waiting.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/conversation")]
    public static async Task<IResult> Reply(
        string slug, string id, ConversationReplyRequest request, IPlanReader plans, IObservationReader observations, IMessageBus bus,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) return Results.BadRequest(new { errors = new[] { "a reply needs some text" } });
        var by = string.IsNullOrWhiteSpace(request.By) ? "stoat-ui" : request.By.Trim();

        var registered = (await plans.LoadAsync(ct)).Find(slug);
        if (registered?.Document?.FindNode(id) is null) return Results.NotFound(new { errors = new[] { $"plan '{slug}' has no node '{id}'" } });

        // An agent parked in ask_person: a person answers whichever way it is routed.
        if ((await observations.LoadAsync(ct)).Claims.Find(slug, id)?.OpenQuestionAt(DateTimeOffset.UtcNow) is { } open)
        {
            var answered = await bus.InvokeAsync<ClaimQuestionResult>(new Claims.AnswerQuestion(NodeClaim.KeyFor(slug, id), open.Id, request.Text, by), ct);
            return answered.Succeeded
                ? Results.Ok(new { sent = "claim", questionId = open.Id })
                : Results.Conflict(new { errors = answered.Errors });
        }

        var error = await NodeConversation.AnswerKeptQuestionAsync(plans, bus, slug, id, request.Text, by, ct);
        return error is not null ? Results.Conflict(new { errors = new[] { error } }) : Results.Ok(new { sent = "plan" });
    }

    /// <summary>
    /// A plan runner records the words an agent's attempt ended on (stoat#230), on the agent's behalf. Marked for the plan's lead when
    /// it has a live one, else a person, as <c>ask_person</c> marks a question that does not say. The runner's, like its cost report:
    /// no MCP twin.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/agent-question")]
    public static async Task<IResult> Raise(
        string slug, string id, RaiseAgentQuestionRequest request, IPlanReader plans, IObservationReader observations, IMessageBus bus,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent)) return Results.BadRequest(new { errors = new[] { "'agent' is required" } });

        // A question carried from the agent's claim as it exited (stoat#264) keeps the marking it was asked with.
        var lead = (await plans.LoadAsync(ct)).Find(slug)?.Document?.Lead;
        var needs = request.Needs is { } marked && QuestionNeeds.All.Contains(marked)
            ? marked
            : Leads.QuestionRouting.DefaultNeeds(lead, (await observations.LoadAsync(ct)).Sessions);
        var questionId = Guid.NewGuid().ToString("N")[..12];
        var result = await bus.InvokeAsync<PlanCommandResult>(new RaiseNodeQuestion(slug, id, questionId, request.Text, request.Asked, request.Agent.Trim(),
            request.Session, request.Worktree, request.Host, request.Resume, needs), ct);

        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        return result.Succeeded ? Results.Ok(new { questionId, needs }) : Results.BadRequest(new { errors = result.Errors });
    }

    /// <summary>A person lets a node's question go (stoat#230): the node may run again. People only, no MCP twin.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/agent-question")]
    public static async Task<IResult> Dismiss(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(
            new DismissNodeQuestion(slug, id, request.Query["question"].FirstOrDefault(), request.Query["by"].FirstOrDefault() ?? "stoat-ui"),
            request.HttpContext.RequestAborted);
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        return result.Succeeded ? Results.Ok(new { dismissed = result.EventsAppended > 0 }) : Results.Conflict(new { errors = result.Errors });
    }

    /// <summary>A runner says how it handed a node's answer to the agent (stoat#230). The runner's, no MCP twin.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/agent-question/delivered")]
    public static async Task<IResult> Delivered(string slug, string id, AnswerDeliveredRequest request, IMessageBus bus, CancellationToken ct)
    {
        if (request.How is not ("resumed" or "prompt" or NodeQuestions.NodeDone))
            return Results.BadRequest(new { errors = new[] { $"'how' is resumed, prompt or {NodeQuestions.NodeDone}" } });

        var result = await bus.InvokeAsync<PlanCommandResult>(new DeliverNodeAnswer(slug, id, request.QuestionId, request.How, request.By ?? "stoat-runner"), ct);
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        return result.Succeeded ? Results.Ok(new { recorded = result.EventsAppended > 0 }) : Results.Conflict(new { errors = result.Errors });
    }
}

/// <summary>What a runner records when an agent's attempt ends on words for a person (stoat#230).</summary>
/// <param name="Needs">The marking of a claim's question the runner carries to the plan as its agent exits (stoat#264); left out, the lead's
/// while one is alive, else a person's.</param>
public record RaiseAgentQuestionRequest(
    string Agent, string Text, bool Asked, string? Session = null, string? Worktree = null, string? Host = null, string? Resume = null,
    string? Needs = null);

/// <summary>How a runner handed a node's answer to the agent (stoat#230): <c>resumed</c> or <c>prompt</c>, or <c>node-done</c> for one closed undelivered (stoat#258).</summary>
public record AnswerDeliveredRequest(string QuestionId, string How, string? By = null);
