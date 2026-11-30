using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>stoat#193: a runner creates the issue for a node a person approved, and only where a person turned that on.</summary>
public class RealizeNodeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("realize-node");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Document =
        """
        schema: 1
        plan: unbound
        repos:
          app: JasperFx/app
        nodes:
          - id: store-work
            kind: issue
            repo: app
            title: The store implementations
        """;

    private async Task<NodeStatusView> node()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["unbound"].Nodes.Single();

    private Task seed() => send(new ImportPlan("unbound", Document, "seed"));

    [Fact]
    public async Task an_unbound_node_takes_a_go_ahead_only_where_a_person_turned_this_on()
    {
        await seed();
        (await node()).Approvable.ShouldBeFalse();

        (await send(new SetRealizeIssues("unbound", true, "jeremy"))).Succeeded.ShouldBeTrue();

        (await node()).Approvable.ShouldBeTrue();
    }

    [Fact]
    public async Task the_issue_a_runner_created_keeps_the_go_ahead()
    {
        await seed();
        await send(new SetRealizeIssues("unbound", true, "jeremy"));
        await send(new ApproveNodeForAgents("unbound", "store-work", "jeremy"));

        (await send(new RealizeNode("unbound", "store-work", 41, "stoat-runner"))).Succeeded.ShouldBeTrue();

        var bound = await node();
        bound.Ref.ShouldBe("JasperFx/app#41");
        bound.ApprovedForAgents!.By.ShouldBe("jeremy");
    }

    [Fact]
    public async Task a_plain_bind_still_clears_the_go_ahead()
    {
        await seed();
        await send(new ApproveNodeForAgents("unbound", "store-work", "jeremy"));

        await send(new BindPlanNode("unbound", "store-work", null, 41, null, "agent"));

        (await node()).ApprovedForAgents.ShouldBeNull();
    }

    [Fact]
    public async Task a_runner_can_never_keep_a_go_ahead_a_person_did_not_allow()
    {
        await seed();
        await send(new ApproveNodeForAgents("unbound", "store-work", "jeremy"));

        // Not turned on.
        (await send(new RealizeNode("unbound", "store-work", 41, "stoat-runner"))).Succeeded.ShouldBeFalse();

        await send(new SetRealizeIssues("unbound", true, "jeremy"));
        await send(new WithdrawNodeApproval("unbound", "store-work", "jeremy"));

        // Turned on, but nobody approved this node.
        (await send(new RealizeNode("unbound", "store-work", 41, "stoat-runner"))).Succeeded.ShouldBeFalse();
    }

    [Fact]
    public async Task a_node_already_bound_is_never_realized_again()
    {
        await seed();
        await send(new SetRealizeIssues("unbound", true, "jeremy"));
        await send(new ApproveNodeForAgents("unbound", "store-work", "jeremy"));
        await send(new RealizeNode("unbound", "store-work", 41, "stoat-runner"));

        (await send(new RealizeNode("unbound", "store-work", 42, "stoat-runner"))).Succeeded.ShouldBeFalse();
        (await node()).Ref.ShouldBe("JasperFx/app#41");
    }

    private static RunnerNode unbound(bool approved, string repo = "JasperFx/app")
        => new("store-work", "issue", "unrealized", true, null, Repo: repo, Approved: approved);

    private static readonly HashSet<string> None = [];

    private static RunnerDecision decide(RunnerNode node, bool realize)
        => ChapterRun.Decide([node], None, new Dictionary<string, int>(), None, new RunnerConfig(1, 1, "JasperFx/app", RealizeIssues: realize));

    [Fact]
    public void a_runner_realizes_only_an_approved_node_in_its_own_repository()
    {
        decide(unbound(approved: true), realize: true).Realize.ShouldBe(["store-work"]);
        decide(unbound(approved: true), realize: true).Spawn.ShouldBeEmpty();

        decide(unbound(approved: false), realize: true).Realize.ShouldBeNull();
        decide(unbound(approved: true), realize: false).Realize.ShouldBeNull();
        decide(unbound(approved: true, repo: "JasperFx/other"), realize: true).Realize.ShouldBeNull();
    }

    [Fact]
    public void the_marker_survives_in_the_body_and_a_number_reads_back_from_either_answer()
    {
        RealizedIssues.Body("cw", "store-work", "The brief.").ShouldContain("stoat-node:cw/store-work");
        RealizedIssues.Body("cw", "store-work", "The brief.").ShouldStartWith("The brief.");
        RealizedIssues.NumberFrom("https://github.com/JasperFx/app/issues/41\n").ShouldBe(41);
        RealizedIssues.NumberFrom("41").ShouldBe(41);
        RealizedIssues.NumberFrom("").ShouldBeNull();
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_let_runners_create_issues()
    {
        // An issue may be public: turning this on is a person's, relayed over MCP only by the plan's live lead (stoat#244).
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("realize")).ShouldBe(["set_realize_issues"]);
    }
}
