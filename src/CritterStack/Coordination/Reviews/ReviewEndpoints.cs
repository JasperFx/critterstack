using Microsoft.AspNetCore.Http;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Security;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.Coordination.Reviews;

/// <summary>The review agent's findings, over REST: the twin of <c>submit_review</c>.</summary>
public record SubmitReviewRequest(string Agent, IReadOnlyList<ReviewFindingSpec>? Findings, string? Summary = null, string? Session = null);

/// <summary>A person accepts a finding. <see cref="Node"/> edits the proposed fix node before it is added:
/// any field left out keeps the proposal's (id, kind test-run-gate, the finding's title, brief and steps; on a gate's finding,
/// An unbound issue in the suggested repository, its brief carrying the evidence, or a person node).</summary>
public record AcceptFindingRequest(NodeSpec? Node, string? By);

public record RejectFindingRequest(string? Reason, string? By);

/// <summary>What accepting a finding did: the fix node it added, or why not.</summary>
public record FindingAcceptance(string? Node, IReadOnlyList<string> Errors, bool NotFound = false);

/// <summary>
/// A review node's findings over REST, under <c>/api/plans</c>. Submitting is the review agent's
/// (the holder's); accepting, rejecting and signing off are a person's, and over MCP only the plan's live lead relaying a
/// person's word (<c>decide_review</c>): a review that could decide its own findings would decide its own completion.
/// </summary>
public static class ReviewEndpoints
{
    /// <summary>Whether the decision was recorded, and the review's findings as they now stand.</summary>
    public record ReviewAnswer(bool Recorded, IReadOnlyList<ReviewFinding>? Findings);

    /// <summary>The finding accepted, and its fix node's id.</summary>
    public record FindingAccepted(string Accepted, string? Node);

    /// <summary>200 with the review, 404 for no such plan or node, 400 refused.</summary>
    public union ReviewOutcome(ReviewAnswer, NotFoundErrors, BadRequestErrors);

    /// <summary>200 with the fix node, 404 for no such finding or node, 400 refused.</summary>
    public union FindingAcceptOutcome(FindingAccepted, NotFoundErrors, BadRequestErrors);

