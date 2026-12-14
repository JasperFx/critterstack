using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Security;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.Coordination;

// REST bodies for the work loop. Every one carries `agent` because a claim is somebody's;
// `session` is the Claude Code session id ($CLAUDE_CODE_SESSION_ID) that makes a dead claim
// explainable on the roster; leaseMinutes defaults to the claim model's 30 and clamps to 240.

/// <param name="Where"><c>cloud</c> for a cloud agent, whose lease it renews itself through <c>report</c>.</param>
/// <param name="Link">A cloud agent's session page, shown on the card.</param>
public record ClaimNodeRequest(string Agent, double? LeaseMinutes = null, string? Session = null, string? Where = null, string? Link = null, string? Repository = null);

/// <param name="Pr">The pull request the holder opened for an issue node, in its repository: linked however its body is worded.</param>
public record ReportNodeRequest(string Agent, string? Note = null, double? LeaseMinutes = null, string? Session = null, string? Link = null,
    IReadOnlyList<string>? LeftOut = null, int? ScopeDone = null, int? ScopeTotal = null, int? Pr = null);

/// <summary>A PR to link to an issue node. <c>Repo</c> left out is the node's.</summary>
public record LinkPrRequest(int Number, string? Repo = null, string? Url = null, string? By = null);

public record ReleaseNodeRequest(string Agent);

/// <summary>Who, a person, is making a decision on a node: accepting partial work, marking their node done.</summary>
public record PersonRequest(string? By);

/// <summary>The pin-bump PR a consume node rides.</summary>
public record BumpPrRequest(string Repo, int Number, string Url, string? By);

/// <summary>How a node's PR lands: <c>manual-review</c> or <c>merge-on-green</c>.</summary>
public record NodeMergePolicyRequest(string Merge, string? By);

/// <summary>The holder's steps, each { id, title, gate?, runTag? }.</summary>
public record DeclareNodeStepsRequest(string Agent, IReadOnlyList<ClaimStepSpec> Steps);

public record ReportNodeStepRequest(string Agent, string State, string? Note = null, int? ExitCode = null);

/// <summary>The holder asks a person something. The REST twin does not park: poll the node, or use ask_person.</summary>
public record AskPersonRequest(string Agent, string Text, IReadOnlyList<string>? Options = null, string? Session = null, string? Needs = null,
    string? Recommended = null);

/// <summary>A person's answer to a question.</summary>
public record AnswerQuestionRequest(string Answer, string? By);

/// <summary>One ready node across plans — <c>Node.Plan</c> names the home plan.</summary>
public record ReadyView(IReadOnlyList<NodeStatusView> Ready);

/// <summary>A claim taken or renewed: until when, the node, and a warning when its dependencies may not be done.</summary>
public record ClaimGranted(bool Claimed, DateTimeOffset ExpiresAt, NodeStatusView Node, string? ReadyWarning);

/// <summary>
/// 409 on a claim: another agent's live lease (<c>heldBy</c>, <c>heldUntil</c>), a machine resource held (<c>held</c>, <c>reason</c>),
/// or a plan registered with errors (<c>errors</c>). Each says only its own fields, as each said before as its own object.
/// </summary>
[ProducesResponseType(StatusCodes.Status409Conflict)]
public record ClaimConflict(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Errors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Claimed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Held = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HeldBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? HeldUntil = null);

/// <summary>A report taken: the renewed lease, the gate running on the node, and whether the PR it named was linked
/// (<c>prErrors</c> saying why not, left out when it was or none was named).</summary>
public record NodeReported(bool Reported, DateTimeOffset ExpiresAt, string? GateRunning, bool? PrLinked,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? PrErrors = null);

/// <summary>The holder's steps as they now stand, and whether the call recorded anything.</summary>
public record StepsRecorded(bool Recorded, IReadOnlyList<ClaimStep> Steps);

/// <summary>A question asked or answered, and whether the call recorded anything.</summary>
public record QuestionRecorded(bool Recorded, ClaimQuestion? Question);

/// <summary>A claim released, and the gate still running on the node.</summary>
public record ClaimReleaseAnswer(bool Released, string? GateRunning);

/// <summary>The ready set, or 404 for a plan that is not here (or not valid).</summary>
public union ReadyOutcome(ReadyView, NotFoundErrors);

