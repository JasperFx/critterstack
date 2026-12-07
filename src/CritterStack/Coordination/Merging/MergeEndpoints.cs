using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Merging;

/// <summary>A merge request over REST: who asks, their session, and the PR when the node has several open.</summary>
public record MergeRequestBody(string? By = null, string? Session = null, int? Pr = null);

/// <summary>
/// Merge-when-green over REST (critterstack#39), twins of <c>request_merge</c> and <c>withdraw_merge_request</c>: a supervisor or a script
/// asks critterstack to merge a merge-on-green node's PR once it is green, or takes that back.
/// </summary>
public static class MergeEndpoints
{
    [WolverinePost("/api/plans/{slug}/nodes/{id}/merge-request")]
    public static async Task<IResult> Request(string slug, string id, MergeRequestBody body, IMessageBus bus, IPlanReader plans,
        IObservationReader observations, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<MergeRequestResult>(new RequestMerge(slug, id, body.Pr, body.By ?? PersonWord.Anonymous, body.Session), ct);
        return await answerAsync(result, slug, id, plans, observations, ct);
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}/merge-request")]
    public static async Task<IResult> Withdraw(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus, IPlanReader plans,
        IObservationReader observations)
    {
        var by = (await PersonWord.ReadAsync(request)).By!;
        var result = await bus.InvokeAsync<MergeRequestResult>(new WithdrawMergeRequest(slug, id, by), request.HttpContext.RequestAborted);
        return await answerAsync(result, slug, id, plans, observations, request.HttpContext.RequestAborted);
    }

    private static async Task<IResult> answerAsync(MergeRequestResult result, string slug, string id, IPlanReader plans,
        IObservationReader observations, CancellationToken ct)
    {
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });

        var view = await MergeRequestViews.ForAsync(slug, id, plans, observations, ct);
        return Results.Ok(new { recorded = result.Recorded, mergeRequest = view ?? (result.Record is { } r ? MergeRequestView.Of(r) : null) });
    }
}
