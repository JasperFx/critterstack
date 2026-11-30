using Stoat.Coordination.Claims;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;

namespace Stoat.Coordination.Leads;

// A plan run's lead (stoat#120): the agent session that is the first responder for its workers' questions. Stoat records
// it and routes to it; it never depends on it. Whether the lead is alive is the session probe's answer, the same one the
// roster gives, never a timeout of its own, so a lead whose context filled up or whose terminal was closed stops being
// routed to the moment the probe sees it gone, and every question it was holding is a person's again.

/// <summary>Where an open question is waiting now (stoat#120).</summary>
public static class QuestionRoutes
{
    /// <summary>With the plan's live lead: marked <see cref="QuestionNeeds.Agent"/>, and the lead's session is alive.</summary>
    public const string Lead = "lead";

    /// <summary>With a person: marked <see cref="QuestionNeeds.Person"/>, escalated, or the plan has no live lead.</summary>
    public const string Person = "person";
}

/// <summary>The plan's lead as the page shows it: who, since when, and whether the probe sees its session alive.</summary>
public record PlanLeadView(string Session, string Agent, DateTimeOffset Since, bool Live, string? State);

/// <summary>An open question on one of a plan's live claims, and where it is waiting.</summary>
public record RoutedQuestion(string Plan, string Node, ClaimQuestion Question, string Route);

public static class QuestionRouting
{
    /// <summary>
    /// Alive is anything but stopped or unknown. An idle lead is between turns, with its person at the keyboard; a lead
    /// the probe cannot see at all (no session file on this box, no declaration) is NOT alive: a lead nobody can see
    /// answering is a question nobody answers.
    /// </summary>
    public static bool IsLive(PlanLead? lead, AgentSessionCache sessions)
        => lead is not null && sessions.Find(lead.Session)?.State is SessionStates.Running or SessionStates.Idle or SessionStates.AwaitingInput;

    public static PlanLeadView? View(PlanLead? lead, AgentSessionCache sessions)
        => lead is null ? null : new PlanLeadView(lead.Session, lead.Agent, lead.Since, IsLive(lead, sessions), sessions.Find(lead.Session)?.State);

    /// <summary>
    /// ⚠️ A question marked for an agent goes to the lead only while the lead is alive. A gone lead never leaves it
    /// unrouted (<c>a_lead_whose_session_is_gone_never_leaves_a_question_unrouted</c>): it is a person's at once.
    /// </summary>
    public static string RouteFor(ClaimQuestion question, PlanLead? lead, AgentSessionCache sessions)
        => question.Needs == QuestionNeeds.Agent && IsLive(lead, sessions) ? QuestionRoutes.Lead : QuestionRoutes.Person;

    /// <summary>What a question that does not say is marked: the lead's if the plan has a live one, else a person's.</summary>
    public static string DefaultNeeds(PlanLead? lead, AgentSessionCache sessions)
        => IsLive(lead, sessions) ? QuestionNeeds.Agent : QuestionNeeds.Person;

    /// <summary>Every open question on the active plans' live claims, with where each is waiting.</summary>
    public static IReadOnlyList<RoutedQuestion> Open(PlanRegistry plans, ObservationStores stores, DateTimeOffset now)
    {
        var routed = new List<RoutedQuestion>();
        foreach (var plan in plans.All().Where(x => x.Document is not null))
        {
            foreach (var claim in stores.Claims.Live(now).Where(x => x.Plan == plan.Slug).OrderBy(x => x.NodeId, StringComparer.Ordinal))
            {
                if (claim.OpenQuestionAt(now) is { } question)
                {
                    routed.Add(new RoutedQuestion(plan.Slug, claim.NodeId, question, RouteFor(question, plan.Document!.Lead, stores.Sessions)));
                }
            }

            // An exited agent's question kept on the plan (stoat#230), on a node with nothing parked on its claim.
            foreach (var (nodeId, kept) in plan.Document!.Questions.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                if (routed.Any(x => x.Plan == plan.Slug && x.Node == nodeId)) continue;
                if (NodeQuestions.Showing(kept, stores.Claims.Latest(plan.Slug, nodeId)) is not { } showing) continue;

                var question = showing.ToClaimQuestion();
                routed.Add(new RoutedQuestion(plan.Slug, nodeId, question, RouteFor(question, plan.Document.Lead, stores.Sessions)));
            }
        }

        return routed;
    }
}
