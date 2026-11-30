using JasperFx.Events;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;

namespace Stoat.Coordination.Live;

/// <summary>The coordination events the store relays to Wolverine — everything that can change
/// a plan's derived status.</summary>
public static class CoordinationEvents
{
    public static readonly Type[] All =
    [
        typeof(GitHubIssueObserved),
        typeof(PackageFeedObserved),
        typeof(PackagePinObserved),
        typeof(BobcatRunsChanged),
        typeof(SpecEvidenceChanged),
        typeof(AgentSessionObserved),
        // A declaration is a claim-health change for any node its session holds (stoat#53).
        typeof(AgentDeclared),
        typeof(AgentActivityReported),
        typeof(AgentDeparted),
        typeof(PublishBaselineCaptured),
        typeof(NodeClaimed),
        // A question asked and answered (stoat#114): the card and the strip show it, and ask_person wakes on the answer.
        typeof(QuestionAsked),
        typeof(QuestionAnswered),
        // A question handed on to a person, and a plan's lead coming and going (stoat#120): each moves where a question
        // is routed, so the card, the strip and a parked await_questions all hear it.
        typeof(QuestionEscalated),
        typeof(QuestionWaitTimedOut),
        typeof(QuestionWaitResumed),
        typeof(PlanLeadTaken),
        typeof(PlanLeadCleared),
        typeof(ClaimRenewed),
        typeof(ClaimReleased),
        typeof(AttemptCostReported),
        // A fix budget spent, given back or cleared (stoat#262): the card says `rebase 1/5`.
        typeof(FixAttemptReported),
        typeof(FixAttemptGivenBack),
        typeof(FixAttemptsCleared),
        typeof(PlanCreated),
        typeof(PlanHeaderChanged),
        typeof(NodeAdded),
        typeof(NodeChanged),
        typeof(NodeRemoved),
        typeof(DependencyAdded),
        typeof(DependencyRemoved),
        typeof(NodeBound),
        typeof(PlanArchived),
        typeof(NodeApprovedForAgents),
        typeof(NodeApprovalWithdrawn),
        typeof(NodeExpedited),
        typeof(NodeMarkedDone),
        typeof(NodePartialAccepted),
        typeof(NodePartialAcceptWithdrawn),
        typeof(NodeQuestionRaised),
        typeof(NodeQuestionAnswered),
        typeof(NodeQuestionEscalated),
        typeof(NodeQuestionDismissed),
        typeof(NodeAnswerDelivered),
        typeof(NodeBumpPrRecorded),
        typeof(NodePrLinked),
        typeof(SessionLimitSet),
        typeof(Repositories.RepositoryGateDeclared),
        typeof(Repositories.RepositoryGateRetracted),
        typeof(Repositories.RepositoryGateStandIn),
        typeof(Repositories.RepositoryCiModeSet),
        typeof(Repositories.RepositoryPackDeclared),
        typeof(PlanRealizeIssuesSet),
        typeof(ClaimScopeReported),
        typeof(NodeMarkedDoneWithdrawn),
        typeof(PlanAgentCapSet),
        typeof(NodeExpediteWithdrawn),
        typeof(NodeMarkedForCloud),
        typeof(NodeCloudMarkWithdrawn),
        typeof(NodeMergePolicyChanged),
        typeof(NodeMachineUseChanged),
        // A gate's own evidence and the grant that lets an assertion count (stoat#98).
        typeof(Gates.GateRunStarted),
        typeof(Gates.GateRunFinished),
        typeof(Gates.GateResultAsserted),
        typeof(GateAssertionsAllowed),
        typeof(GateReverifyRequested),
        typeof(GateStalePassAccepted),
        typeof(GateStalePassAcceptWithdrawn),
        typeof(PlanNoteAdded),
        typeof(PlanResourcesDeclared),
        typeof(PlanWorkersDeclared),
        // A review's findings and the decisions on them (stoat#125).
        typeof(Reviews.ReviewSubmitted),
        typeof(Reviews.ReviewFindingAccepted),
        typeof(Reviews.ReviewFindingRejected),
        typeof(Reviews.ReviewSignedOff),
        typeof(GateAssertionsWithdrawn)
    ];
}

/// <summary>
/// The store is the coordination bus (docs/agent-coordination-design.md): the Fisher
/// subscription registered in <c>StoatStorage</c> publishes every coordination event to
/// Wolverine as an <c>IEvent&lt;T&gt;</c> message, and this handler turns each one into a pulse
/// on <see cref="CoordinationChangeSignal"/>. Going through the store rather than the recording
/// handler is what makes it work for events written by anyone — another process sharing the
/// file, a replay, the CritterWatch host when Stoat is an add-on — not just this process's
/// pollers. One method per event type because Wolverine routes on the concrete message type.
/// </summary>
public static class CoordinationChangeHandler
{
    public static void Handle(IEvent<GitHubIssueObserved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PackageFeedObserved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PackagePinObserved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<BobcatRunsChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<SpecEvidenceChanged> e, CoordinationChangeSignal signal) => signal.Pulse();

    // A session going quiet is a coordination change like any other: it is the moment a node
    // someone was waiting on stops actually being worked. Change detection keeps this to a handful
    // a minute rather than one per sweep — see AgentSessionObservation.SameAs.
    public static void Handle(IEvent<AgentSessionObserved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<AgentDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<AgentActivityReported> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<AgentDeparted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PublishBaselineCaptured> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeClaimed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<QuestionAsked> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<QuestionAnswered> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<QuestionEscalated> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<QuestionWaitTimedOut> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<QuestionWaitResumed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanLeadTaken> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanLeadCleared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<ClaimRenewed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<ClaimReleased> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<AttemptCostReported> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<FixAttemptReported> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<FixAttemptGivenBack> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<FixAttemptsCleared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanCreated> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanHeaderChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeAdded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeRemoved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<DependencyAdded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<DependencyRemoved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeBound> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanArchived> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeApprovedForAgents> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Gates.GateRunStarted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Gates.GateRunFinished> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Gates.GateResultAsserted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<GateAssertionsAllowed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<GateReverifyRequested> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<GateStalePassAccepted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<GateStalePassAcceptWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanNoteAdded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanResourcesDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanWorkersDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Reviews.ReviewSubmitted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Reviews.ReviewFindingAccepted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Reviews.ReviewFindingRejected> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Reviews.ReviewSignedOff> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<GateAssertionsWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeApprovalWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeExpedited> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMarkedDone> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePartialAccepted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePartialAcceptWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeQuestionRaised> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeQuestionAnswered> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeQuestionEscalated> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeQuestionDismissed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeAnswerDelivered> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeBumpPrRecorded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePrLinked> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<SessionLimitSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateRetracted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateStandIn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryCiModeSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryPackDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanRealizeIssuesSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<ClaimScopeReported> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMarkedDoneWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanAgentCapSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeExpediteWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMarkedForCloud> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeCloudMarkWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMergePolicyChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMachineUseChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
}
