using JasperFx.Events;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Plans;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Reviews;

// [WriteModel] finds the stream on the command as {modelTypeName}Id.

/// <summary>The review agent records its findings (stoat#125): the holder of a live claim on a review node, or on a red
/// test-run gate it diagnosed (stoat#270).</summary>
public record SubmitReview(string Plan, string NodeId, string Agent, string? Summary, IReadOnlyList<ReviewFindingSpec> Findings, string? Session = null)
{
    public string ReviewRecordId => ReviewRecord.KeyFor(Plan, NodeId);
}

/// <summary>A person records that a finding was accepted, once its fix node is in the plan. A person's, or the plan's live lead relaying one (stoat#244).</summary>
public record RecordFindingAccepted(string Plan, string NodeId, string FindingId, string FixNode, string By, string? RelayedBy = null)
{
    public string ReviewRecordId => ReviewRecord.KeyFor(Plan, NodeId);
}

/// <summary>A person rejects a finding. A person's, or the plan's live lead relaying one (stoat#244).</summary>
public record RejectFinding(string Plan, string NodeId, string FindingId, string? Reason, string By, string? RelayedBy = null)
{
    public string ReviewRecordId => ReviewRecord.KeyFor(Plan, NodeId);
}

/// <summary>A person signs off a review that found nothing. A person's, or the plan's live lead relaying one (stoat#244).</summary>
public record SignOffReview(string Plan, string NodeId, string By, string? RelayedBy = null)
{
    public string ReviewRecordId => ReviewRecord.KeyFor(Plan, NodeId);
}

public record ReviewCommandResult(ReviewRecord? Review, IReadOnlyList<string> Errors, bool Appended, bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0 && !NotFound;

    public static ReviewCommandResult Refused(params string[] errors) => new(null, errors, false);
}

