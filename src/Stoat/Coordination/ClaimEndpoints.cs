using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination;

// REST bodies for the work loop. Every one carries `agent` because a claim is somebody's;
// `session` is the Claude Code session id ($CLAUDE_CODE_SESSION_ID) that makes a dead claim
// explainable on the roster; leaseMinutes defaults to the claim model's 30 and clamps to 240.

/// <param name="Where"><c>cloud</c> for a cloud agent (stoat#140), whose lease it renews itself through <c>report</c>.</param>
/// <param name="Link">A cloud agent's session page, shown on the card (stoat#140).</param>
public record ClaimNodeRequest(string Agent, double? LeaseMinutes = null, string? Session = null, string? Where = null, string? Link = null, string? Repository = null);

/// <param name="Pr">The pull request the holder opened for an issue node, in its repository (stoat#265): linked however its body is worded.</param>
public record ReportNodeRequest(string Agent, string? Note = null, double? LeaseMinutes = null, string? Session = null, string? Link = null,
    IReadOnlyList<string>? LeftOut = null, int? ScopeDone = null, int? ScopeTotal = null, int? Pr = null);

/// <summary>A PR the runner links to an issue node from what its worker opened (stoat#265). <c>Repo</c> left out is the node's.</summary>
public record LinkPrRequest(int Number, string? Repo = null, string? Url = null, string? By = null);

public record ReleaseNodeRequest(string Agent);

/// <summary>stoat#178: what one attempt cost, from the launcher's own result.</summary>
public record AttemptCostRequest(string Agent, double CostUsd, string? Session = null, int? Turns = null, string? Model = null,
    IReadOnlyList<ModelTokens>? Usage = null, int? FirstCallTokens = null);

/// <summary>stoat#262: a resume the runner spent a fix budget on.</summary>
public record FixAttemptRequest(string Cause, int Attempt, int Max, string Head, string PullRequest, string? By = null, string? BaseTip = null);

/// <summary>stoat#197: a session limit. No repository means the machine.</summary>
public record SessionLimitRequest(string? Repository = null, int? Limit = null, bool Release = false, string? Reason = null, string? By = null);

/// <summary>stoat#193: whether the plan's runners may create issues, and who said.</summary>
public record RealizeIssuesRequest(bool On, string? By = null);

/// <summary>stoat#193: the issue a runner created for a node.</summary>
public record RealizeRequest(int Issue, string? By = null);

/// <summary>stoat#181: the plan's agent cap, or null to clear it, and who set it.</summary>
public record AgentCapRequest(int? Cap, string? By = null);

/// <summary>stoat#68: who is giving (or taking back) a node's go-ahead. A person, not an agent.</summary>
public record NodeApprovalRequest(string? By);

/// <summary>stoat#127: a column's "approve all" — the nodes a person confirmed, and who.</summary>
public record NodesApprovalRequest(IReadOnlyList<string>? Nodes, string? By);

/// <summary>stoat#131: who is asking for a node to run next. A person, not an agent.</summary>
public record NodeExpediteRequest(string? By);

/// <summary>The pin-bump PR a consume node rides (stoat#226), as the runner found or opened it.</summary>
public record BumpPrRequest(string Repo, int Number, string Url, string? By);

/// <summary>A node the batch go-ahead left alone, and why.</summary>
public record SkippedApproval(string Node, string Reason);

/// <summary>What a batch go-ahead did: the nodes it approved (one event each), and the ones it skipped.</summary>
public record NodesApprovalResult(IReadOnlyList<string> Approved, IReadOnlyList<SkippedApproval> Skipped);

/// <summary>How a node's PR lands: <c>manual-review</c> or <c>merge-on-green</c>.</summary>
public record NodeMergePolicyRequest(string Merge, string? By);

public record NodeMachineUseRequest(bool? Heavy, bool? Exclusive, string? By);

/// <summary>stoat#55: the holder's steps, each { id, title, gate?, runTag? }.</summary>
public record DeclareNodeStepsRequest(string Agent, IReadOnlyList<ClaimStepSpec> Steps);

