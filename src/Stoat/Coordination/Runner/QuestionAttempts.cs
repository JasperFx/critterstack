using Stoat.Coordination.Claims;
using Stoat.Coordination.Leads;

namespace Stoat.Coordination.Runner;

/// <summary>How a settled attempt counts (stoat#264).</summary>
public enum AttemptOutcome
{
    /// <summary>The evidence says it worked: its node is done, or an issue's PR is open.</summary>
    Succeeded,

    /// <summary>It spent an attempt and counts toward the consecutive-failure stop.</summary>
    Failed,

    /// <summary>It ended on a question waiting for a person: the attempt is given back, as a usage limit's is, and the node waits for the
    /// answer, which resumes the session (stoat#230).</summary>
    AwaitingPerson
}

/// <summary>
/// A question parks the node, not the attempt (stoat#264, request 6c of the critter-stack train): #5472 spent its budget on a question that
/// timed out twice, and 43 nodes waited. Pure; the runner gives the attempt back.
/// </summary>
public static class QuestionAttempts
{
    /// <summary>
    /// ⚠️ An attempt that ended with a person-routed question open, on its claim (carried to the plan as the agent exited) or kept on the plan
    /// (<c>NodeQuestionRaised</c>, an agent's "Question for a person:"), is never a failure
    /// (<c>an_attempt_that_ended_on_a_persons_question_is_never_counted_as_failed</c>). The node's own evidence still comes first.
    /// </summary>
    /// <param name="raisedRoute">Where a question this attempt ended on was routed when the runner raised it on the plan, or null.</param>
    public static AttemptOutcome Judge(RunnerNode node, string? raisedRoute = null)
    {
        if (ChapterRun.Succeeded(node)) return AttemptOutcome.Succeeded;
        return raisedRoute == QuestionRoutes.Person || HeldForPerson(node) ? AttemptOutcome.AwaitingPerson : AttemptOutcome.Failed;
    }

    /// <summary>The node holds an asked question kept on the plan, waiting on a person rather than the plan's live lead.</summary>
    public static bool HeldForPerson(RunnerNode node)
    {
        if (node.AgentQuestion is not { Asked: true, Open: true } question) return false;

        // The status routes the question it shows; a live claim's comes first, so otherwise it is read off the question's own marking.
        return node.QuestionSource == "runner"
            ? node.QuestionRoute == QuestionRoutes.Person
            : question.Needs == QuestionNeeds.Person;
    }

    /// <summary>Where a question the runner just raised on the plan waits: the server marks it for the lead only while one is alive.
    /// Kept only in the runner's memory (a server predating stoat#230), it is a person's callout.</summary>
    public static string RouteOfRaised(string? needs)
        => needs == QuestionNeeds.Agent ? QuestionRoutes.Lead : QuestionRoutes.Person;

    /// <summary>The words a claim's open question is carried to the plan with as its agent exits: the question, its options and the agent's
    /// recommended default, so a person answering from the plan sees what the agent asked.</summary>
    public static string CarriedText(string text, IReadOnlyList<string>? options, string? recommended)
    {
        var lines = new List<string> { text.Trim() };
        if (options is { Count: > 0 }) lines.Add($"Options: {string.Join(" | ", options)}");
        if (!string.IsNullOrWhiteSpace(recommended)) lines.Add($"Recommended: {recommended.Trim()}");
        return string.Join("\n", lines);
    }
}