/// <summary>A claim: 200 granted, 400 refused, 404 for no such plan or node, 409 held by someone else.</summary>
public union ClaimOutcome(ClaimGranted, BadRequestErrors, NotFoundErrors, ClaimConflict);

/// <summary>A report: 200 taken, 400 refused, 409 when the caller holds no live claim.</summary>
public union ReportOutcome(NodeReported, BadRequestErrors, ConflictErrors);

/// <summary>Steps declared or reported: 200, 409 for a node the caller does not hold, 400 for a step command that could not be read.</summary>
public union StepsOutcome(StepsRecorded, ConflictErrors, BadRequestErrors);

/// <summary>A question asked or answered: 200, or 409 with why not.</summary>
public union QuestionOutcome(QuestionRecorded, ConflictErrors);

/// <summary>A release: 200, 400 refused, 409 when the caller holds no live claim.</summary>
public union ReleaseOutcome(ClaimReleaseAnswer, BadRequestErrors, ConflictErrors);

/// <summary>
/// REST twins of the MCP work loop: next-ready / claim / report / release for an
/// agent that can reach the HTTP API but has no MCP client — without these, such an agent can
/// author and observe plans yet works UNCLAIMED, and the board's claims column lies by
/// omission. Same commands, same handlers, same lease semantics as the tools; the endpoints
/// only relay.
/// </summary>
public static class ClaimEndpoints
{
    private static readonly TimeSpan defaultLease = NodeClaim.DefaultLease;

    /// <summary>Ready work across every plan (or one, with <c>?plan=</c>), sorted by leverage —
    /// the REST twin of next_ready_nodes. Each entry carries claimedBy when someone holds it.</summary>
    [WolverineGet("/api/plans/ready")]
    public static async Task<ReadyOutcome> Ready(
        HttpRequest request, IPlanReader plans, IObservationReader observations)
    {
        var ct = request.HttpContext.RequestAborted;
        var plan = request.Query["plan"].FirstOrDefault();

        var registry = await plans.LoadAsync(ct);
        if (plan is not null && registry.Find(plan) is not { IsValid: true })
            return new NotFoundErrors($"no valid plan '{plan}'");

        // Derived across EVERY plan even when scoped to one: a node's dependencies and its
        // leverage live wherever they live — the same stance as the MCP tool.
        var all = PlanStatus.ForAll(registry, await observations.LoadAsync(ct));

        var ready = all.Values
            .Where(status => plan is null || status.Slug == plan)
            .SelectMany(status => status.Nodes.Where(n => n.Ready && !n.ForPerson))
            .OrderByDescending(n => n.Unblocks)
            .ThenBy(n => n.Plan, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal)
            .ToArray();

        return new ReadyView(ready);
    }

    /// <summary>Claim or renew. 409 with the holder when another agent has a live lease;
    /// 400 for a node that is already done — there is nothing to claim.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/claim")]
    public static async Task<ClaimOutcome> Claim(
        string slug, string id, ClaimNodeRequest request, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return new BadRequestErrors("'agent' is required");

        if (ClaimPlacement.Problem(request.Where, request.Link) is { } placement)
            return new BadRequestErrors(placement);

        var (status, missing, invalid) = await findNode(plans, observations, slug, id, ct);
        if (missing is not null) return missing;
        if (invalid is not null) return new ClaimConflict(Errors: invalid);
        if (status!.Status == "done")
            return new BadRequestErrors($"node '{id}' is already done — nothing to claim");

        if (status.ForPerson) return new BadRequestErrors(Plans.PersonNode.ClaimRefusal);

        ClaimResult result;
        try
        {
            result = await ClaimSender.SendAsync(bus,
                new ClaimNode(NodeClaim.KeyFor(slug, id), slug, id, request.Agent, lease(request.LeaseMinutes), request.Session,
                    request.Where, request.Link, request.Repository), ct);
        }
        catch (Exception e) when (Gates.GateAppendRetry.IsConflict(e))
        {
            return new ClaimConflict(Claimed: false, Held: true, Reason: "the machine's slots kept moving under this claim: try again");
        }

        if (result.Held is { } held) return new ClaimConflict(Claimed: false, Held: true, Reason: held);

        if (!result.Succeeded)
        {
            return new ClaimConflict(Claimed: false, HeldBy: result.Conflict!.Agent, HeldUntil: result.Conflict.ExpiresAt);
        }

        return new ClaimGranted(true, result.Claim!.ExpiresAt, status with { ClaimedBy = request.Agent },
            status.Ready ? null : $"this node is not ready (status {status.Status}) — its dependencies may not be done");
    }

