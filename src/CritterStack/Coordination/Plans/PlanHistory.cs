namespace CritterStack.Coordination.Plans;

/// <summary>One event on a plan's stream — who, when, what.</summary>
public record PlanHistoryEntry(long Version, string Type, string By, DateTimeOffset At, object Data);

/// <summary>
/// The plan's history, read straight off its stream through the store-agnostic
/// <see cref="IDocumentReadOperations.Events"/> contract. The record of decisions is the whole
/// reason plans are events rather than files: "who added this node, and when" is a query, not
/// an archaeology of commits.
/// </summary>
public static class PlanHistory
{
    public static async Task<IReadOnlyList<PlanHistoryEntry>> LoadAsync(
        IDocumentSessionFactory store, string slug, CancellationToken ct)
    {
        await using var session = store.QuerySession();
        var events = await session.Events.FetchStreamAsync(PlanRecord.KeyFor(slug), token: ct);

        return events.Select(e => new PlanHistoryEntry(
                e.Version,
                SignalRBatchAccumulator.WireTypeName(e.Data.GetType()),
                By(e.Data),
                At(e.Data) ?? e.Timestamp,
                e.Data))
            .ToArray();
    }

    /// <summary>Who wrote a plan event; "?" for one that names nobody.</summary>
    internal static string By(object e) => e switch
    {
        PlanCreated x => x.By,
        PlanHeaderChanged x => x.By,
        NodeAdded x => x.By,
        NodeChanged x => x.By,
        NodeRemoved x => x.By,
        DependencyAdded x => x.By,
        DependencyRemoved x => x.By,
        NodeBound x => x.By,
        PlanArchived x => x.By,
        NodeApprovedForAgents x => x.By,
        GateAssertionsAllowed x => x.By,
        GateReverifyRequested x => x.By,
        GateStalePassAccepted x => x.By,
        GateStalePassAcceptWithdrawn x => x.By,
        PlanNoteAdded x => x.By,
        PlanResourcesDeclared x => x.By,
        PlanWorkersDeclared x => x.By,
        GateAssertionsWithdrawn x => x.By,
        NodeApprovalWithdrawn x => x.By,
        NodeExpedited x => x.By,
        NodeMarkedDone x => x.By,
        NodePartialAccepted x => x.By,
        NodePartialAcceptWithdrawn x => x.By,
        NodeBumpPrRecorded x => x.By,
        NodePrLinked x => x.By,
        BaseFixProposed x => x.By,
        PlanRealizeIssuesSet x => x.By,
        NodeMarkedDoneWithdrawn x => x.By,
        PlanAgentCapSet x => x.By,
        NodeExpediteWithdrawn x => x.By,
        NodeMarkedForCloud x => x.By,
        AgentAnswerRelayed x => x.By,
        NodeQuestionRaised x => x.Agent,
        NodeQuestionAnswered x => x.By,
        NodeQuestionEscalated x => x.By,
        NodeQuestionDismissed x => x.By,
        NodeAnswerDelivered x => x.By,
        NodeCloudMarkWithdrawn x => x.By,
        NodeMergePolicyChanged x => x.By,
        NodeMachineUseChanged x => x.By,
        PlanLeadTaken x => x.Agent,
        PlanLeadCleared x => x.By,
        _ => "?"
    };

    /// <summary>When a plan event says it happened; null for one that carries no time of its own.</summary>
    internal static DateTimeOffset? At(object e) => e switch
    {
        PlanCreated x => x.At,
        PlanHeaderChanged x => x.At,
        NodeAdded x => x.At,
        NodeChanged x => x.At,
        NodeRemoved x => x.At,
        DependencyAdded x => x.At,
        DependencyRemoved x => x.At,
        NodeBound x => x.At,
        PlanArchived x => x.At,
        NodeApprovedForAgents x => x.At,
        GateAssertionsAllowed x => x.At,
        GateReverifyRequested x => x.At,
        GateStalePassAccepted x => x.At,
        GateStalePassAcceptWithdrawn x => x.At,
        PlanNoteAdded x => x.At,
        PlanResourcesDeclared x => x.At,
        PlanWorkersDeclared x => x.At,
        GateAssertionsWithdrawn x => x.At,
        NodeApprovalWithdrawn x => x.At,
        NodeExpedited x => x.At,
        NodeMarkedDone x => x.At,
        NodePartialAccepted x => x.At,
        NodePartialAcceptWithdrawn x => x.At,
        NodeBumpPrRecorded x => x.At,
        NodePrLinked x => x.At,
        BaseFixProposed x => x.At,
        PlanRealizeIssuesSet x => x.At,
        NodeMarkedDoneWithdrawn x => x.At,
        PlanAgentCapSet x => x.At,
        NodeExpediteWithdrawn x => x.At,
        NodeMarkedForCloud x => x.At,
        AgentAnswerRelayed x => x.At,
        NodeQuestionRaised x => x.At,
        NodeQuestionAnswered x => x.At,
        NodeQuestionEscalated x => x.At,
        NodeQuestionDismissed x => x.At,
        NodeAnswerDelivered x => x.At,
        NodeCloudMarkWithdrawn x => x.At,
        NodeMergePolicyChanged x => x.At,
        NodeMachineUseChanged x => x.At,
        PlanLeadTaken x => x.At,
        PlanLeadCleared x => x.At,
        _ => null
    };
}
