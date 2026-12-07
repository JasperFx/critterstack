using JasperFx.Events;
using CritterStack.Coordination.Plans;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Merging;

// Commands. MergeRequestRecordId is the stream key ("merge/{plan}/{node}"), named so by convention, so [WriteModel] finds it.

/// <summary>An agent asks critterstack to merge the node's PR once it is green (critterstack#39).</summary>
public record RequestMerge(string Plan, string Node, int? Pr, string By, string? Session)
{
    public string MergeRequestRecordId => MergeRequestRecord.KeyFor(Plan, Node);
}

/// <summary>The request taken back, by an agent or a person.</summary>
public record WithdrawMergeRequest(string Plan, string Node, string By)
{
    public string MergeRequestRecordId => MergeRequestRecord.KeyFor(Plan, Node);
}

/// <summary>The service is about to run the merge: recorded first, so a merge in flight is never run twice.</summary>
public record RecordMergeAttempt(string Plan, string Node, string Repository, int Pr, string Head, string Method)
{
    public string MergeRequestRecordId => MergeRequestRecord.KeyFor(Plan, Node);
}

/// <summary>How a merge ended, or why a request stopped.</summary>
public record RecordMergeOutcome(string Plan, string Node, bool Merged, int? Pr, string? Head, string? Reason)
{
    public string MergeRequestRecordId => MergeRequestRecord.KeyFor(Plan, Node);
}

/// <summary>A merge decision's answer: <see cref="Errors"/> is a refusal (a 400), <see cref="NotFound"/> a 404.</summary>
public record MergeRequestResult(MergeRequestRecord? Record, bool Recorded, IReadOnlyList<string> Errors, bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0;

    public static MergeRequestResult Refused(params string[] errors) => new(null, false, errors);
    public static MergeRequestResult Missing(string why) => new(null, false, [why], NotFound: true);
}

/// <summary>
/// The merge request decisions (critterstack#39). Store-agnostic, like the claim and progress handlers: each takes the stream, appends
/// explicitly and answers. A request is accepted only for a node a person set to merge-on-green; asking again for the same open request
/// appends nothing. The attempt and the outcome are the service's own record of what it did.
/// </summary>
public static class MergeHandler
{
    public static async Task<MergeRequestResult> Handle(RequestMerge command, [WriteModel(Required = false)] IEventStream<MergeRequestRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.By)) return MergeRequestResult.Refused("say who asks ('agent' or 'by')");

        var plan = (await plans.LoadAsync(ct)).Find(command.Plan);
        if (plan is not { IsValid: true }) return MergeRequestResult.Missing($"no valid plan '{command.Plan}'");
        if (plan.Document!.FindNode(command.Node) is not { } node) return MergeRequestResult.Missing($"plan '{command.Plan}' has no node '{command.Node}'");

        if (node.Kind is not (PlanNodeKind.Issue or PlanNodeKind.PullRequest or PlanNodeKind.Consume))
            return MergeRequestResult.Refused($"{node.Id} is a {PlanWire.ToWire(node.Kind)} node: only an issue, pr or consume node has a PR to merge");
        if (node.Merge != MergePolicy.MergeOnGreen)
            return MergeRequestResult.Refused(
                $"{node.Id} is not set to merge-on-green: critterstack merges only a node a person set to merge-on-green, so a person merges this one");
        if (command.Pr is <= 0) return MergeRequestResult.Refused("'pr' is a PR number");

        if (stream.Aggregate is { } open && MergeRequestStates.IsOpen(open.State) && open.Pr == command.Pr)
            return new MergeRequestResult(open, false, []);

        var requested = new MergeRequested(command.Plan, command.Node, command.Pr, command.By.Trim(), command.Session, now);
        stream.AppendOne(requested);
        return new MergeRequestResult(fold(stream.Aggregate, requested), true, []);
    }

    public static MergeRequestResult Handle(WithdrawMergeRequest command, [WriteModel(Required = false)] IEventStream<MergeRequestRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { } request || !MergeRequestStates.IsOpen(request.State))
            return MergeRequestResult.Missing($"no open merge request on {command.Plan}/{command.Node}");
        if (request.State == MergeRequestStates.Merging) return MergeRequestResult.Refused("the merge is already running");

        var e = new MergeRequestWithdrawn(string.IsNullOrWhiteSpace(command.By) ? PersonWord.Anonymous : command.By.Trim(), now);
        stream.AppendOne(e);
        return new MergeRequestResult(fold(request, e), true, []);
    }

    public static MergeRequestResult Handle(RecordMergeAttempt command, [WriteModel(Required = false)] IEventStream<MergeRequestRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { State: MergeRequestStates.Waiting } request)
            return MergeRequestResult.Refused($"no merge request waiting on {command.Plan}/{command.Node}");

        var e = new MergeAttempted(command.Repository, command.Pr, command.Head, command.Method, now);
        stream.AppendOne(e);
        return new MergeRequestResult(fold(request, e), true, []);
    }

    public static MergeRequestResult Handle(RecordMergeOutcome command, [WriteModel(Required = false)] IEventStream<MergeRequestRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { } request || !MergeRequestStates.IsOpen(request.State))
            return MergeRequestResult.Missing($"no open merge request on {command.Plan}/{command.Node}");

        object e = command.Merged
            ? new MergeSucceeded(command.Pr ?? request.AttemptedPr ?? request.Pr ?? 0, command.Head ?? request.Head ?? "", now)
            : new MergeRefused(command.Reason ?? "refused", now, command.Pr, command.Head);
        stream.AppendOne(e);
        return new MergeRequestResult(fold(request, e), true, []);
    }

    /// <summary>The record with <paramref name="e"/> applied, for the answer; the stored snapshot is the inline projection's.</summary>
    private static MergeRequestRecord fold(MergeRequestRecord? current, object e)
    {
        var record = new MergeRequestRecord();
        if (current is not null)
        {
            record.Id = current.Id; record.Plan = current.Plan; record.Node = current.Node; record.Pr = current.Pr; record.By = current.By;
            record.Session = current.Session; record.RequestedAt = current.RequestedAt; record.State = current.State; record.Reason = current.Reason;
            record.Repository = current.Repository; record.AttemptedPr = current.AttemptedPr; record.Head = current.Head; record.Method = current.Method;
            record.AttemptedAt = current.AttemptedAt; record.EndedAt = current.EndedAt; record.Version = current.Version;
        }

        switch (e)
        {
            case MergeRequested x: record.Apply(x); break;
            case MergeRequestWithdrawn x: record.Apply(x); break;
            case MergeAttempted x: record.Apply(x); break;
            case MergeSucceeded x: record.Apply(x); break;
            case MergeRefused x: record.Apply(x); break;
        }

        return record;
    }
}
