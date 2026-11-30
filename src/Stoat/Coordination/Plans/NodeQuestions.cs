using Stoat.Coordination.Claims;

namespace Stoat.Coordination.Plans;

/// <summary>
/// A node's question from an agent's final message (stoat#230), as the plan keeps it: what the agent said, whether it asked in the
/// agreed form, what resumes it, and how it ended. Replaced by the node's next one.
/// </summary>
/// <param name="Asked">A question in the agreed form (<c>Question for a person:</c>, stoat#115). False for an agent's closing words on a
/// node that did not go done: shown, never holding the node.</param>
/// <param name="Agent">The runner identity that recorded it on the agent's behalf.</param>
/// <param name="Resume">The command that resumes the agent in its own context (stoat#113), when the launcher can.</param>
/// <param name="Needs"><see cref="QuestionNeeds.Agent"/> or <see cref="QuestionNeeds.Person"/>, settled when raised (stoat#120).</param>
public record NodeQuestion(
    string Id, string NodeId, string Text, bool Asked, string Agent, string? Session, string? Worktree, string? Host, string? Resume,
    string Needs, DateTimeOffset At)
{
    public string? Answer { get; init; }
    public string? AnsweredBy { get; init; }
    public DateTimeOffset? AnsweredAt { get; init; }
    public bool AnsweredByLead { get; init; }
    public string? EscalatedBy { get; init; }
    public string? EscalationReason { get; init; }
    public string? DismissedBy { get; init; }
    public DateTimeOffset? DismissedAt { get; init; }

    /// <summary><c>resumed</c> or <c>prompt</c>: how the answer reached the agent; <c>node-done</c>: closed undelivered (stoat#258).</summary>
    public string? DeliveredHow { get; init; }

    public DateTimeOffset? DeliveredAt { get; init; }

    /// <summary>Dismissed, or its answer delivered: nothing more happens with it.</summary>
    public bool Closed => DismissedAt is not null || DeliveredAt is not null;

    /// <summary>Waiting on an answer.</summary>
    public bool Open => Answer is null && !Closed;

    /// <summary>Answered, and the answer not yet handed to an agent: a runner's to deliver.</summary>
    public bool AwaitingDelivery => Answer is not null && !Closed;

    /// <summary>The shape every surface already reads a question in (stoat#114, #120), so the card, the strip, the ⚑ queue, the lead's
    /// <c>await_questions</c> and the notifications read a node's question the way they read a claim's.</summary>
    public ClaimQuestion ToClaimQuestion() => new(Id, Text, [], Agent, Session, At, Answer, AnsweredBy, AnsweredAt)
    {
        Needs = Needs, EscalatedBy = EscalatedBy, EscalationReason = EscalationReason, AnsweredByLead = AnsweredByLead
    };
}

/// <summary>How a runner hands a node's answer to its agent (stoat#230).</summary>
public enum AnswerDelivery
{
    /// <summary>Resume the agent's own session in its worktree with the answer.</summary>
    Resume,

    /// <summary>The session cannot be resumed here: the node's next attempt carries the question and answer in its prompt.</summary>
    Prompt,

    /// <summary>The node is done (stoat#258): there is no agent to hand it to and no next attempt, so the answer is closed
    /// undelivered, said once, never retried.</summary>
    None
}

/// <summary>The rules for a node's question, pure (stoat#230).</summary>
public static class NodeQuestions
{
    /// <summary>
    /// The question a node shows, or null. An open asked question stands until it is answered or dismissed. Unasked closing
    /// words describe the attempt they ended, so a newer claim on the node (a new attempt, by anyone) retires them: before the
    /// store kept them, a new attempt cleared them from the runner's memory, and this keeps that rule.
    /// </summary>
    public static NodeQuestion? Showing(NodeQuestion? question, NodeClaim? latestClaim)
    {
        if (question is not { Open: true }) return null;
        if (question.Asked) return question;
        return latestClaim is { } claim && claim.ClaimedAt > question.At ? null : question;
    }

    /// <summary>
    /// ⚠️ An asked question holds its node until it is answered or dismissed
    /// (<c>a_node_holding_an_unanswered_question_is_never_relaunched</c>): a new attempt would start without what the agent
    /// needed, which is how a question turned into "gave up" before stoat#115. Closing words never hold.
    /// </summary>
    public static bool Holds(NodeQuestion? question) => question is { Asked: true, Open: true };

    /// <summary>
    /// How a runner on <paramref name="host"/> delivers an answer: resume the agent's own session when it is this machine's, the
    /// launcher can resume and the worktree is still there; otherwise the next attempt's prompt carries it.
    /// </summary>
    /// <remarks>
    /// ⚠️ Nothing at all for a node that is done (stoat#258, <c>an_answer_for_a_done_node_is_never_redelivered_forever</c>): a
    /// done node takes no claim, so a resume was refused every poll (3,677 times for one answer overnight), and it has no next
    /// attempt for a prompt to ride.
    /// </remarks>
    public static AnswerDelivery Delivery(NodeQuestion question, string host, bool canResume, Func<string, bool> worktreeExists,
        bool nodeDone = false)
        => nodeDone
            ? AnswerDelivery.None
            : canResume && question.Session is { Length: > 0 } && question.Worktree is { Length: > 0 } worktree
              && string.Equals(question.Host, host, StringComparison.OrdinalIgnoreCase) && worktreeExists(worktree)
                ? AnswerDelivery.Resume
                : AnswerDelivery.Prompt;

    /// <summary>How a runner records an answer closed undelivered because its node is done (stoat#258).</summary>
    public const string NodeDone = "node-done";

    /// <summary>What a new attempt's prompt says when the previous agent's session could not take the answer.</summary>
    public static string PromptSection(NodeQuestion question)
        => $"""
            The previous attempt on this node ended on a question for a person, and it was answered. Its session could not be resumed,
            so you start fresh with both:
            <question>
            {question.Text}
            </question>
            {question.AnsweredBy ?? "A person"} answered:
            <answer>
            {question.Answer}
            </answer>
            """;
}