public record ReportNodeStepRequest(string Agent, string State, string? Note = null, int? ExitCode = null);

/// <summary>The holder asks a person something (stoat#114). The REST twin does not park: poll the node, or use ask_person.</summary>
public record AskPersonRequest(string Agent, string Text, IReadOnlyList<string>? Options = null, string? Session = null, string? Needs = null,
    string? Recommended = null);

/// <summary>A person's answer to a question (stoat#114).</summary>
public record AnswerQuestionRequest(string Answer, string? By);

/// <summary>One ready node across plans — <c>Node.Plan</c> names the home plan.</summary>
public record ReadyView(IReadOnlyList<NodeStatusView> Ready);

/// <summary>
/// REST twins of the MCP work loop (stoat#19): next-ready / claim / report / release for an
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
    public static async Task<IResult> Ready(
        HttpRequest request, [NotBody] IPlanReader plans, [NotBody] IObservationReader observations)
    {
        var ct = request.HttpContext.RequestAborted;
        var plan = request.Query["plan"].FirstOrDefault();

        var registry = await plans.LoadAsync(ct);
        if (plan is not null && registry.Find(plan) is not { IsValid: true })
            return Results.NotFound(new { errors = new[] { $"no valid plan '{plan}'" } });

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

        return Results.Ok(new ReadyView(ready));
    }

    /// <summary>Claim or renew. 409 with the holder when another agent has a live lease;
    /// 400 for a node that is already done — there is nothing to claim.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/claim")]
    public static async Task<IResult> Claim(
        string slug, string id, ClaimNodeRequest request, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return Results.BadRequest(new { errors = new[] { "'agent' is required" } });

        if (ClaimPlacement.Problem(request.Where, request.Link) is { } placement)
            return Results.BadRequest(new { errors = new[] { placement } });

        var (status, problem) = await findNode(plans, observations, slug, id, ct);
        if (problem is not null) return problem;
        if (status!.Status == "done")
            return Results.BadRequest(new { errors = new[] { $"node '{id}' is already done — nothing to claim" } });

        if (status.ForPerson) return Results.BadRequest(new { errors = new[] { Plans.PersonNode.ClaimRefusal } });

        ClaimResult result;
        try
        {
            result = await ClaimSender.SendAsync(bus,
                new ClaimNode(NodeClaim.KeyFor(slug, id), slug, id, request.Agent, lease(request.LeaseMinutes), request.Session,
                    request.Where, request.Link, request.Repository), ct);
        }
        catch (Exception e) when (Gates.GateAppendRetry.IsConflict(e))
        {
            return Results.Conflict(new { claimed = false, capped = true, reason = "the plan's agent slots kept moving under this claim: try again" });
        }

        if (result.Capped is { } capped)
            return Results.Conflict(new { claimed = false, capped = true, reason = capped.Reason, capped.Cap, capped.Holders });

        if (result.Held is { } held) return Results.Conflict(new { claimed = false, held = true, reason = held });

        if (!result.Succeeded)
        {
            return Results.Conflict(new
            {
                claimed = false,
                heldBy = result.Conflict!.Agent,
                heldUntil = result.Conflict.ExpiresAt,
            });
        }

        return Results.Ok(new
        {
            claimed = true,
            expiresAt = result.Claim!.ExpiresAt,
            node = status with { ClaimedBy = request.Agent },
            readyWarning = status.Ready
                ? null
                : $"this node is not ready (status {status.Status}) — its dependencies may not be done",
        });
    }

    /// <summary>Attach/replace the claim's note and renew the lease. Only the holder can —
    /// anyone else answers 409.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/report")]
    public static async Task<IResult> Report(
        string slug, string id, ReportNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return Results.BadRequest(new { errors = new[] { "'agent' is required" } });

        if (ClaimPlacement.Problem(null, request.Link) is { } placement)
            return Results.BadRequest(new { errors = new[] { placement } });

        var result = await bus.InvokeAsync<ReportResult>(
            new ReportNode(NodeClaim.KeyFor(slug, id), request.Agent, request.Note, lease(request.LeaseMinutes), request.Session, request.Link, request.LeftOut, request.ScopeDone, request.ScopeTotal), ct);
        if (!result.Succeeded)
            return Results.Conflict(new { errors = new[] { $"no live claim on '{slug}/{id}' held by '{request.Agent}' — claim first" } });

        // report_node's pr (stoat#265): the holder links the PR it opened.
        var linked = request.Pr is { } number ? await bus.InvokeAsync<PlanCommandResult>(new LinkNodePr(slug, id, number, request.Agent), ct) : null;
        return linked is { Succeeded: false }
            ? Results.Ok(new { reported = true, expiresAt = result.Claim!.ExpiresAt, gateRunning = result.GateRunning, prLinked = false, prErrors = linked.Errors })
            : Results.Ok(new { reported = true, expiresAt = result.Claim!.ExpiresAt, gateRunning = result.GateRunning, prLinked = linked is not null ? true : (bool?)null });
    }

    /// <summary>Declare the holder's steps on its claim (stoat#55). 409 when someone else holds the
    /// node or nobody does — the same answer a report gets.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/steps")]
    public static async Task<IResult> DeclareSteps(
        string slug, string id, DeclareNodeStepsRequest request, IMessageBus bus, CancellationToken ct)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new DeclareClaimSteps(NodeClaim.KeyFor(slug, id), request.Agent, request.Steps ?? []), ct));
    }

    /// <summary>The holder asks a person something (stoat#114): 200 with the question, 409 when the asker does not hold
    /// the node. Does not wait — <c>ask_person</c> is the parking twin.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/questions")]
    public static async Task<IResult> Ask(string slug, string id, AskPersonRequest request, IMessageBus bus, CancellationToken ct)
    {
        return questionRelay(await bus.InvokeAsync<ClaimQuestionResult>(
            new AskPerson(NodeClaim.KeyFor(slug, id), request.Agent, request.Text, request.Options, request.Session, request.Needs,
                request.Recommended), ct));
    }

    /// <summary>A person answers (stoat#114), whichever way the question is routed. The lead's MCP twin
    /// (<c>answer_question</c>, stoat#120) answers only a question marked for an agent; this one is a person's.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/questions/{questionId}/answer")]
    public static async Task<IResult> Answer(
        string slug, string id, string questionId, AnswerQuestionRequest request, IMessageBus bus, IPlanReader plans, CancellationToken ct)
    {
        // An exited agent's question kept on the plan (stoat#230): answered there, and a runner delivers it.
        if ((await plans.LoadAsync(ct)).Find(slug)?.Document?.Questions.GetValueOrDefault(id) is { } kept && kept.Id == questionId)
        {
            var answered = await bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion(slug, id, questionId, request.Answer, request.By ?? "stoat-ui"), ct);
            return answered.Succeeded
                ? Results.Ok(new { recorded = answered.EventsAppended > 0, question = answered.Plan?.Questions.GetValueOrDefault(id)?.ToClaimQuestion() })
                : Results.Conflict(new { errors = answered.Errors });
        }

        return questionRelay(await bus.InvokeAsync<ClaimQuestionResult>(
            new AnswerQuestion(NodeClaim.KeyFor(slug, id), questionId, request.Answer, request.By ?? "stoat-ui"), ct));
    }

    private static IResult questionRelay(ClaimQuestionResult result)
        => result.Succeeded
            ? Results.Ok(new { recorded = result.Appended, question = result.Question })
            : Results.Conflict(new { errors = result.Errors });

    /// <summary>Report where one declared step stands (stoat#55).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/steps/{stepId}")]
    public static async Task<IResult> ReportStep(
        string slug, string id, string stepId, ReportNodeStepRequest request, IMessageBus bus, CancellationToken ct)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new ReportClaimStep(NodeClaim.KeyFor(slug, id), request.Agent, stepId, request.State, request.Note, request.ExitCode), ct));
    }

    /// <summary>200 with the steps; 409 for a node the caller does not hold; 400 for a step command
    /// that could not be read.</summary>
    private static IResult stepsRelay(ClaimStepsResult result)
    {
        if (result.Succeeded) return Results.Ok(new { recorded = result.Appended, steps = result.Claim!.Steps });

        var notHolder = result.Errors.Any(e => e.Contains("claim_node first") || e.Contains("only the holder"));
        return notHolder
            ? Results.Conflict(new { errors = result.Errors })
            : Results.BadRequest(new { errors = result.Errors });
    }

    /// <summary>Release your claim. Status stays whatever observation says — finishing is
    /// proven by the issue closing or the suite passing, never by this call.</summary>
    /// <summary>
    /// A person's go-ahead for the agent loop to claim this issue node (stoat#68). 200 with the
    /// node's plan; 400 for a node that takes none. Over MCP only the plan's live lead relays a person's
    /// go-ahead (stoat#244, <c>approve_for_agents</c>): an agent that can approve its own work is no checkpoint.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/approve")]
    public static async Task<IResult> Approve(
        string slug, string id, NodeApprovalRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new ApproveNodeForAgents(slug, id, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>
    /// A person's go-ahead for several issue nodes at once: a board column's "approve all" (stoat#127). Each node
    /// is judged against the status as it stands (<see cref="GoAhead.WhyNot"/>): one that went done, lost its
    /// binding or was approved since the person confirmed is skipped and named, never approved behind their back.
    /// The rest get one <see cref="NodeApprovedForAgents"/> each, with the same by and at. 400 for an empty list,
    /// an unknown node or one that takes no go-ahead. The lead's relay (<c>approve_for_agents</c>) is this same decision.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/approve")]
    public static async Task<IResult> ApproveMany(
        string slug, NodesApprovalRequest request, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var (approved, errors, status) = await ApproveManyAsync(bus, plans, observations, slug, request.Nodes, request.By ?? "stoat-ui", null, ct);
        return status switch
        {
            StatusCodes.Status404NotFound => Results.NotFound(new { errors }),
            StatusCodes.Status409Conflict => Results.Conflict(new { errors }),
            StatusCodes.Status400BadRequest => Results.BadRequest(new { errors }),
            _ => Results.Ok(approved)
        };
    }

    /// <summary>
    /// The batch go-ahead's decision, for the endpoint and the lead's relay (stoat#244) alike: each node judged against the status as it
    /// stands, the rest approved with one by and at. The status code says how it went (200, 400, 404, 409).
    /// </summary>
    public static async Task<(NodesApprovalResult? Approved, IReadOnlyList<string> Errors, int Status)> ApproveManyAsync(
        IMessageBus bus, IPlanReader plans, IObservationReader observations, string slug, IEnumerable<string>? nodes, string by, string? relayedBy,
        CancellationToken ct)
    {
        var named = (nodes ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
        if (named.Count == 0) return (null, ["'nodes' names no node to approve"], StatusCodes.Status400BadRequest);

        var registry = await plans.LoadAsync(ct);
        var plan = registry.Find(slug);
        if (plan is null) return (null, [$"no plan '{slug}'"], StatusCodes.Status404NotFound);
        if (!plan.IsValid) return (null, plan.Errors, StatusCodes.Status409Conflict);

        var views = PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[slug].Nodes.ToDictionary(x => x.Id);
        var errors = new List<string>();
        var approve = new List<string>();
        var skipped = new List<SkippedApproval>();
        foreach (var id in named)
        {
            var node = plan.Document!.FindNode(id);
            if (node is null || !views.TryGetValue(id, out var view)) errors.Add($"plan '{slug}' has no node '{id}'");
            else if (!GoAhead.Takes(node.Kind)) errors.Add(GoAhead.Refusal(node));
            else if (GoAhead.WhyNot(node, view, plan.Document?.RealizeIssues == true) is { } why) skipped.Add(new SkippedApproval(id, why));
            else approve.Add(id);
        }

        if (errors.Count > 0) return (null, errors, StatusCodes.Status400BadRequest);
        if (approve.Count > 0)
        {
            var result = await bus.InvokeAsync<PlanCommandResult>(new ApproveNodesForAgents(slug, approve, by, relayedBy), ct);
            if (result.NotFound) return (null, result.Errors, StatusCodes.Status404NotFound);
            if (!result.Succeeded) return (null, result.Errors, StatusCodes.Status400BadRequest);
        }

        return (new NodesApprovalResult(approve, skipped), [], StatusCodes.Status200OK);
    }

    /// <summary>Take several nodes' go-ahead back (a column's "withdraw all", stoat#127): <c>?node=a&amp;node=b&amp;by=</c>.
    /// A node without one is left alone.</summary>
    [WolverineDelete("/api/plans/{slug}/approve")]
    public static async Task<IResult> WithdrawMany(string slug, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var nodes = request.Query["node"].Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
        if (nodes.Count == 0) return Results.BadRequest(new { errors = new[] { "name the nodes to withdraw with ?node=" } });

        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawNodeApprovals(slug, nodes, request.Query["by"].FirstOrDefault() ?? "stoat-ui"), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// A person asks for a node to run next (stoat#131): the plan runner launches it ahead of every other launchable
    /// node, whatever its leverage. People only, like the go-ahead and the merge pill: an agent that could expedite
    /// its own node would jump the queue a person is ordering, so over MCP only the plan's live lead relays it (stoat#244).
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/expedite")]
    public static async Task<IResult> ExpediteOne(
        string slug, string id, NodeExpediteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new ExpediteNode(slug, id, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>
    /// A person sets a session limit for a repository, or for the machine with no repository (stoat#197). Zero is the hold; a null limit clears it, and release restores
    /// the limit from before a hold. A person's; over MCP only a plan's live lead relays it (stoat#244). An agent reads one on <c>plan_status</c> and waits.
    /// </summary>
    [WolverinePut("/api/plans/limits")]
    public static async Task<IResult> SetLimit(SessionLimitRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<SessionLimitResult>(
            new SetSessionLimit(request.Repository ?? SessionLimit.Machine, request.Limit, request.Reason, request.By ?? "stoat-ui", request.Release), ct);
        return result.Error is null ? Results.Ok(new { changed = result.Changed }) : Results.BadRequest(new { errors = new[] { result.Error } });
    }

    /// <summary>
    /// A person lets the plan's runners create the issue for an approved unbound node, or stops them (stoat#193). A person's, relayed over MCP only by the
    /// plan's live lead (stoat#244): creating an issue is an action in what may be a public repository.
    /// </summary>
    [WolverinePut("/api/plans/{slug}/realize-issues")]
    public static async Task<IResult> SetRealize(string slug, RealizeIssuesRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new SetRealizeIssues(slug, request.On, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>The runner created a node's issue and binds it (stoat#193), keeping the go-ahead. The runner's, with no MCP twin.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/realize")]
    public static async Task<IResult> Realize(string slug, string id, RealizeRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new RealizeNode(slug, id, request.Issue, request.By ?? "stoat run-plan"), ct));
    }

    /// <summary>
    /// A person accepts a node's partial work as enough (stoat#200): it counts as done, its dependents go on, and what was left out stays
    /// said. A person's, relayed over MCP only by the plan's live lead (stoat#244): a worker able to accept its own partial is no check at all.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/accept-partial")]
    public static async Task<IResult> AcceptPartial(string slug, string id, NodeExpediteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode(slug, id, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>A person sends accepted partial work back (stoat#229): the node reads partial again and its dependents wait. People only.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/accept-partial")]
    public static async Task<IResult> WithdrawPartialAccept(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new AcceptPartialNode(slug, id, request.Query["by"].FirstOrDefault() ?? "stoat-ui", Accept: false), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// A person says a node of theirs is done (stoat#199). A person's (the lead relays it, stoat#244), and refused for anything but a person's node:
    /// every other node is done by what was observed, and an asserted done there would break that.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/done")]
    public static async Task<IResult> MarkDone(string slug, string id, NodeExpediteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new MarkNodeDone(slug, id, request.By ?? "stoat-ui"), ct));
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}/done")]
    public static async Task<IResult> WithdrawDone(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new MarkNodeDone(slug, id, request.Query["by"].FirstOrDefault() ?? "stoat-ui", Done: false), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// A person caps how many agents may hold claims on a plan at once (stoat#181); a null cap clears it. A person's, relayed over MCP
    /// only by the plan's live lead (stoat#244): an agent able to raise the cap could let itself in, and like the go-ahead it is never exported.
    /// </summary>
    [WolverinePut("/api/plans/{slug}/agent-cap")]
    public static async Task<IResult> SetAgentCap(string slug, AgentCapRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new SetPlanAgentCap(slug, request.Cap, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>
    /// A person marks a node for a cloud agent (stoat#140): the plan runner never takes a local slot for it. A person's,
    /// like the expedite, relayed over MCP only by the plan's live lead (stoat#244); a plan can also declare it with <c>agent: cloud</c>.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/cloud")]
    public static async Task<IResult> MarkForCloud(
        string slug, string id, NodeExpediteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new MarkNodeForCloud(slug, id, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>Take a cloud mark back (stoat#140). <c>?by=</c> names who.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/cloud")]
    public static async Task<IResult> WithdrawCloudMarkOne(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawCloudMark(slug, id, request.Query["by"].FirstOrDefault() ?? "stoat-ui"), request.HttpContext.RequestAborted));
    }

    /// <summary>Take an expedite back (stoat#131). <c>?by=</c> names who.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/expedite")]
    public static async Task<IResult> WithdrawExpediteOne(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawExpedite(slug, id, request.Query["by"].FirstOrDefault() ?? "stoat-ui"), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// Set how an issue or pr node's PR lands, from the card's pill. A person's, like the go-ahead (the lead relays it, stoat#244): an
    /// agent that could switch its own PR to merge-on-green would skip the review it is waiting for.
    /// Plan authoring (<c>change_plan_node</c>) can still set it when a plan is written.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/merge")]
    public static async Task<IResult> SetMergePolicy(
        string slug, string id, NodeMergePolicyRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy(slug, id, request.Merge, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>
    /// Mark a node heavy (one at a time on the machine, stoat#191) or exclusive (the machine to itself, stoat#221) from its card (stoat#236),
    /// keeping its go-ahead. Plan authoring (<c>change_plan_node</c>) still sets both when a plan is written; the lead relays a person's toggle (stoat#244).
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/machine-use")]
    public static async Task<IResult> SetMachineUse(
        string slug, string id, NodeMachineUseRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new SetNodeMachineUse(slug, id, request.Heavy, request.Exclusive, request.By ?? "stoat-ui"), ct));
    }

    /// <summary>Take the go-ahead back: the loop stops offering the node. <c>?by=</c> names who.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/approve")]
    public static async Task<IResult> Withdraw(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawNodeApproval(slug, id, request.Query["by"].FirstOrDefault() ?? "stoat-ui"), request.HttpContext.RequestAborted));
    }

    private static IResult approval(PlanCommandResult result)
    {
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });
        return Results.Ok(new { changed = result.EventsAppended > 0 });
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/release")]
    public static async Task<IResult> Release(
        string slug, string id, ReleaseNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Agent))
            return Results.BadRequest(new { errors = new[] { "'agent' is required" } });

        var result = await bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor(slug, id), request.Agent), ct);

        return result.Released
            ? Results.Ok(new { released = true, gateRunning = result.GateRunning })
            : Results.Conflict(new { errors = new[] { $"no live claim on '{slug}/{id}' held by '{request.Agent}'" } });
    }

    /// <summary>The pin-bump PR a consume node's pin rides (stoat#226), recorded by the runner that opened or found it, so the sweep observes it and
    /// the node's merge policy applies. No MCP twin: an agent has no PR of the runner's to record.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/bump-pr")]
    public static async Task<IResult> RecordPinBumpPr(string slug, string id, BumpPrRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new RecordBumpPr(slug, id, request.Repo, request.Number, request.Url, request.By ?? "stoat run-plan"), ct));
    }

    /// <summary>A PR the runner links to an issue node (stoat#265), read from what its worker opened (the session journal) or said (its final
    /// result). The worker's own way is <c>report_node</c>'s <c>pr</c>; this is the runner's, with no claim, like the pin-bump PR's.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/linked-pr")]
    public static async Task<IResult> LinkPr(string slug, string id, LinkPrRequest request, IMessageBus bus, CancellationToken ct)
    {
        return approval(await bus.InvokeAsync<PlanCommandResult>(
            new LinkNodePr(slug, id, request.Number, request.By ?? "stoat run-plan", request.Repo, request.Url), ct));
    }

    /// <summary>What an attempt on the node cost (stoat#178), recorded by the runner after its agent exits. No MCP twin: an agent
    /// does not report its own spend, the launcher's result does.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/cost")]
    public static async Task<IResult> ReportCost(
        string slug, string id, AttemptCostRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<AttemptCostResult>(
            new ReportAttemptCost(NodeClaim.KeyFor(slug, id), request.Agent, request.Session, request.CostUsd, request.Turns, request.Model, request.Usage, request.FirstCallTokens), ct);
        return result.Recorded ? Results.Ok(new { recorded = true }) : Results.BadRequest(new { errors = new[] { result.Error } });
    }

    /// <summary>A resume the runner spent on the node's fix budget (stoat#262): <c>own</c> against <c>--max-fix-attempts</c>, <c>base-moved</c>
    /// against <c>--max-rebases</c>. Kept on the claim stream, so a restarted runner starts from it and the card says <c>rebase 1/5</c>. No MCP twin:
    /// an agent does not spend its own budget.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/fix-attempt")]
    public static async Task<IResult> ReportFixAttempt(string slug, string id, FixAttemptRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<FixAttemptResult>(new ReportFixAttempt(NodeClaim.KeyFor(slug, id), request.Cause, request.Attempt, request.Max,
            request.Head, request.PullRequest, request.By ?? "stoat run-plan", request.BaseTip), ct);
        return result.Recorded ? Results.Ok(new { recorded = true }) : Results.BadRequest(new { errors = new[] { result.Error } });
    }

    /// <summary>Gives one resume back by its <c>key</c> (a usage limit or a person's question stopped it), or, with no key, clears the node's fix
    /// budgets (a person's restart of the node). Runner only, like the report (stoat#262).</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/fix-attempt")]
    public static async Task<IResult> GiveBackFixAttempt(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var result = await bus.InvokeAsync<FixAttemptResult>(new GiveBackFixAttempts(NodeClaim.KeyFor(slug, id),
            request.Query["by"].FirstOrDefault() ?? "stoat run-plan", request.Query["key"].FirstOrDefault()), request.HttpContext.RequestAborted);
        return result.Error is null ? Results.Ok(new { changed = result.Recorded }) : Results.BadRequest(new { errors = new[] { result.Error } });
    }

    private static TimeSpan lease(double? minutes)
        => minutes is null ? defaultLease : TimeSpan.FromMinutes(minutes.Value);

    /// <summary>Valid plan, known node — or the 404/409 that says which is missing, the same
    /// guard the claim_node tool applies before it sends the command.</summary>
    private static async Task<(NodeStatusView? Node, IResult? Problem)> findNode(
        IPlanReader plans, IObservationReader observations, string slug, string id, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var plan = registry.Find(slug);
        if (plan is null)
            return (null, Results.NotFound(new { errors = new[] { $"no plan '{slug}'" } }));
        if (!plan.IsValid)
            return (null, Results.Conflict(new { errors = plan.Errors }));

        var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[slug];
        var node = status.Nodes.FirstOrDefault(x => x.Id == id);
        return node is null
            ? (null, Results.NotFound(new { errors = new[] { $"plan '{slug}' has no node '{id}'" } }))
            : (node, null);
    }

}
