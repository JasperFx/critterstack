using Bobcat;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Bobcat.Xunit;
using Stoat.Coordination.Claims;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// The leased-claim slices. Until Bobcat 0.50.0 these were Features/NodeClaims.feature, written entirely in
/// the shipped CritterStack grammar; they are the same scenarios in Bobcat's projected lane now, on
/// <see cref="CritterStackSpec"/>'s vocabulary, so the roles the feature's type captures stamped (the
/// aggregate, the command, the emitted events, the read model) still reach the Event Model -- off the
/// vocabulary's <c>[EventModelRole]</c> attributes rather than out of step text.
/// </summary>
/// <remarks>
/// <para>
/// The stream keys are strings (<c>{plan}/{nodeId}</c>), bobcat#177's reason to exist, and the commands carry
/// only the members that mean something: the defaulted <c>Session</c> is left out, as the tables left it.
/// </para>
/// <para>
/// No <c>TriggeredBy</c> on purpose, for the reason the feature had no "Triggered by" line: the overlay in
/// Program.cs gives each claim slice its own label, and a second, different Declared label would mint a
/// disagreement on every one of them.
/// </para>
/// </remarks>
[BobcatFeature("Node Claims")]
public class NodeClaimSpecs(SpecHost spec) : StoatSpec(spec)
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(30);
    private static readonly DateTimeOffset Claimed = new(2026, 8, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FarFuture = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [BobcatSpec(typeof(ClaimNode), Domain = "Claims")]
    public async Task Claiming_an_unclaimed_node_grants_the_agent_a_lease()
    {
        await GivenNoEventsFor<NodeClaim>("dogfood/stoat-specs");

        await WhenReceived(new ClaimNode("dogfood/stoat-specs", "dogfood", "stoat-specs", "claude", Lease));

        ThenEmitted<NodeClaimed>();
        await ThenReadModel<NodeClaim>("dogfood/stoat-specs", Specify<NodeClaim>()
            .With(x => x.Plan, "dogfood")
            .With(x => x.NodeId, "stoat-specs")
            .With(x => x.Agent, "claude"));
    }

    // stoat#99: a fresh claim on a gate with declared steps starts with them as its checklist, each under its step's run tag.
    [BobcatSpec(typeof(ClaimNode), Domain = "Claims")]
    public async Task Claiming_a_gate_with_declared_steps_seeds_them_as_the_claims_checklist()
    {
        var gate = new Stoat.Coordination.PlanNode
        {
            Id = "suite-green", Kind = Stoat.Coordination.PlanNodeKind.TestRunGate, Title = "Suite green", DependsOn = [],
            Steps = [new Stoat.Coordination.GateStep("core", "CoreTests", "dotnet test --project src/CoreTests"), new Stoat.Coordination.GateStep("docs", null, null)]
        };
        // Straight into the store, not through GivenEvents: the vocabulary would stamp PlanRecord as an aggregate of
        // the ClaimNode slice, which the chain (rightly) does not claim. The plan is the claim's context, not its stream.
        await using (var session = Host.Services.GetRequiredService<IDocumentSessionFactory>().LightweightSession())
        {
            session.Events.StartStream<Stoat.Coordination.Plans.PlanRecord>(Stoat.Coordination.Plans.PlanRecord.KeyFor("gated"),
                new Stoat.Coordination.Plans.PlanCreated("gated", "Gated", null, new Dictionary<string, string>(), "jeremy", Claimed),
                new Stoat.Coordination.Plans.NodeAdded(gate, "jeremy", Claimed));
            await session.SaveChangesAsync();
        }

        await GivenNoEventsFor<NodeClaim>("gated/suite-green");

        await WhenReceived(new ClaimNode("gated/suite-green", "gated", "suite-green", "claude", Lease));

        ThenEmitted<NodeClaimed>();
        ThenEmitted<ClaimStepsDeclared>();
        await ThenReadModel<NodeClaim>("gated/suite-green", Specify<NodeClaim>()
            .With(x => x.NodeId, "suite-green")
            .With(x => x.Agent, "claude"));
    }

    // stoat#200: what a worker left out, on the claim's own stream so it outlives the claim.
    [BobcatSpec(typeof(ReportNode), Domain = "Claims")]
    public async Task A_holder_reports_what_it_left_out()
    {
        await GivenEvents<NodeClaim>("work/page", new NodeClaimed("work", "page", "claude", Claimed, FarFuture));

        await WhenReceived(new ReportNode("work/page", "claude", "two of five", Lease, LeftOut: ["the state page"], ScopeDone: 2, ScopeTotal: 5));

        ThenEmitted<ClaimRenewed>();
        ThenEmitted<ClaimScopeReported>();
    }

    // stoat#197: a session limit's stream, the machine-wide twin of a capped plan's. Set straight in the store, as the plan is above: it is context.
    [BobcatSpec(typeof(ClaimNode), Domain = "Claims")]
    public async Task A_fresh_claim_under_a_session_limit_takes_a_machine_slot()
    {
        await using (var session = Host.Services.GetRequiredService<IDocumentSessionFactory>().LightweightSession())
        {
            session.Events.StartStream<Stoat.Coordination.Plans.PlanRecord>(Stoat.Coordination.Plans.PlanRecord.KeyFor("limited"),
                new Stoat.Coordination.Plans.PlanCreated("limited", "Limited", null, new Dictionary<string, string>(), "jeremy", Claimed),
                new Stoat.Coordination.Plans.NodeAdded(new Stoat.Coordination.PlanNode { Id = "suite-green", Kind = Stoat.Coordination.PlanNodeKind.TestRunGate, Title = "Suite green", DependsOn = [] }, "jeremy", Claimed));
            session.Events.StartStream<SessionLimit>(SessionLimit.KeyFor(SessionLimit.Machine), new SessionLimitSet(SessionLimit.Machine, 4, null, "jeremy", Claimed));
            await session.SaveChangesAsync();
        }

        await GivenNoEventsFor<NodeClaim>("limited/suite-green");
        await GivenNoEventsFor<MachineSlots>(MachineSlots.Key);

        await WhenReceived(new ClaimNode("limited/suite-green", "limited", "suite-green", "claude", Lease));

        ThenEmitted<NodeClaimed>();
        ThenEmitted<PlanAgentSlotTaken>();
        await ThenReadModel<MachineSlots>(MachineSlots.Key, Specify<MachineSlots>().With(x => x.Taken, 1));
    }

    // stoat#181: a capped plan's slots stream is what makes two claims on two nodes collide. The plan is context here too.
    [BobcatSpec(typeof(ClaimNode), Domain = "Claims")]
    public async Task A_fresh_claim_on_a_plan_with_an_agent_cap_takes_a_slot()
    {
        await using (var session = Host.Services.GetRequiredService<IDocumentSessionFactory>().LightweightSession())
        {
            session.Events.StartStream<Stoat.Coordination.Plans.PlanRecord>(Stoat.Coordination.Plans.PlanRecord.KeyFor("capped"),
                new Stoat.Coordination.Plans.PlanCreated("capped", "Capped", null, new Dictionary<string, string>(), "jeremy", Claimed),
                new Stoat.Coordination.Plans.NodeAdded(new Stoat.Coordination.PlanNode { Id = "suite-green", Kind = Stoat.Coordination.PlanNodeKind.TestRunGate, Title = "Suite green", DependsOn = [] }, "jeremy", Claimed),
                new Stoat.Coordination.Plans.PlanAgentCapSet(2, "jeremy", Claimed));
            await session.SaveChangesAsync();
        }

        await GivenNoEventsFor<NodeClaim>("capped/suite-green");
        await GivenNoEventsFor<PlanAgentSlots>("slots/capped");

        await WhenReceived(new ClaimNode("capped/suite-green", "capped", "suite-green", "claude", Lease));

        ThenEmitted<NodeClaimed>();
        ThenEmitted<PlanAgentSlotTaken>();
        await ThenReadModel<PlanAgentSlots>("slots/capped", Specify<PlanAgentSlots>().With(x => x.Taken, 1));
    }

    // A method name cannot spell the dash, so Name keeps the scenario title verbatim. The same goes for
    // the apostrophes and the dash in the two titles below.
    [BobcatSpec(typeof(ClaimNode), Domain = "Claims",
        Name = "The same agent claiming again renews the lease instead of re-claiming")]
    public async Task The_same_agent_claiming_again_renews_the_lease_instead_of_re_claiming()
    {
        await GivenEvents<NodeClaim>("dogfood/renewal",
            new NodeClaimed("dogfood", "renewal", "claude", Claimed, FarFuture));

        await WhenReceived(new ClaimNode("dogfood/renewal", "dogfood", "renewal", "claude", Lease));

        ThenEmitted<ClaimRenewed>();
    }

    [BobcatSpec(typeof(ClaimNode), Domain = "Claims",
        Name = "Another agent's live lease refuses the claim without appending anything")]
    public async Task Another_agents_live_lease_refuses_the_claim_without_appending_anything()
    {
        await GivenEvents<NodeClaim>("dogfood/contested",
            new NodeClaimed("dogfood", "contested", "other", Claimed, FarFuture));

        await WhenReceived(new ClaimNode("dogfood/contested", "dogfood", "contested", "claude", Lease));

        ThenNoEvents();
        await ThenReadModel<NodeClaim>("dogfood/contested", Specify<NodeClaim>().With(x => x.Agent, "other"));
    }

    // This one is asserted by EventModelSpecs. It lost its dash and apostrophe on Bobcat 0.41.0, until
    // Name put them back.
    [BobcatSpec(typeof(ClaimNode), Domain = "Claims",
        Name = "An expired lease does not stand in the way — a dead agent's claim evaporates at read time")]
    public async Task An_expired_lease_does_not_stand_in_the_way_a_dead_agents_claim_evaporates_at_read_time()
    {
        await GivenEvents<NodeClaim>("dogfood/expired",
            new NodeClaimed("dogfood", "expired", "other",
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero)));

        await WhenReceived(new ClaimNode("dogfood/expired", "dogfood", "expired", "claude", Lease));

        ThenEmitted<NodeClaimed>();
        await ThenReadModel<NodeClaim>("dogfood/expired", Specify<NodeClaim>().With(x => x.Agent, "claude"));
    }

    [BobcatSpec(typeof(ReportNode), Domain = "Claims")]
    public async Task Reporting_progress_renews_the_lease_and_records_the_note()
    {
        await GivenEvents<NodeClaim>("dogfood/reporting",
            new NodeClaimed("dogfood", "reporting", "claude", Claimed, FarFuture));

        await WhenReceived(new ReportNode("dogfood/reporting", "claude", "specs are all green", Lease));

        ThenEmitted<ClaimRenewed>();
    }

    [BobcatSpec(typeof(ReleaseNode), Domain = "Claims")]
    public async Task Releasing_a_held_claim_frees_the_node()
    {
        await GivenEvents<NodeClaim>("dogfood/releasing",
            new NodeClaimed("dogfood", "releasing", "claude", Claimed, FarFuture));

        await WhenReceived(new ReleaseNode("dogfood/releasing", "claude"));

        ThenEmitted<ClaimReleased>();
    }
}
