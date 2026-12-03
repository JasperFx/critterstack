using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;
using Stoat.Coordination.Plans;
using Wolverine.Tracking;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// #17 — the Plans domain, through the same commands the MCP tools and the REST endpoints send:
/// building a plan, the refusals that keep it a DAG, references across plans, the import diff, and
/// one deliberate quirk of the ready rule pinned as a sentence on purpose.
/// </summary>
/// <remarks>
/// <para>
/// In code for the same reason as <see cref="ObservationSpecs"/>: a command carries a whole
/// <see cref="NodeSpec"/>, and a node's arranged history is a nested <see cref="PlanNode"/>. The act
/// is <see cref="WhenSent"/> rather than <see cref="StoreSpec.WhenReceived"/>, because a plan command
/// answers with a <see cref="PlanCommandResult"/> whose <c>Errors</c> ARE the refusal's reason, and
/// the reason is the half of a refusal worth specifying. It still goes through the shared act
/// bracket, so <c>ThenEventIsEmitted</c> and <c>ThenCommandRefused</c> read exactly as they do after
/// a plain receive.
/// </para>
/// <para>
/// Each scenario is one slice: the arrange is the plan's own events, the act is one command. That is
/// the Event Modeling shape, and it is what lets a scenario bind as that slice's specification.
/// </para>
/// </remarks>
[BobcatFeature("Plan"), BobcatScenario]
public class PlanSpecs(SpecHost spec) : StoreSpec(spec)
{
    private static readonly DateTimeOffset At = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Send a plan command through the real bus and keep its reply.</summary>
    [BobcatStep("{command} is sent", Keyword = "When")]
    public Task<PlanCommandResult?> WhenSent(object command)
        => Act(async () => (await Host.InvokeMessageAndWaitAsync<PlanCommandResult>(command)).Item2);

    private static string stream(string slug) => PlanRecord.KeyFor(slug);

    private static PlanCreated created(string slug, string? title = null) =>
        new(slug, title ?? slug, null, new Dictionary<string, string>(), "spec", At, "#4f7cff");

    private static NodeAdded added(string id, PlanNodeKind kind = PlanNodeKind.Issue, params string[] dependsOn) =>
        new(new PlanNode
        {
            Id = id,
            Kind = kind,
            Title = id,
            Repo = kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest ? "JasperFx/stoat" : null,
            Merge = kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest ? MergePolicy.ManualReview : null,
            DependsOn = dependsOn
        }, "spec", At);

    private static NodeSpec issueSpec(string id, params string[] dependsOn) =>
        new() { Id = id, Kind = "issue", Repo = "JasperFx/stoat", DependsOn = dependsOn.ToList() };

    /// <summary>The refusal's reason.</summary>
    private static void mentions(PlanCommandResult? result, string fragment)
    {
        var errors = result?.Errors ?? [];
        errors.ShouldContain(e => e.Contains(fragment, StringComparison.Ordinal),
            $"expected a refusal mentioning \"{fragment}\", got: {(errors.Count == 0 ? "no errors" : string.Join(" | ", errors))}");
    }

    // ------------------------------------------------------------------- building a plan

