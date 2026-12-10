using Microsoft.AspNetCore.Http;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Observations;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Plans;

/// <summary>One line of a node's conversation with its agents.</summary>
/// <param name="Role"><c>agent</c>, <c>person</c> or <c>lead</c>: whose words they are.</param>
/// <param name="Kind"><c>asked</c>, <c>answered</c>, <c>escalated</c> or <c>stopped-waiting</c>.</param>
public record ConversationEntry(DateTimeOffset At, string Who, string Role, string Kind, string Text);

/// <summary>What is waiting on an answer on the node now, if anything: the question an agent is parked on in
/// <c>ask_person</c>, answered on its claim.</summary>
public record WaitingQuestion(
    string? QuestionId, string Text, IReadOnlyList<string> Options, string? Recommended, string? Agent,
    DateTimeOffset? AskedAt, string? Route, DateTimeOffset? TimedOutAt);

/// <summary>What a person needs beside the question: who holds the node and what it last said.</summary>
public record ConversationContext(string? ClaimedBy, string? Note, string? Session, string? Link);

public record NodeConversationView(
    string Plan, string Node, string Title, WaitingQuestion? Waiting, ConversationContext Context,
    IReadOnlyList<ConversationEntry> Entries);

/// <summary>A person's reply in the chat.</summary>
public record ConversationReplyRequest(string Text, string? By);

/// <summary>
/// One conversation per node between a person and its agents: what they asked and who answered. Built from the
/// claim stream's questions, so it outlives any one claim. Pure in <see cref="Build"/>; the endpoints only read and send.
/// </summary>
/// <remarks>
/// A reply goes to the agent parked in <c>ask_person</c>, on its claim. A cloud agent asks through
/// <c>ask_person</c> or the REST twin like any other.
/// </remarks>
public static class NodeConversation
{
    public static NodeConversationView Build(string plan, PlanNode node, NodeStatusView? status, IReadOnlyList<TimelineEvent> claimEvents)
    {
        var entries = new List<ConversationEntry>();
        foreach (var e in claimEvents)
        {
            switch (e.Data)
            {
                case QuestionAsked x:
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

        var waiting = status?.Question is { } open
            ? new WaitingQuestion(open.Id, open.Text, open.Options, open.Recommended, open.Agent, open.AskedAt, status.QuestionRoute, open.TimedOutAt)
            : null;

        var context = new ConversationContext(status?.ClaimedBy, status?.Note, status?.ClaimSession, status?.ClaimLink);

        return new NodeConversationView(plan, node.Id, node.Title, waiting, context, entries.OrderBy(x => x.At).ToList());
    }
}

/// <summary>Where a person's reply went (<c>claim</c>: the agent parked on the claim's question) and the question it answered.</summary>
public record ConversationReplySent(string Sent, string QuestionId);

/// <summary>The node's conversation, or 404 for no such node.</summary>
public union NodeConversationOutcome(NodeConversationView, NotFoundErrors);

/// <summary>200 when the reply reached the agent; 400 for no text, 404 for no such node, 409 when nothing is waiting.</summary>
public union ConversationReplyOutcome(ConversationReplySent, BadRequestErrors, NotFoundErrors, ConflictErrors);

/// <summary>
/// The chat's endpoints, under <c>/api/plans</c>.
/// A person's: an agent answers through <c>answer_question</c>, which keeps the lead's rules.
/// </summary>
public static class ConversationEndpoints
{
    [WolverineGet("/api/plans/{slug}/nodes/{id}/conversation")]
    public static async Task<NodeConversationOutcome> Read(
        string slug, string id, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store, CancellationToken ct)
    {
        var registered = (await plans.LoadAsync(ct)).Find(slug);
        if (registered?.Document?.FindNode(id) is not { } node) return new NotFoundErrors($"plan '{slug}' has no node '{id}'");

        var status = PlanStatus.For(registered, await observations.LoadAsync(ct)).Nodes.FirstOrDefault(x => x.Id == id);
        await using var session = store.QuerySession();
        var claim = (await session.Events.FetchStreamAsync(NodeClaim.KeyFor(slug, id), token: ct)).Select(e => new TimelineEvent(e.Data, e.Timestamp)).ToList();

        return NodeConversation.Build(slug, node, status, claim);
    }

    /// <summary>A person's reply to the agent parked on the claim's question. 409 when nothing is waiting.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/conversation")]
    public static async Task<ConversationReplyOutcome> Reply(
        string slug, string id, ConversationReplyRequest request, IPlanReader plans, IObservationReader observations, IMessageBus bus,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text)) return new BadRequestErrors("a reply needs some text");
        var by = string.IsNullOrWhiteSpace(request.By) ? "critterstack-ui" : request.By.Trim();

        var registered = (await plans.LoadAsync(ct)).Find(slug);
        if (registered?.Document?.FindNode(id) is null) return new NotFoundErrors($"plan '{slug}' has no node '{id}'");

        // An agent parked in ask_person: a person answers whichever way it is routed.
        if ((await observations.LoadAsync(ct)).Claims.Find(slug, id)?.OpenQuestionAt(DateTimeOffset.UtcNow) is not { } open)
            return new ConflictErrors($"nothing on '{slug}/{id}' is waiting for an answer: no agent is parked on a question");

        var answered = await bus.InvokeAsync<ClaimQuestionResult>(new Claims.AnswerQuestion(NodeClaim.KeyFor(slug, id), open.Id, request.Text, by), ct);
        return answered.Succeeded
            ? new ConversationReplySent("claim", open.Id)
            : new ConflictErrors(answered.Errors);
    }
}
