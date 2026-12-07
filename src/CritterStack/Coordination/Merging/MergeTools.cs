using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;

namespace CritterStack.Coordination.Merging;

/// <summary>
/// Merge-when-green over MCP (critterstack#39): an agent asks critterstack to merge a node's PR once it is green, instead of running its own
/// watcher on the event stream and calling <c>gh pr merge</c> itself. Only for a node a person set to merge-on-green.
/// </summary>
[McpServerToolType]
public class MergeTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [McpServerTool(Name = "request_merge")]
    [Description(
        "Ask critterstack to merge a node's PR once it is green, so you need no watcher of your own. Accepted only for a node a person " +
        "set to merge-on-green. critterstack merges when every check on the PR's head is green (a check its repository lets be cancelled " +
        "counts), it is mergeable and not a draft, nobody asked for changes, every dependency of the node is done and no upstream PR in the " +
        "merge order is open; then it merges exactly that head with the repository's declared method (declare_repository_merge_method, " +
        "a merge commit by default) through `gh pr merge` with this machine's user. A new push does not cancel the request: it waits " +
        "for the new head to go green. Anything it cannot get past stops the request and becomes a person's need; it never retries. " +
        "The event stream says merge-requested, merged and merge-refused; get_node and plan_status carry the node's mergeRequest with " +
        "what it waits for. Asking again for an open request records nothing.")]
    public static async Task<string> RequestMerge(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node whose PR to merge.")] string node,
        [Description("Your agent identity.")] string agent,
        [Description("Your session id, $CLAUDE_CODE_SESSION_ID.")] string? session = null,
        [Description("The PR number, when the node has more than one open PR.")] int? pr = null,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<MergeRequestResult>(new Merging.RequestMerge(plan, node, pr, agent, session), cancellationToken);
        return await answerAsync(result, plan, node, plans, observations, cancellationToken);
    }

    [McpServerTool(Name = "withdraw_merge_request")]
    [Description("Take back a merge request that has not merged yet: critterstack will not merge the node's PR. Refused while the merge is running.")]
    public static async Task<string> WithdrawMergeRequest(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node.")] string node,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<MergeRequestResult>(new Merging.WithdrawMergeRequest(plan, node, agent), cancellationToken);
        return await answerAsync(result, plan, node, plans, observations, cancellationToken);
    }

    /// <summary>What was recorded and the request as the node's status now carries it, with what it waits for.</summary>
    internal static async Task<string> answerAsync(MergeRequestResult result, string plan, string node, IPlanReader plans,
        IObservationReader observations, CancellationToken ct)
    {
        if (!result.Succeeded) return JsonSerializer.Serialize(new { error = result.NotFound ? "not found" : "refused", errors = result.Errors }, jsonOptions);

        var view = await MergeRequestViews.ForAsync(plan, node, plans, observations, ct);
        return JsonSerializer.Serialize(new { recorded = result.Recorded, mergeRequest = view ?? (result.Record is { } r ? MergeRequestView.Of(r) : null) },
            jsonOptions);
    }
}

/// <summary>One node's merge request as its status carries it.</summary>
public static class MergeRequestViews
{
    public static async Task<MergeRequestView?> ForAsync(string plan, string node, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        if (registry.Find(plan) is not { IsValid: true }) return null;
        return PlanStatus.ForAll(registry, await observations.LoadAsync(ct)).GetValueOrDefault(plan)?.Nodes.FirstOrDefault(x => x.Id == node)?.MergeRequest;
    }
}
