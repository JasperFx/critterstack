using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Merging;

/// <summary>A merge request over REST: who asks, their session, and the PR when the node has several open.</summary>
public record MergeRequestBody(string? By = null, string? Session = null, int? Pr = null);

/// <summary>Whether the request or withdrawal was recorded, and the node's merge request as it now stands.</summary>
public record MergeRequestAnswer(bool Recorded, MergeRequestView? MergeRequest);

/// <summary>200 with the merge request, 404 for no such plan or node, 400 refused.</summary>
public union MergeRequestOutcome(MergeRequestAnswer, NotFoundErrors, BadRequestErrors);

/// <summary>
/// Merge-when-green over REST (critterstack#39), twins of <c>request_merge</c> and <c>withdraw_merge_request</c>: a supervisor or a script
/// asks critterstack to merge a merge-on-green node's PR once it is green, or takes that back.
/// </summary>
public static class MergeEndpoints
{
    [WolverinePost("/api/plans/{slug}/nodes/{id}/merge-request")]
    public static async Task<MergeRequestOutcome> Request(string slug, string id, MergeRequestBody body, IMessageBus bus, IPlanReader plans,
        IObservationReader observations, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<MergeRequestResult>(new RequestMerge(slug, id, body.Pr, body.By ?? PersonWord.Anonymous, body.Session), ct);
        return await answerAsync(result, slug, id, plans, observations, ct);
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}/merge-request")]
    public static async Task<MergeRequestOutcome> Withdraw(string slug, string id, HttpRequest request, IMessageBus bus, IPlanReader plans,
        IObservationReader observations)
    {
        var by = (await PersonWord.ReadAsync(request)).By!;
        var result = await bus.InvokeAsync<MergeRequestResult>(new WithdrawMergeRequest(slug, id, by), request.HttpContext.RequestAborted);
        return await answerAsync(result, slug, id, plans, observations, request.HttpContext.RequestAborted);
    }

    private static async Task<MergeRequestOutcome> answerAsync(MergeRequestResult result, string slug, string id, IPlanReader plans,
        IObservationReader observations, CancellationToken ct)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);

        var view = await MergeRequestViews.ForAsync(slug, id, plans, observations, ct);
        return new MergeRequestAnswer(result.Recorded, view ?? (result.Record is { } r ? MergeRequestView.Of(r) : null));
    }
}