    [Fact]
    [BobcatSlice(SliceType = typeof(CreatePlan), Domain = "Plans")]
    public async Task Creating_a_plan_starts_its_stream()
    {
        // Given no plan called 'coord'
        await GivenNoEvents(typeof(PlanRecord), stream("coord"));

        // When a coordinator creates it
        await WhenSent(new CreatePlan("coord", "Coordination", null, null, "spec"));

        // Then PlanCreated is emitted
        ThenEventIsEmitted(typeof(PlanCreated));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(CreatePlan), Domain = "Plans")]
    public async Task Creating_a_plan_that_already_exists_is_refused_and_says_what_to_do_instead()
    {
        // Given a plan called 'coord'
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"));

        // When someone creates 'coord' again
        var result = await WhenSent(new CreatePlan("coord", "Again", null, null, "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal points at change_plan and import_plan
        mentions(result, "already exists — change_plan");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(AddPlanNode), Domain = "Plans")]
    public async Task Adding_a_node_appends_it()
    {
        // Given a plan with one issue node
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"), added("design"));

        // When an agent adds a node that depends on it
        await WhenSent(new AddPlanNode("coord", issueSpec("build", "design"), "spec"));

        // Then NodeAdded is emitted
        ThenEventIsEmitted(typeof(NodeAdded));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(AddPlanNode), Domain = "Plans")]
    public async Task A_node_depending_on_a_node_that_is_not_there_is_refused()
    {
        // A silently ignored typo in depends_on is a dependency edge that never existed.

        // Given a plan with one issue node
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"), added("design"));

        // When an agent adds a node depending on 'desing'
        var result = await WhenSent(new AddPlanNode("coord", issueSpec("build", "desing"), "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal names the unknown node
        mentions(result, "depends on unknown node 'desing'");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(AddPlanNode), Domain = "Plans")]
    public async Task A_field_that_does_not_apply_to_the_nodes_kind_is_refused_not_ignored()
    {
        // A publish node carrying a manifest is a misunderstanding of the model (a manifest is where a CONSUMER's pin lives), and it
        // should surface at the command rather than render as a half-sensible node. A publish may name its repo.

        // Given a plan
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"));

        // When an agent adds a publish node with a manifest
        var result = await WhenSent(new AddPlanNode("coord",
            new NodeSpec { Id = "ship", Kind = "publish", Package = "Fisher", Version = "1.10.0", Manifest = "Directory.Packages.props" },
            "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal names the field
        mentions(result, "'manifest' does not apply to this node kind");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(LinkPlanNodes), Domain = "Plans")]
    public async Task Linking_two_nodes_adds_the_edge()
    {
        // Given a plan with two unrelated nodes
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"), added("design"), added("build"));

        // When build is linked to depend on design
        await WhenSent(new LinkPlanNodes("coord", "build", "design", "spec"));

        // Then DependencyAdded is emitted
        ThenEventIsEmitted(typeof(DependencyAdded));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(LinkPlanNodes), Domain = "Plans")]
    public async Task An_edge_that_would_close_a_cycle_is_refused_with_the_cycle_spelled_out()
    {
        // Given a plan where build depends on design
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"), added("design"),
            added("build", PlanNodeKind.Issue, "design"));

        // When design is linked to depend on build
        var result = await WhenSent(new LinkPlanNodes("coord", "design", "build", "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal is the whole path, not 'a cycle somewhere'
        mentions(result, "dependency cycle: ");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(BindPlanNode), Domain = "Plans")]
    public async Task Binding_an_unbound_issue_node_to_a_real_issue_records_the_binding()
    {
        // Given a plan whose issue node names no issue yet
        await GivenEvents(typeof(PlanRecord), stream("coord"), created("coord"), added("design"));

        // When an agent binds it to JasperFx/stoat#17
        await WhenSent(new BindPlanNode("coord", "design", "JasperFx/stoat", 17, null, "spec"));

        // Then NodeBound is emitted
        ThenEventIsEmitted(typeof(NodeBound));
    }

    // ------------------------------------------------------------------- across plans

    [Fact]
    [BobcatSlice(SliceType = typeof(AddPlanNode), Domain = "Plans")]
    public async Task A_node_may_depend_on_a_node_another_plan_owns()
    {
        // Given an upstream plan that ships Fisher
        await GivenEvents(typeof(PlanRecord), stream("upstream"), created("upstream"), added("ship"));

        // And a downstream plan
        await GivenEvents(typeof(PlanRecord), stream("downstream"), created("downstream"));

        // When a downstream node is added depending on upstream/ship
        await WhenSent(new AddPlanNode("downstream", issueSpec("take", "upstream/ship"), "spec"));

        // Then NodeAdded is emitted
        ThenEventIsEmitted(typeof(NodeAdded));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(AddPlanNode), Domain = "Plans")]
    public async Task A_reference_to_a_node_no_active_plan_has_is_refused()
    {
        // Given an upstream plan that ships Fisher
        await GivenEvents(typeof(PlanRecord), stream("upstream"), created("upstream"), added("ship"));

        // And a downstream plan
        await GivenEvents(typeof(PlanRecord), stream("downstream"), created("downstream"));

        // When a downstream node is added depending on upstream/shipp
        var result = await WhenSent(new AddPlanNode("downstream", issueSpec("take", "upstream/shipp"), "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal names the reference
        mentions(result, "depends on 'upstream/shipp', which is not a node in an active plan");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(LinkPlanNodes), Domain = "Plans")]
    public async Task A_cycle_across_two_plans_is_refused_with_the_path_through_both()
    {
        // Given a downstream plan whose take depends on upstream/ship
        await GivenEvents(typeof(PlanRecord), stream("downstream"), created("downstream"),
            added("take", PlanNodeKind.Issue, "upstream/ship"));

        // And the upstream plan that owns ship
        await GivenEvents(typeof(PlanRecord), stream("upstream"), created("upstream"), added("ship"));

        // When upstream's ship is linked to depend on downstream/take
        var result = await WhenSent(new LinkPlanNodes("upstream", "ship", "downstream/take", "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal spells the cycle across plans
        mentions(result, "dependency cycle across plans: ");
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(RemovePlanNode), Domain = "Plans")]
    public async Task A_node_another_plan_borrows_cannot_be_removed_from_under_it()
    {
        // Dependents in OTHER plans count just the same: a borrowed junction is still a junction, and
        // dropping an edge is a decision, never a side effect of tidying another plan.

        // Given a downstream plan whose take depends on upstream/ship
        await GivenEvents(typeof(PlanRecord), stream("downstream"), created("downstream"),
            added("take", PlanNodeKind.Issue, "upstream/ship"));

        // And the upstream plan that owns ship
        await GivenEvents(typeof(PlanRecord), stream("upstream"), created("upstream"), added("ship"));

        // When someone removes upstream's ship
        var result = await WhenSent(new RemovePlanNode("upstream", "ship", "spec"));

        // Then nothing is appended
        ThenCommandRefused();

        // And the refusal names the dependent in the other plan
        mentions(result, "is depended on by downstream/take");
    }

    // ------------------------------------------------------------------- import

    private const string Document =
        """
        schema: 1
        plan: imported
        title: Imported
        nodes:
          - id: design
            kind: issue
            repo: JasperFx/stoat
          - id: build
            kind: issue
            repo: JasperFx/stoat
            depends_on: [design]
        """;

    [Fact]
    [BobcatSlice(SliceType = typeof(ImportPlan), Domain = "Plans")]
    public async Task Importing_the_same_document_twice_appends_nothing_the_second_time()
    {
        // A plan file is imported again whenever it is edited (critterstack plan import, import_plan), so an
        // unchanged document has to be a no-op — or every import would grow the plan's stream.

        // Given no plan called 'imported'
        await GivenNoEvents(typeof(PlanRecord), stream("imported"));

        // When the document is imported
        await WhenSent(new ImportPlan("imported", Document, "spec"));

        // Then the plan is created with its nodes
        ThenEventIsEmitted(typeof(NodeAdded));

        // When the same document is imported again
        await WhenSent(new ImportPlan("imported", Document, "spec"));

        // Then nothing is appended
        ThenNoEvents();
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(ImportPlan), Domain = "Plans")]
    public async Task A_directory_import_never_changes_a_plan_the_store_already_has()
    {
        // The store is the master copy: a stale file must neither delete work authored over the API
        // or MCP nor overwrite an edit made there since.

        // Given an imported plan since retitled and given a node over the API
        await GivenEvents(typeof(PlanRecord), stream("imported"), created("imported", "Retitled over the API"), added("design"),
            added("build", PlanNodeKind.Issue, "design"), added("hotfix"));

        // When the older file is imported as a seed (the shape the plans folder used, gone since critterstack#43)
        await WhenSent(new ImportPlan("imported", Document, "spec", SeedOnly: true));

        // Then nothing is appended — no header change back to the file's title, no NodeRemoved
        ThenNoEvents();

        // And the stored plan is exactly as it was
        var plan = await Document<PlanRecord>(stream("imported"));
        plan.Title.ShouldBe("Retitled over the API");
        plan.Nodes.ShouldContain(n => n.Id == "hotfix");
    }

    // ------------------------------------------------------------------- the ready rule

    private record StatusNode(string Id, string Status, bool Ready);
    private record StatusBody(List<StatusNode> Nodes);

    [Fact]
    public async Task A_test_run_gate_nobody_can_see_the_evidence_for_is_ready_on_purpose()
    {
        // The documented quirk, pinned as a deliberate sentence so changing it is a decision rather
        // than a side effect. Ready is "not done/missing/running, and every dependency done", which
        // makes an UNKNOWN node ready. For a gate that is defensible: if Bobcat is not answering, no
        // suite is running, so launching one IS the action. If it ever surprises someone, this is the
        // scenario that has to change first.

        // Given a plan with a single test-run gate and no run evidence at all
        await GivenEvents(typeof(PlanRecord), stream("gated"), created("gated"), added("suite", PlanNodeKind.TestRunGate));

        // When anyone asks for the plan's status
        var status = await Host.GetAsJson<StatusBody>("/api/plans/gated/status");

        // Then the gate is unknown
        status!.Nodes.Single().Status.ShouldBe("unknown");

        // And it is ready
        status.Nodes.Single().Ready.ShouldBeTrue();
    }
}
