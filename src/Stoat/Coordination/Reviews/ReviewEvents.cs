using JasperFx.Events;

namespace Stoat.Coordination.Reviews;

// A review node's own stream (stoat#125), `review/{plan}/{node}`. On the serverless-with-outbox run every gate was green
// and the branch still lost messages on every batching transport: gates verify what the plan's author thought to test,
// and the defect lived BETWEEN nodes. A review node is the plan owning the design as a whole. Two provenances, apart:
//
// - ASSERTED by the review agent: its findings. They are proposals, and a finding NEVER becomes plan work by itself.
// - ASSERTED by a person: accepting a finding (which adds its fix node), rejecting one, or signing a review with no
//   findings off. A person's, or the plan's live lead relaying a person's word (stoat#244): the review agent itself never
//   decides a finding, or the review would decide its own completion.

// A red test-run gate's worker records findings on the same stream (stoat#270, design #248 case 2.3-2.4): it diagnoses the red,
// groups the failures by cause, and each group is one finding a person accepts into fix work or rejects, under a review's rules.

/// <summary>One finding as the review agent (or a red gate's worker, stoat#270) proposes it: what is wrong, and the brief for the
/// node that fixes it.</summary>
/// <param name="Cause">A gate finding's cause (stoat#270), one of <see cref="FindingCauses.All"/>. Required on a gate.</param>
/// <param name="Repository">The repository the worker suggests the fix goes to (<c>owner/name</c>). A <c>product</c> cause names it.</param>
/// <param name="FixKind">The kind of fix node the worker suggests: <c>issue</c> (a gate's default), <c>person</c> (an environment a
/// person sets up, "install Xcode") or <c>test-run-gate</c> (a review's default).</param>
/// <param name="Evidence">What the worker saw: the failing tests, the step, the framework and what a re-run alone showed.</param>
public record ReviewFindingSpec(string Title, string Brief, string? Severity = null, IReadOnlyList<GateStepSpec>? Steps = null,
    string? Cause = null, string? Repository = null, string? FixKind = null, FindingEvidence? Evidence = null);

/// <summary>A gate finding's evidence (stoat#270): which tests failed, in which step and framework, and what re-running them alone showed.</summary>
public record FindingEvidence(IReadOnlyList<string>? FailingTests = null, string? Step = null, string? Framework = null, string? Rerun = null);

/// <summary>The causes a gate's worker groups its failures by (stoat#270, design #248 case 2.3).</summary>
public static class FindingCauses
{
    /// <summary>A real break in the product; the finding names the repository.</summary>
    public const string Product = "product";

    /// <summary>A test whose expectation changed on purpose upstream.</summary>
    public const string Test = "test";

    /// <summary>The machine: an SDK, Xcode, a service.</summary>
    public const string Environment = "environment";

    /// <summary>The build script.</summary>
    public const string Tooling = "tooling";

    /// <summary>Passes on a retry.</summary>
    public const string Flaky = "flaky";

    /// <summary>Passes alone, fails under the gate's lanes.</summary>
    public const string LaneClash = "lane-clash";

    public static IReadOnlyList<string> All { get; } = [Product, Test, Environment, Tooling, Flaky, LaneClash];
}

/// <summary>The kinds a finding's fix node may be (stoat#270).</summary>
public static class FixKinds
{
    public static IReadOnlyList<string> All { get; } = ["issue", "person", "test-run-gate"];
}

/// <summary>The review agent recorded what it found (stoat#125). A later submission replaces the findings nobody has
/// decided yet; decided ones stand.</summary>
public record ReviewSubmitted(string Agent, string? Session, string? Summary, IReadOnlyList<ReviewFinding> Findings, DateTimeOffset At);

/// <summary>A person accepted a finding: its fix node is <see cref="NodeId"/>, upstream of the review.</summary>
public record ReviewFindingAccepted(string FindingId, string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>A person rejected a finding, saying why.</summary>
public record ReviewFindingRejected(string FindingId, string? Reason, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>A person signed off a review that found nothing: the one way such a review is done.</summary>
public record ReviewSignedOff(string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>One finding and what a person decided about it.</summary>
public record ReviewFinding(
    string Id, string Title, string Brief, string? Severity, IReadOnlyList<GateStepSpec>? Steps,
    string? Decision = null, string? NodeId = null, string? Reason = null, string? By = null, DateTimeOffset? DecidedAt = null, string? RelayedBy = null,
    string? Cause = null, string? Repository = null, string? FixKind = null, FindingEvidence? Evidence = null)
{
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";

    public bool Open => Decision is null;
}

/// <summary>The inline snapshot of a review node's stream, or of a test-run gate's findings (stoat#270).</summary>
public class ReviewRecord
{
    public static string KeyFor(string plan, string nodeId) => $"review/{plan}/{nodeId}";

    public string Id { get; set; } = null!;

    public bool Submitted { get; set; }
    public string? Agent { get; set; }
    public string? Summary { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public List<ReviewFinding> Findings { get; set; } = new();
    public string? SignedOffBy { get; set; }

    /// <summary>Every finding decided, and a review that found nothing signed off by a person.</summary>
    public bool Resolved => Submitted && Findings.All(x => !x.Open) && (Findings.Count > 0 || SignedOffBy is not null);

    /// <summary>Findings nobody has decided yet: on a gate (stoat#270) they hold it at <c>findings</c>.</summary>
    public int OpenFindings => Findings.Count(x => x.Open);

    /// <summary>The fix nodes accepted findings added: the review is done only when they are.</summary>
    public IEnumerable<string> FixNodes => Findings.Where(x => x.Decision == ReviewFinding.Accepted && x.NodeId is not null).Select(x => x.NodeId!);

    public void Apply(IEvent<ReviewSubmitted> e)
    {
        Id = e.StreamKey!;
        Submitted = true;
        Agent = e.Data.Agent;
        Summary = e.Data.Summary;
        SubmittedAt = e.Data.At;
        Findings = Findings.Where(x => !x.Open).Concat(e.Data.Findings).ToList();
        SignedOffBy = null;
    }

    public void Apply(IEvent<ReviewFindingAccepted> e) => decide(e.StreamKey!, e.Data.FindingId,
        x => x with { Decision = ReviewFinding.Accepted, NodeId = e.Data.NodeId, By = e.Data.By, DecidedAt = e.Data.At, RelayedBy = e.Data.RelayedBy });

    public void Apply(IEvent<ReviewFindingRejected> e) => decide(e.StreamKey!, e.Data.FindingId,
        x => x with { Decision = ReviewFinding.Rejected, Reason = e.Data.Reason, By = e.Data.By, DecidedAt = e.Data.At, RelayedBy = e.Data.RelayedBy });

    public void Apply(IEvent<ReviewSignedOff> e)
    {
        Id = e.StreamKey!;
        SignedOffBy = e.Data.By;
    }

    private void decide(string key, string findingId, Func<ReviewFinding, ReviewFinding> change)
    {
        Id = key;
        var index = Findings.FindIndex(x => x.Id == findingId);
        if (index >= 0) Findings[index] = change(Findings[index]);
    }
}

/// <summary>Every review node's record, keyed by stream: the read-time view the derivation consumes.</summary>
public sealed class ReviewCache
{
    private readonly Dictionary<string, ReviewRecord> _byKey;

    public ReviewCache(IEnumerable<ReviewRecord>? reviews = null) => _byKey = (reviews ?? []).ToDictionary(x => x.Id);

    public ReviewRecord? For(string plan, string nodeId) => _byKey.GetValueOrDefault(ReviewRecord.KeyFor(plan, nodeId));
}