    /// <summary>Attach/replace the claim's note and renew the lease. Only the holder can —
    /// anyone else answers 409.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/report")]
    public static async Task<ReportOutcome> Report(
        string slug, string id, ReportNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return new BadRequestErrors("'agent' is required");

        if (ClaimPlacement.Problem(null, request.Link) is { } placement)
            return new BadRequestErrors(placement);

        var result = await bus.InvokeAsync<ReportResult>(
            new ReportNode(NodeClaim.KeyFor(slug, id), request.Agent, request.Note, lease(request.LeaseMinutes), request.Session, request.Link, request.LeftOut, request.ScopeDone, request.ScopeTotal), ct);
        if (!result.Succeeded)
            return new ConflictErrors($"no live claim on '{slug}/{id}' held by '{request.Agent}' — claim first");

        // report_node's pr: the holder links the PR it opened.
        var linked = request.Pr is { } number ? await bus.InvokeAsync<PlanCommandResult>(new LinkNodePr(slug, id, number, request.Agent), ct) : null;
        return linked is { Succeeded: false }
            ? new NodeReported(true, result.Claim!.ExpiresAt, result.GateRunning, false, linked.Errors)
            : new NodeReported(true, result.Claim!.ExpiresAt, result.GateRunning, linked is not null ? true : null);
    }

