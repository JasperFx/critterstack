using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>stoat#199: a node a person does. No agent gets near it, and it needs no go-ahead.</summary>
public class PersonNodeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("person-node");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Document =
        """
        schema: 1
        plan: reviews
        repos:
          app: JasperFx/app
        nodes:
          - id: review-model
            kind: issue
            repo: app
            issue: 1552
            assignee: person
          - id: record-demo
            kind: person
            title: Record the demo
          - id: agent-work
            kind: test-run-gate
          - id: after-demo
            kind: test-run-gate
            depends_on: [record-demo]
        """;

    private async Task<PlanStatusView> status()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["reviews"];

    private async Task<NodeStatusView> node(string id) => (await status()).Nodes.Single(x => x.Id == id);

    private Task seed() => send(new ImportPlan("reviews", Document, "seed"));

    [Fact]
    public async Task both_shapes_read_as_a_persons_and_the_rest_do_not()
    {
        await seed();

        (await node("review-model")).ForPerson.ShouldBeTrue();
        (await node("record-demo")).ForPerson.ShouldBeTrue();
        (await node("agent-work")).ForPerson.ShouldBeFalse();
    }

    [Fact]
    public async Task a_persons_node_takes_no_go_ahead_and_says_nothing_about_a_runner()
    {
        await seed();

        var review = await node("review-model");
        review.Approvable.ShouldBeFalse();
        review.Launch.ShouldBeNull();
    }

    [Fact]
    public async Task only_a_persons_node_can_be_marked_done()
    {
        await seed();

        var refused = await send(new MarkNodeDone("reviews", "agent-work", "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldBe(PersonNode.MarkRefusal);
        (await node("agent-work")).Status.ShouldNotBe("done");
    }

    [Fact]
    public async Task marking_a_kind_person_node_done_frees_what_waits_on_it_and_taking_it_back_holds_it_again()
    {
        await seed();
        (await node("after-demo")).Ready.ShouldBeFalse();

        (await send(new MarkNodeDone("reviews", "record-demo", "jeremy"))).Succeeded.ShouldBeTrue();

        var done = await node("record-demo");
        done.Status.ShouldBe("done");
        done.Detail.ShouldBe("marked done by jeremy");
        (await node("after-demo")).Ready.ShouldBeTrue();

        (await send(new MarkNodeDone("reviews", "record-demo", "jeremy", Done: false))).Succeeded.ShouldBeTrue();
        (await node("record-demo")).Status.ShouldBe("open");
        (await node("after-demo")).Ready.ShouldBeFalse();
    }

    [Fact]
    public async Task an_agent_can_never_take_a_node_back_from_a_person()
    {
        await seed();

        var spec = new NodeSpec { Id = "review-model", Kind = "issue", Repo = "app", Issue = 1552, DependsOn = [] };

        var refused = await send(new ChangePlanNode("reviews", spec, "agent", FromAgent: true));
        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("a person's");

        // A person can.
        (await send(new ChangePlanNode("reviews", spec, "jeremy"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_persons_node_exports_and_goes_back_in_unchanged()
    {
        await seed();
        await send(new MarkNodeDone("reviews", "record-demo", "jeremy"));

        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("reviews")!.Document!);

        yaml.ShouldContain("assignee: person");
        yaml.ShouldContain("kind: person");
        yaml.ShouldNotContain("marked");
        (await send(new ImportPlan("reviews", yaml, "seed"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void a_runner_never_launches_a_persons_node()
    {
        var nodes = new[]
        {
            new RunnerNode("review-model", "issue", "open", true, null, Repo: "JasperFx/app", Approved: true, ForPerson: true),
            new RunnerNode("agent-work", "test-run-gate", "waiting", true, null)
        };
        var none = new HashSet<string>();

        ChapterRun.Decide(nodes, none, new Dictionary<string, int>(), none, new RunnerConfig(3, 1)).Spawn.Select(x => x.NodeId).ShouldBe(["agent-work"]);
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_mark_a_persons_node_done()
    {
        // stoat#244: the mark's only MCP twin is the lead's relay, which LeadRelayTests refuses to anyone but the plan's live lead.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("mark") || x.Contains("done")).ShouldContain("mark_person_node_done");
    }
}
