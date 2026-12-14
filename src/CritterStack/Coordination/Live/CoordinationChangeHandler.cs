using JasperFx.Events;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Live;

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
        // A declaration is a claim-health change for any node its session holds.
        typeof(AgentDeclared),
        typeof(AgentActivityReported),
        typeof(AgentDeparted),
        typeof(PublishBaselineCaptured),
        typeof(NodeClaimed),
        // A question asked and answered: the card and the strip show it, and ask_person wakes on the answer.
        typeof(QuestionAsked),
        typeof(QuestionAnswered),
        // A question handed on to a person, and a plan's lead coming and going: each moves where a question
        // is routed, so the card, the strip and a parked await_questions all hear it.
        typeof(QuestionEscalated),
        typeof(QuestionWaitTimedOut),
        typeof(QuestionWaitResumed),
        typeof(PlanLeadTaken),
        typeof(PlanLeadCleared),
        typeof(ClaimRenewed),
        typeof(ClaimReleased),
        typeof(PlanCreated),
        typeof(PlanHeaderChanged),
        typeof(NodeAdded),
        typeof(NodeChanged),
        typeof(NodeRemoved),
        typeof(DependencyAdded),
        typeof(DependencyRemoved),
        typeof(NodeBound),
        typeof(PlanArchived),
        typeof(NodeMarkedDone),
        typeof(NodePartialAccepted),
        typeof(NodePartialAcceptWithdrawn),
        typeof(NodeBumpPrRecorded),
        typeof(NodePrLinked),
        typeof(Repositories.RepositoryGateDeclared),
        typeof(Repositories.RepositoryGateRetracted),
        typeof(Repositories.RepositoryGateStandIn),
        typeof(Repositories.CheckMayCancelSet),
        typeof(Repositories.CheckMayFailSet),
        // A merge-when-green request and what came of it (critterstack#39): the card, its need and the service's next pass read them.
        typeof(Merging.MergeRequested),
        typeof(Merging.MergeRequestWithdrawn),
        typeof(Merging.MergeAttempted),
        typeof(Merging.MergeSucceeded),
        typeof(Merging.MergeRefused),
        typeof(Repositories.RepositoryCiModeSet),
        typeof(Repositories.RepositoryPackDeclared),
        typeof(ClaimScopeReported),
        typeof(NodeMarkedDoneWithdrawn),
        typeof(NodeMergePolicyChanged),
        // A gate's own evidence and the grant that lets an assertion count.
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
        // A review's findings and the decisions on them.
        typeof(Reviews.ReviewSubmitted),
        typeof(Reviews.ReviewFindingAccepted),
        typeof(Reviews.ReviewFindingRejected),
        typeof(Reviews.ReviewSignedOff),
        typeof(GateAssertionsWithdrawn),
        // A supervisor's asserted observation advances the node waiting on it, and a sweep's verdict can take that back.
        typeof(Supervisor.ObservationAsserted),
        typeof(Supervisor.AssertedObservationConfirmed),
        typeof(Supervisor.AssertedObservationContradicted)
    ];
}

/// <summary>
/// The store is the coordination bus (docs/agent-coordination-design.md): the Fisher
/// subscription registered in <c>CritterStackStorage</c> publishes every coordination event to
/// Wolverine as an <c>IEvent&lt;T&gt;</c> message, and this handler turns each one into a pulse
/// on <see cref="CoordinationChangeSignal"/>. Going through the store rather than the recording
/// handler is what makes it work for events written by anyone — another process sharing the
/// file, a replay, the CritterWatch host when critterstack is an add-on — not just this process's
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
    public static void Handle(IEvent<PlanCreated> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanHeaderChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeAdded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeRemoved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<DependencyAdded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<DependencyRemoved> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeBound> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<PlanArchived> e, CoordinationChangeSignal signal) => signal.Pulse();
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
    public static void Handle(IEvent<NodeMarkedDone> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePartialAccepted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePartialAcceptWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeBumpPrRecorded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodePrLinked> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateRetracted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryGateStandIn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.CheckMayCancelSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.CheckMayFailSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Merging.MergeRequested> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Merging.MergeRequestWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Merging.MergeAttempted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Merging.MergeSucceeded> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Merging.MergeRefused> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryCiModeSet> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Repositories.RepositoryPackDeclared> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<ClaimScopeReported> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMarkedDoneWithdrawn> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<NodeMergePolicyChanged> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Supervisor.ObservationAsserted> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Supervisor.AssertedObservationConfirmed> e, CoordinationChangeSignal signal) => signal.Pulse();
    public static void Handle(IEvent<Supervisor.AssertedObservationContradicted> e, CoordinationChangeSignal signal) => signal.Pulse();
}
