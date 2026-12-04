using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Leads;

/// <summary>
/// Who may relay a person's decision over MCP (decided 2026-11-09, reversing the earlier "a lead holds no checkpoint"
/// on purpose): the plan's declared lead (<c>lead_plan</c>), while it is alive (the session probe's word when it sees the session, else heard from lately), the same liveness
/// <see cref="QuestionRouting.IsLive"/> routes questions by. Nobody else: an undeclared agent, a worker, another plan's lead and a
/// lead whose session is gone are all refused, so a person's checkpoint is still a person's, applied by the one agent they are
/// talking to. The decision is recorded as the person's (<c>By</c>) with the lead beside it (<see cref="IRelayedDecision.RelayedBy"/>).
/// </summary>
/// <remarks>
/// ⚠️ A lead never decides a checkpoint on a node it holds itself: a worker still cannot merge or accept its own node, and a lead
/// holding a claim is that node's worker (<c>a_lead_never_relays_a_decision_on_a_node_it_holds_itself</c>).
/// </remarks>
public static class LeadRelay
{
    /// <summary>Why <paramref name="session"/> may not relay a person's decision on <paramref name="plan"/> now, or null when it may. Pure.</summary>
    /// <param name="nodes">The nodes the decision is about, none for one about the plan or a repository.</param>
    public static string? WhyNot(
        PlanDocument? document, string plan, string? agent, string? session, string? relayFor, IEnumerable<string> nodes,
        ObservationStores stores, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(agent) || string.IsNullOrWhiteSpace(session))
            return "'agent' and 'session' ($CLAUDE_CODE_SESSION_ID) are required: only the plan's live lead relays a person's decision";
        if (string.IsNullOrWhiteSpace(relayFor))
            return "name the person whose decision this is in relayFor: a lead relays a person's word and holds no checkpoint of its own";
        if (string.Equals(relayFor.Trim(), agent.Trim(), StringComparison.OrdinalIgnoreCase))
            return $"relayFor names the person whose decision this is, not you ({agent.Trim()})";
        if (document is null) return $"no plan '{plan}' — list_plans shows what exists";
        if (document.Lead is not { } lead)
            return $"plan '{plan}' has no lead: only the plan's live lead (lead_plan) relays a person's decision; anyone else asks the person to use the plan page";
        if (lead.Session != session.Trim())
            return $"plan '{plan}' is led by {lead.Agent} (session {lead.Session}), not you: only the plan's live lead relays a person's decision";
        if (!QuestionRouting.IsLive(lead, stores.Leads, stores.Sessions, now))
            return $"critterstack neither sees session {lead.Session} alive nor has heard from it lately, so it cannot act as the plan's lead: a person does this from the plan page";

        foreach (var node in nodes)
        {
            if (stores.Claims.Latest(plan, node) is { } claim && claim.IsLiveAt(now)
                && (claim.Session == lead.Session || string.Equals(claim.Agent, agent.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return $"you hold the claim on '{plan}/{node}': a node's own agent never decides its checkpoints, so a person does this one";
            }
        }

        return null;
    }

    public static async Task<string?> WhyNotAsync(
        IPlanReader plans, IObservationReader observations, string plan, string? agent, string? session, string? relayFor,
        IEnumerable<string> nodes, CancellationToken ct)
    {
        var document = (await plans.LoadAsync(ct)).Find(plan)?.Document;
        var stores = await observations.LoadAsync(ct);
        var now = DateTimeOffset.UtcNow;
        // A relay is a call from the lead's session: it says the lead is there.
        stores.Leads.Heard(session, now);
        return WhyNot(document, plan, agent, session, relayFor, nodes, stores, now);
    }

    /// <summary>
    /// A repository's controls (CI off, a gate standing in, a session limit) are relayed by the lead of a plan that touches it: one of
    /// its nodes names it, or its <c>repos:</c> does. Case never splits a repository.
    /// </summary>
    public static bool Touches(PlanDocument document, string repository)
        => document.Nodes.Any(x => string.Equals(x.Repo, repository, StringComparison.OrdinalIgnoreCase))
           || document.Repos.Values.Any(x => string.Equals(x, repository, StringComparison.OrdinalIgnoreCase));
}
