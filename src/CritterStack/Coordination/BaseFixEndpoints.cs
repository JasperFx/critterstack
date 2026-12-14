using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination;

/// <summary>Who adds a base fix.</summary>
public record BaseFixRequest(string? By = null);

/// <summary>What adding a base fix did: the fix node (<c>plan/node</c>), whether this call added it, and which nodes now wait on it.</summary>
public record BaseFixAnswer(string Node, bool Added, IReadOnlyList<string> Held);

/// <summary>200 with the fix node, 404 for no such plan, 400 when there is no red to fix.</summary>
public union BaseFixOutcome(BaseFixAnswer, ProblemDetails);

/// <summary>
/// The fix node for a red default branch. The <c>fix-base</c> need's button adds it as a person; over MCP only the plan's live
/// lead relays a person's (<c>propose_base_fix</c>). Either way it is unbound and manual review: a person files and binds its issue.
/// </summary>
public static class BaseFixEndpoints
{
    /// <summary>Add the fix for the red <paramref name="id"/>'s merge began, or answer the one that exists.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/base-fix")]
    public static async Task<BaseFixOutcome> Propose(
        string slug, string id, BaseFixRequest request, IMessageBus bus, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var (answer, errors, notFound) = await ProposeAsync(bus, plans, observations, slug, id,
            string.IsNullOrWhiteSpace(request.By) ? PersonWord.Anonymous : request.By.Trim(), false, null, ct);
        if (answer is not null) return answer;
        return notFound ? Refusals.NotFound(errors) : Refusals.BadRequest(errors);
    }

    /// <summary>The proposal, from the plan's status as it stands: what the endpoint and the lead's relay both send.</summary>
    public static async Task<(BaseFixAnswer? Answer, IReadOnlyList<string> Errors, bool NotFound)> ProposeAsync(
        IMessageBus bus, IPlanReader plans, IObservationReader observations, string slug, string id, string by, bool fromAgent, string? relayedBy,
        CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        if (registry.Find(slug) is not { IsValid: true }) return (null, [$"no plan '{slug}' — list_plans shows what exists"], true);

        var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[slug];
        var proposal = BaseFixes.Propose(status, id, by, fromAgent, relayedBy);
        if (proposal.Existing is { } existing) return (new BaseFixAnswer(existing, false, []), [], false);
        if (proposal.Command is not { } command) return (null, [proposal.Refusal!], false);

        var result = await bus.InvokeAsync<PlanCommandResult>(command, ct);
        if (!result.Succeeded) return (null, result.Errors, result.NotFound);

        if (result.EventsAppended > 0) return (new BaseFixAnswer(PlanRefs.Qualify(slug, command.Node.Id!), true, command.Hold), [], false);

        // Another proposal for the same red landed first: answer that one.
        var again = PlanStatus.ForAll(await plans.LoadAsync(ct), await observations.LoadAsync(ct))[slug];
        return (new BaseFixAnswer(again.Nodes.FirstOrDefault(x => x.Id == id)?.BrokeBase?.FixNode ?? PlanRefs.Qualify(slug, command.Node.Id!), false, []),
            [], false);
    }
}
