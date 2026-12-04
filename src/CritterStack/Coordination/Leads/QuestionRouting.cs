using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;

using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Leads;

// A plan run's lead: the agent session that is the first responder for its workers' questions. critterstack records
// it and routes to it; it never depends on it. Whether the lead is alive: the session probe's answer when it has one (so a lead
// whose context filled up or whose terminal was closed stops being routed to the moment the probe sees it gone), else whether it
// was heard from lately (LeadPresence: a lead on another machine or in the cloud, which no probe here sees). A lead that is not
// alive leaves every question it was holding to a person.

/// <summary>Where an open question is waiting now.</summary>
public static class QuestionRoutes
{
    /// <summary>With the plan's live lead: marked <see cref="QuestionNeeds.Agent"/>, and the lead's session is alive.</summary>
    public const string Lead = "lead";

    /// <summary>With a person: marked <see cref="QuestionNeeds.Person"/>, escalated, or the plan has no live lead.</summary>
    public const string Person = "person";
}

/// <summary>The plan's lead as the page shows it: who, since when, whether it is alive, when it last called, and what the
/// session probe sees of its session (running, idle, awaiting-input, stopped), or null when it sees nothing.</summary>
public record PlanLeadView(string Session, string Agent, DateTimeOffset Since, bool Live, DateTimeOffset? HeardAt, string? State = null);

/// <summary>An open question on one of a plan's live claims, and where it is waiting.</summary>
public record RoutedQuestion(string Plan, string Node, ClaimQuestion Question, string Route);

public static class QuestionRouting
{
    /// <summary>
    /// Alive: the session probe's word when it sees the lead's session (running, idle between turns with its person at the
    /// keyboard, or awaiting input; stopped is gone, whatever it said last), else heard from within <see cref="LeadPresence.Window"/>.
    /// A lead neither seen nor heard from since this process started is NOT alive: a lead nobody can see or hear answering is a
    /// question nobody answers.
    /// </summary>
    public static bool IsLive(PlanLead? lead, LeadPresence leads, AgentSessionCache sessions, DateTimeOffset now)
    {
        if (lead is null) return false;
        if (sessions.Find(lead.Session)?.State is { } state && state != SessionStates.Unknown) return SessionStates.IsAlive(state);
        return leads.IsAlive(lead.Session, now);
    }

    public static bool IsLive(PlanLead? lead, ObservationStores stores) => IsLive(lead, stores.Leads, stores.Sessions, DateTimeOffset.UtcNow);

    public static PlanLeadView? View(PlanLead? lead, ObservationStores stores)
        => lead is null
            ? null
            : new PlanLeadView(lead.Session, lead.Agent, lead.Since, IsLive(lead, stores), stores.Leads.LastHeard(lead.Session),
                stores.Sessions.Find(lead.Session)?.State);

    /// <summary>
    /// ⚠️ A question marked for an agent goes to the lead only while the lead is alive. A gone lead never leaves it
    /// unrouted (<c>a_lead_whose_session_is_gone_never_leaves_a_question_unrouted</c>): it is a person's at once.
    /// </summary>
    public static string RouteFor(ClaimQuestion question, PlanLead? lead, ObservationStores stores)
        => question.Needs == QuestionNeeds.Agent && IsLive(lead, stores) ? QuestionRoutes.Lead : QuestionRoutes.Person;

    /// <summary>What a question that does not say is marked: the lead's if the plan has a live one, else a person's.</summary>
    public static string DefaultNeeds(PlanLead? lead, ObservationStores stores)
        => IsLive(lead, stores) ? QuestionNeeds.Agent : QuestionNeeds.Person;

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
                    routed.Add(new RoutedQuestion(plan.Slug, claim.NodeId, question, RouteFor(question, plan.Document!.Lead, stores)));
                }
            }
        }

        return routed;
    }
}