    /// <summary>Declare the holder's steps on its claim. 409 when someone else holds the
    /// node or nobody does — the same answer a report gets.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/steps")]
    public static async Task<StepsOutcome> DeclareSteps(
        string slug, string id, DeclareNodeStepsRequest request, IMessageBus bus, CancellationToken ct)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new DeclareClaimSteps(NodeClaim.KeyFor(slug, id), request.Agent, request.Steps ?? []), ct));
    }

    /// <summary>The holder asks a person something: 200 with the question, 409 when the asker does not hold
    /// the node. Does not wait — <c>ask_person</c> is the parking twin.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/questions")]
    public static async Task<QuestionOutcome> Ask(string slug, string id, AskPersonRequest request, IMessageBus bus, CancellationToken ct)
    {
        return questionRelay(await bus.InvokeAsync<ClaimQuestionResult>(
            new AskPerson(NodeClaim.KeyFor(slug, id), request.Agent, request.Text, request.Options, request.Session, request.Needs,
                request.Recommended), ct));
    }

    /// <summary>A person answers, whichever way the question is routed. The lead's MCP twin
    /// (<c>answer_question</c>) answers only a question marked for an agent; this one is a person's.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/questions/{questionId}/answer")]
    public static async Task<QuestionOutcome> Answer(
        string slug, string id, string questionId, AnswerQuestionRequest request, IMessageBus bus, CancellationToken ct)
    {
        return questionRelay(await bus.InvokeAsync<ClaimQuestionResult>(
            new AnswerQuestion(NodeClaim.KeyFor(slug, id), questionId, request.Answer, request.By ?? "critterstack-ui"), ct));
    }

    private static QuestionOutcome questionRelay(ClaimQuestionResult result)
        => result.Succeeded
            ? new QuestionRecorded(result.Appended, result.Question)
            : new ConflictErrors(result.Errors);

    /// <summary>Report where one declared step stands.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/steps/{stepId}")]
    public static async Task<StepsOutcome> ReportStep(
        string slug, string id, string stepId, ReportNodeStepRequest request, IMessageBus bus, CancellationToken ct)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new ReportClaimStep(NodeClaim.KeyFor(slug, id), request.Agent, stepId, request.State, request.Note, request.ExitCode), ct));
    }

    /// <summary>200 with the steps; 409 for a node the caller does not hold; 400 for a step command
    /// that could not be read.</summary>
    private static StepsOutcome stepsRelay(ClaimStepsResult result)
    {
        if (result.Succeeded) return new StepsRecorded(result.Appended, result.Claim!.Steps);

        var notHolder = result.Errors.Any(e => e.Contains("claim_node first") || e.Contains("only the holder"));
        return notHolder
            ? new ConflictErrors(result.Errors)
            : new BadRequestErrors(result.Errors);
    }

    /// <summary>Release your claim. Status stays whatever observation says — finishing is
    /// proven by the issue closing or the suite passing, never by this call.</summary>
    /// <summary>
    /// A person accepts a node's partial work as enough: it counts as done, its dependents go on, and what was left out stays
    /// said. A person's, relayed over MCP only by the plan's live lead: a worker able to accept its own partial is no check at all.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/accept-partial")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> AcceptPartial(string slug, string id, PersonRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode(slug, id, request.By ?? "critterstack-ui"), ct));
    }

    /// <summary>A person sends accepted partial work back: the node reads partial again and its dependents wait. People only.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/accept-partial")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> WithdrawPartialAccept(string slug, string id, HttpRequest request, IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new AcceptPartialNode(slug, id, request.Query["by"].FirstOrDefault() ?? "critterstack-ui", Accept: false), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// A person says a node of theirs is done. A person's (the lead relays it), and refused for anything but a person's node:
    /// every other node is done by what was observed, and an asserted done there would break that.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/done")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> MarkDone(string slug, string id, PersonRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new MarkNodeDone(slug, id, request.By ?? "critterstack-ui"), ct));
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}/done")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> WithdrawDone(string slug, string id, HttpRequest request, IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new MarkNodeDone(slug, id, request.Query["by"].FirstOrDefault() ?? "critterstack-ui", Done: false), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// Set how an issue or pr node's PR lands, from the card's pill. A person's (the lead relays it): an
    /// agent that could switch its own PR to merge-on-green would skip the review it is waiting for.
    /// Plan authoring (<c>change_plan_node</c>) can still set it when a plan is written.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/merge")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> SetMergePolicy(
        string slug, string id, NodeMergePolicyRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy(slug, id, request.Merge, request.By ?? "critterstack-ui"), ct));
    }

    private static ChangeOutcome approval(PlanCommandResult result)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);
        return new ChangedView(result.EventsAppended > 0);
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/release")]
    public static async Task<ReleaseOutcome> Release(
        string slug, string id, ReleaseNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return new BadRequestErrors("'agent' is required");

        var result = await bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor(slug, id), request.Agent), ct);

        return result.Released
            ? new ClaimReleaseAnswer(true, result.GateRunning)
            : new ConflictErrors($"no live claim on '{slug}/{id}' held by '{request.Agent}'");
    }

    /// <summary>The pin-bump PR a consume node's pin rides, recorded by whoever opened or found it, so the sweep observes it and
    /// the node's merge policy applies.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/bump-pr")]
    public static async Task<ChangeOutcome> RecordPinBumpPr(string slug, string id, BumpPrRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new RecordBumpPr(slug, id, request.Repo, request.Number, request.Url, request.By ?? "agent"), ct));
    }

    /// <summary>A PR linked to an issue node by someone other than the claim's holder, with no claim, like the pin-bump PR's.
    /// The holder's own way is <c>report_node</c>'s <c>pr</c>.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/linked-pr")]
    public static async Task<ChangeOutcome> LinkPr(string slug, string id, LinkPrRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new LinkNodePr(slug, id, request.Number, request.By ?? "agent", request.Repo, request.Url), ct));
    }

    private static TimeSpan lease(double? minutes)
        => minutes is null ? defaultLease : TimeSpan.FromMinutes(minutes.Value);

    /// <summary>Valid plan, known node — or the 404/409 that says which is missing, the same
    /// guard the claim_node tool applies before it sends the command.</summary>
    private static async Task<(NodeStatusView? Node, NotFoundErrors? Missing, IReadOnlyList<string>? Invalid)> findNode(
        IPlanReader plans, IObservationReader observations, string slug, string id, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var plan = registry.Find(slug);
        if (plan is null)
            return (null, new NotFoundErrors($"no plan '{slug}'"), null);
        if (!plan.IsValid)
            return (null, null, plan.Errors);

        var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[slug];
        var node = status.Nodes.FirstOrDefault(x => x.Id == id);
        return node is null
            ? (null, new NotFoundErrors($"plan '{slug}' has no node '{id}'"), null)
            : (node, null, null);
    }

}