public static class ReviewHandler
{
    public static async Task<ReviewCommandResult> Handle(
        SubmitReview command, [WriteModel(Required = false)] IEventStream<ReviewRecord> stream,
        IPlanReader plans, IDocumentSessionFactory store, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct) is { } refusal) return refusal;
        var gate = (await plans.LoadAsync(ct)).Find(command.Plan)!.Document!.FindNode(command.NodeId)!.Kind == PlanNodeKind.TestRunGate;

        // Only the agent the node is claimed by reviews it: a finding is that agent's word, and nobody else's.
        await using (var session = store.QuerySession())
        {
            var claim = await session.LoadAsync<NodeClaim>(NodeClaim.KeyFor(command.Plan, command.NodeId), ct);
            if (claim is null || !claim.IsLiveAt(now)) return ReviewCommandResult.Refused("nobody holds this node — claim_node first");
            if (claim.Agent != command.Agent) return ReviewCommandResult.Refused($"the node is held by '{claim.Agent}' — only the holder submits its review");
        }

        var errors = FindingErrors(command.Findings, gate);
        if (errors.Count > 0) return ReviewCommandResult.Refused([.. errors]);

        var known = stream.Aggregate?.Findings.Count ?? 0;
        var findings = command.Findings
            .Select((x, i) => new ReviewFinding($"f{known + i + 1}", x.Title.Trim(), PlanParser.NormalizeBrief(x.Brief)!, x.Severity, x.Steps,
                Cause: trimmed(x.Cause)?.ToLowerInvariant(), Repository: trimmed(x.Repository), FixKind: trimmed(x.FixKind)?.ToLowerInvariant(),
                Evidence: x.Evidence))
            .ToList();
        stream.AppendOne(new ReviewSubmitted(command.Agent, command.Session, command.Summary, findings, now));
        return new ReviewCommandResult(stream.Aggregate, [], true);
    }

    public static async Task<ReviewCommandResult> Handle(
        RecordFindingAccepted command, [WriteModel(Required = false)] IEventStream<ReviewRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct) is { } refusal) return refusal;
        if (open(stream.Aggregate, command.FindingId) is { } problem) return problem;

        stream.AppendOne(new ReviewFindingAccepted(command.FindingId, command.FixNode, command.By, now, command.RelayedBy));
        return new ReviewCommandResult(stream.Aggregate, [], true);
    }

    public static async Task<ReviewCommandResult> Handle(
        RejectFinding command, [WriteModel(Required = false)] IEventStream<ReviewRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct) is { } refusal) return refusal;
        if (open(stream.Aggregate, command.FindingId) is { } problem) return problem;
        if (string.IsNullOrWhiteSpace(command.By)) return ReviewCommandResult.Refused("'by' (who is deciding) is required");

        stream.AppendOne(new ReviewFindingRejected(command.FindingId, string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim(), command.By, now, command.RelayedBy));
        return new ReviewCommandResult(stream.Aggregate, [], true);
    }

    public static async Task<ReviewCommandResult> Handle(
        SignOffReview command, [WriteModel(Required = false)] IEventStream<ReviewRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct, reviewOnly: true) is { } refusal) return refusal;
        if (stream.Aggregate is not { Submitted: true } review) return ReviewCommandResult.Refused("no review has been submitted to sign off");
        if (review.Findings.Count > 0) return ReviewCommandResult.Refused("this review has findings: accept or reject each one instead");
        if (review.SignedOffBy is not null) return new ReviewCommandResult(review, [], false);

        stream.AppendOne(new ReviewSignedOff(command.By, now, command.RelayedBy));
        return new ReviewCommandResult(review, [], true);
    }

    private static ReviewCommandResult? open(ReviewRecord? review, string findingId)
    {
        var finding = review?.Findings.FirstOrDefault(x => x.Id == findingId);
        if (finding is null) return new ReviewCommandResult(null, [$"no finding '{findingId}' on this review"], false, NotFound: true);
        return finding.Open ? null : ReviewCommandResult.Refused($"finding '{findingId}' was already {finding.Decision} by {finding.By}");
    }

    /// <summary>
    /// What is wrong with a submission's findings. A gate's (stoat#270) are a diagnosis of its red, so each says its cause, a
    /// <c>product</c> cause names its repository, and there is at least one: a gate with nothing wrong is proven by running it.
    /// </summary>
    public static List<string> FindingErrors(IReadOnlyList<ReviewFindingSpec> findings, bool gate)
    {
        var errors = new List<string>();
        if (gate && findings.Count == 0) errors.Add("a gate takes findings about its red: with nothing wrong, run it until it passes");
        foreach (var (finding, index) in findings.Select((x, i) => (x, i + 1)))
        {
            if (string.IsNullOrWhiteSpace(finding.Title)) errors.Add($"finding {index} needs a title");
            if (string.IsNullOrWhiteSpace(finding.Brief)) errors.Add($"finding {index} needs a brief: what to change, for the agent that fixes it");

            var cause = trimmed(finding.Cause)?.ToLowerInvariant();
            if (cause is not null && !FindingCauses.All.Contains(cause))
                errors.Add($"finding {index}: cause '{finding.Cause}' is not one of {string.Join(", ", FindingCauses.All)}");
            else if (gate && cause is null)
                errors.Add($"finding {index} needs a cause: {string.Join(", ", FindingCauses.All)}");
            if (cause == FindingCauses.Product && trimmed(finding.Repository) is null)
                errors.Add($"finding {index} is a product break: name the repository it is in");
            if (trimmed(finding.FixKind)?.ToLowerInvariant() is { } kind && !FixKinds.All.Contains(kind))
                errors.Add($"finding {index}: fixKind '{finding.FixKind}' is not one of {string.Join(", ", FixKinds.All)}");
        }

        return errors;
    }

    private static string? trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static async Task<ReviewCommandResult?> refusalFor(string plan, string nodeId, IPlanReader plans, CancellationToken ct, bool reviewOnly = false)
    {
        var node = (await plans.LoadAsync(ct)).Find(plan)?.Document?.FindNode(nodeId);
        if (node is null) return new ReviewCommandResult(null, [$"plan '{plan}' has no active node '{nodeId}'"], false, NotFound: true);
        if (node.Kind == PlanNodeKind.Review) return null;
        // A red gate's worker records its diagnosis as findings (stoat#270); a gate is done by its runs, never signed off.
        if (node.Kind == PlanNodeKind.TestRunGate)
            return reviewOnly ? ReviewCommandResult.Refused($"node '{nodeId}' is a test-run gate — its runs decide it, so there is nothing to sign off") : null;
        return ReviewCommandResult.Refused($"node '{nodeId}' is a {PlanWire.ToWire(node.Kind)} node — only a review node or a test-run gate takes findings");
    }
}