    [WolverinePost("/api/plans/{slug}/nodes/{id}/review")]
    public static async Task<ReviewOutcome> Submit(string slug, string id, SubmitReviewRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<ReviewCommandResult>(
            new SubmitReview(slug, id, request.Agent, request.Summary, request.Findings ?? [], request.Session), ct));
    }

    /// <summary>
    /// Accept a finding: its fix node is added to the plan as the person's (starting from what the review started from), the
    /// review then depends on it — so the PR beyond the review waits for the fix too — and the acceptance is recorded.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/findings/{findingId}/accept")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<FindingAcceptOutcome> Accept(
        string slug, string id, string findingId, AcceptFindingRequest request, IMessageBus bus, IPlanReader plans, IObservationReader observations,
        CancellationToken ct)
    {
        var by = string.IsNullOrWhiteSpace(request.By) ? "critterstack-ui" : request.By.Trim();

        var accepted = await AcceptFindingAsync(bus, plans, observations, slug, id, findingId, request.Node, by, null, ct);
        if (accepted.NotFound) return new NotFoundErrors(accepted.Errors);
        if (accepted.Errors.Count > 0) return new BadRequestErrors(accepted.Errors);
        return new FindingAccepted(findingId, accepted.Node);
    }

    /// <summary>
    /// Accepting a finding, for the endpoint and the lead's relay alike: add the fix node, make the review depend on it,
    /// record the acceptance with who decided it and who relayed it.
    /// </summary>
    public static async Task<FindingAcceptance> AcceptFindingAsync(
        IMessageBus bus, IPlanReader plans, IObservationReader observations, string slug, string id, string findingId, NodeSpec? edits,
        string by, string? relayedBy, CancellationToken ct)
    {
        var review = (await observations.LoadAsync(ct)).Reviews.For(slug, id);
        var finding = review?.Findings.FirstOrDefault(x => x.Id == findingId);
        if (finding is null) return new FindingAcceptance(null, [$"no finding '{findingId}' on review '{id}'"], NotFound: true);
        if (!finding.Open) return new FindingAcceptance(null, [$"finding '{findingId}' was already {finding.Decision} by {finding.By}"]);

        var reviewNode = (await plans.LoadAsync(ct)).Find(slug)?.Document?.FindNode(id);
        if (reviewNode is null) return new FindingAcceptance(null, [$"plan '{slug}' has no node '{id}'"], NotFound: true);

        var fix = ProposedFix(reviewNode, review!, finding, edits);
        var added = await bus.InvokeAsync<PlanCommandResult>(new AddPlanNode(slug, fix, by), ct);
        if (!added.Succeeded) return new FindingAcceptance(null, added.Errors);

        var linked = await bus.InvokeAsync<PlanCommandResult>(new LinkPlanNodes(slug, id, fix.Id!, by), ct);
        if (!linked.Succeeded) return new FindingAcceptance(null, linked.Errors);

        var recorded = await bus.InvokeAsync<ReviewCommandResult>(new RecordFindingAccepted(slug, id, findingId, fix.Id!, by, relayedBy), ct);
        return recorded.Succeeded ? new FindingAcceptance(fix.Id, []) : new FindingAcceptance(null, recorded.Errors, recorded.NotFound);
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/findings/{findingId}/reject")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ReviewOutcome> Reject(string slug, string id, string findingId, RejectFindingRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<ReviewCommandResult>(
            new RejectFinding(slug, id, findingId, request.Reason, string.IsNullOrWhiteSpace(request.By) ? "critterstack-ui" : request.By.Trim()), ct));
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/review/sign-off")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ReviewOutcome> SignOff(string slug, string id, HttpRequest request, IMessageBus bus)
    {
        return respond(await bus.InvokeAsync<ReviewCommandResult>(
            new SignOffReview(slug, id, (await PersonWord.ReadAsync(request)).By!), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// The fix node a finding proposes, with a person's edits laid over it: a test-run gate (an agent does the work and a run
    /// proves it), titled and briefed by the finding, depending on what the review itself depends on, apart from fix nodes
    /// it already gained.
    /// </summary>
    public static NodeSpec ProposedFix(PlanNode review, ReviewRecord record, ReviewFinding finding, NodeSpec? edits)
    {
        var fixes = record.FixNodes.ToHashSet(StringComparer.Ordinal);
        if (review.Kind == PlanNodeKind.TestRunGate) return gateFix(review, finding, edits, fixes);
        return new NodeSpec
        {
            Id = string.IsNullOrWhiteSpace(edits?.Id) ? $"{review.Id}-{finding.Id}" : edits!.Id,
            Kind = edits?.Kind ?? "test-run-gate",
            Title = string.IsNullOrWhiteSpace(edits?.Title) ? finding.Title : edits!.Title,
            Brief = string.IsNullOrWhiteSpace(edits?.Brief) ? finding.Brief : edits!.Brief,
            Steps = edits?.Steps ?? finding.Steps?.ToList(),
            Repo = edits?.Repo,
            Issue = edits?.Issue,
            Uses = edits?.Uses,
            DependsOn = edits?.DependsOn ?? review.DependsOn.Where(x => !fixes.Contains(x)).ToList()
        };
    }

    /// <summary>
    /// A red gate's finding as fix work (design #248 case 2.4): an unbound <c>issue</c> in the repository the worker
    /// suggested (else the gate's own), briefed with the finding and its evidence, depending on nothing, since an issue's work lands
    /// on its repository's default branch through a person's merge. A person may make it a <c>person</c> node instead (an
    /// environment to set up, "install Xcode"), which names no repository, or a test-run gate, which starts from what the gate does.
    /// </summary>
    private static NodeSpec gateFix(PlanNode gate, ReviewFinding finding, NodeSpec? edits, HashSet<string> fixes)
    {
        var kind = blank(edits?.Kind) ?? finding.FixKind ?? "issue";
        var asGate = kind == PlanWire.ToWire(PlanNodeKind.TestRunGate);
        return new NodeSpec
        {
            Id = blank(edits?.Id) ?? $"{gate.Id}-{finding.Id}",
            Kind = kind,
            Title = blank(edits?.Title) ?? finding.Title,
            Brief = blank(edits?.Brief) ?? GateFixBrief(gate.Id, finding),
            Repo = kind == PlanWire.ToWire(PlanNodeKind.Person) ? null : blank(edits?.Repo) ?? finding.Repository ?? gate.Repo,
            Issue = kind == PlanWire.ToWire(PlanNodeKind.Issue) ? edits?.Issue : null,
            Steps = asGate ? edits?.Steps ?? finding.Steps?.ToList() : null,
            Uses = edits?.Uses,
            DependsOn = edits?.DependsOn ?? (asGate ? gate.DependsOn.Where(x => !fixes.Contains(x)).ToList() : [])
        };

        static string? blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>A gate finding's brief for its fix node: the worker's brief, then where it came from and its evidence, so
    /// whoever fixes it starts from the failing tests rather than from the gate.</summary>
    public static string GateFixBrief(string gateId, ReviewFinding finding)
    {
        var lines = new List<string> { finding.Brief.TrimEnd(), "", $"Found on the test-run gate '{gateId}'{(finding.Cause is { } cause ? $" (cause: {cause})" : "")}." };
        if (finding.Evidence is { } evidence)
        {
            if (evidence.Step is { } step) lines.Add($"Step: {step}");
            if (evidence.Framework is { } framework) lines.Add($"Framework: {framework}");
            if (evidence.FailingTests is { Count: > 0 } failing)
            {
                lines.Add("Failing tests:");
                lines.AddRange(failing.Select(x => $"- `{x}`"));
            }
            if (evidence.Rerun is { } rerun) lines.Add($"Re-run alone: {rerun}");
        }

        return PlanParser.NormalizeBrief(string.Join("\n", lines))!;
    }

    private static ReviewOutcome respond(ReviewCommandResult result)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);
        return new ReviewAnswer(result.Appended, result.Review?.Findings);
    }
}
