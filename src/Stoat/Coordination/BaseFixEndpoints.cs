using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination;

/// <summary>Who adds a base fix (stoat#260): a person (the default), or a runner, which says so with <paramref name="FromRunner"/> and signs
/// <c>runner:{agent}</c>.</summary>
public record BaseFixRequest(string? By = null, bool FromRunner = false);

/// <summary>What adding a base fix did: the fix node (<c>plan/node</c>), whether this call added it, and which nodes now wait on it.</summary>
public record BaseFixAnswer(string Node, bool Added, IReadOnlyList<string> Held);

/// <summary>
/// The fix node for a red default branch (stoat#260, design #248 3.3-3.4). A runner in the red repository adds it on its own; with no runner
/// up, the <c>fix-base</c> need's button adds the same node as a person. Over MCP only the plan's live lead relays a person's
/// (<c>propose_base_fix</c>, stoat#244). Either way it is unbound, manual review and waits for a person's go-ahead.
/// </summary>
public static class BaseFixEndpoints
{
    /// <summary>Add the fix for the red <paramref name="id"/>'s merge began, or answer the one that exists.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/base-fix")]
    public static async Task<IResult> Propose(
        string slug, string id, BaseFixRequest request, IMessageBus bus, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var (answer, errors, notFound) = await ProposeAsync(bus, plans, observations, slug, id,
            string.IsNullOrWhiteSpace(request.By) ? PersonWord.Anonymous : request.By.Trim(), request.FromRunner, null, ct);
        if (answer is not null) return Results.Ok(answer);
        return notFound ? Results.NotFound(new { errors }) : Results.BadRequest(new { errors });
    }

    /// <summary>A runner takes back its own untouched proposal once the branch is green another way: <c>?by=runner:{agent}&amp;why=…</c>.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/base-fix")]
    public static async Task<IResult> Withdraw(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawBaseFix(slug, id, request.Query["why"].FirstOrDefault() ?? "its branch is green again", request.Query["by"].FirstOrDefault() ?? PersonWord.Anonymous),
            request.HttpContext.RequestAborted);
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        return result.Succeeded ? Results.Ok(new { changed = result.EventsAppended > 0 }) : Results.BadRequest(new { errors = result.Errors });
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
