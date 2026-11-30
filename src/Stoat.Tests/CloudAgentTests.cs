using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#140: a node kept for a cloud agent. A person's mark (or the plan's own <c>agent: cloud</c>), a runner that never
/// takes a local slot for it and hands it to a cloud launcher when it has one, and a claim that says where its holder runs.
/// Each test refuses one way it could quietly be wrong.
/// </summary>
public class CloudAgentTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("cloud-agents");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("fanout")!, await _host.Reader.LoadAsync(ct))
            .Nodes.Single(x => x.Id == id);

    internal const string Document =
        """
        schema: 1
        plan: fanout
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: polecat-tests
            kind: issue
            repo: bobcat
            issue: 565
          - id: weasel-tests
            kind: issue
            repo: bobcat
            issue: 566
            agent: cloud
          - id: ship
            kind: publish
            package: Bobcat
            bump: minor
        """;

    private async Task seed() => (await send(new ImportPlan("fanout", Document, "seed"))).Succeeded.ShouldBeTrue();

    // ------------------------------------------------------------------- the mark

    [Fact]
    public async Task a_person_marks_a_node_for_the_cloud_and_the_status_says_who()
    {
        await seed();

        (await send(new MarkNodeForCloud("fanout", "polecat-tests", "jeremy"))).EventsAppended.ShouldBe(1);
        (await send(new MarkNodeForCloud("fanout", "polecat-tests", "jeremy"))).EventsAppended.ShouldBe(0);
        var marked = (await node("polecat-tests")).Cloud.ShouldNotBeNull();
        marked.By.ShouldBe("jeremy");
        marked.Declared.ShouldBeFalse();

        (await send(new WithdrawCloudMark("fanout", "polecat-tests", "jeremy"))).EventsAppended.ShouldBe(1);
        (await node("polecat-tests")).Cloud.ShouldBeNull();
        (await node("polecat-tests")).CloudMarkable.ShouldBeTrue();
    }

    [Fact]
    public async Task only_a_node_the_runner_launches_can_be_marked_for_the_cloud()
    {
        await seed();

        var refused = await send(new MarkNodeForCloud("fanout", "ship", "jeremy"));

        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("only the nodes the plan runner launches");
        (await node("ship")).CloudMarkable.ShouldBeFalse();
    }

    [Fact]
    public async Task a_plans_own_agent_cloud_is_a_mark_a_person_cannot_take_back_without_editing_the_node()
    {
        await seed();

        var declared = (await node("weasel-tests")).Cloud.ShouldNotBeNull();
        declared.Declared.ShouldBeTrue();
        declared.By.ShouldBe("plan");

        var refused = await send(new WithdrawCloudMark("fanout", "weasel-tests", "jeremy"));
        refused.Succeeded.ShouldBeFalse();
        refused.Errors.Single().ShouldContain("edit the node");
        (await node("weasel-tests")).Cloud.ShouldNotBeNull();
    }

    [Fact]
    public async Task the_export_carries_the_plans_agent_cloud_and_never_a_persons_mark()
    {
        await seed();
        await send(new MarkNodeForCloud("fanout", "polecat-tests", "jeremy"));

        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("fanout")!.Document!);
        yaml.ShouldContain("agent: cloud");
        yaml.Split("agent: cloud").Length.ShouldBe(2);
        yaml.ShouldNotContain("jeremy");
        (await send(new ImportPlan("fanout", yaml, "file"))).EventsAppended.ShouldBe(0);

        (await node("polecat-tests")).Cloud.ShouldNotBeNull().By.ShouldBe("jeremy");
    }

    [Fact]
    public async Task a_mark_survives_a_change_to_the_node_but_not_binding_it_to_other_work()
    {
        await seed();
        await send(new MarkNodeForCloud("fanout", "polecat-tests", "jeremy"));

        (await send(new ChangePlanNode("fanout",
            new NodeSpec { Id = "polecat-tests", Kind = "issue", Repo = "bobcat", Issue = 565, Title = "Polecat suite", DependsOn = [] },
            "jeremy"))).EventsAppended.ShouldBeGreaterThan(0);
        (await node("polecat-tests")).Cloud.ShouldNotBeNull();

        await send(new BindPlanNode("fanout", "polecat-tests", "JasperFx/bobcat", 999, null, "agent"));
        (await node("polecat-tests")).Cloud.ShouldBeNull();
    }

    // ------------------------------------------------------------------- the claim

    [Fact]
    public async Task a_cloud_claim_says_where_its_holder_runs_and_its_link_and_is_unlinked_by_construction()
    {
        await seed();

        var claimed = await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("fanout", "weasel-tests"), "fanout", "weasel-tests",
            "stoat-runner", NodeClaim.MaxLease, Where: AgentPlacement.Cloud), ct);
        claimed.Succeeded.ShouldBeTrue();

        var view = await node("weasel-tests");
        view.ClaimWhere.ShouldBe("cloud");
        view.ClaimLink.ShouldBeNull();
        view.ClaimHealth.ShouldBe("unlinked");
        view.ClaimHealthReason.ShouldNotBeNull().ShouldContain("a cloud agent");

        // The session's page arrives on a renewal, once the cloud agent knows it.
        (await _host.Bus.InvokeAsync<ReportResult>(new ReportNode(NodeClaim.KeyFor("fanout", "weasel-tests"), "stoat-runner", "cloning",
            NodeClaim.MaxLease, Link: "https://claude.ai/code/session_123"), ct)).Succeeded.ShouldBeTrue();
        (await node("weasel-tests")).ClaimLink.ShouldBe("https://claude.ai/code/session_123");
    }

}

/// <summary>stoat#140's rules that need no host: the YAML word, the placement, the runner's decisions and its prompt.
/// Apart from <see cref="CloudAgentTests"/> so they boot no host each (every host-backed test boots one).</summary>
public class CloudAgentRuleTests
{
    private const string Document = CloudAgentTests.Document;

    [Fact]
    public void agent_is_only_cloud_and_only_on_a_node_the_runner_launches()
    {
        PlanParser.Parse(Document.Replace("agent: cloud", "agent: laptop")).Errors.ShouldContain(x => x.Contains("agent 'laptop' is not one of: cloud"));
        PlanParser.Parse(Document.Replace("    bump: minor", "    bump: minor\n    agent: cloud")).Errors
            .ShouldContain(x => x.Contains("'agent' is for the nodes the plan runner launches"));
    }

    [Fact]
    public void a_done_node_is_never_marked_for_the_cloud()
    {
        var document = PlanParser.Parse(Document).Document!;
        var cache = new GitHubStatusCache();
        cache.Upsert(new GitHubObservation("JasperFx/bobcat#566", "issue", "closed", "t", [], [], [], false, DateTimeOffset.UtcNow));

        var nodes = PlanStatus.For(new RegisteredPlan("fanout", PlanSource.Store, document, null, DateTimeOffset.UtcNow, []),
            ObservationStores.Empty() with { GitHub = cache }).Nodes.ToDictionary(x => x.Id);

        nodes["weasel-tests"].Status.ShouldBe("done");
        nodes["weasel-tests"].Cloud.ShouldBeNull();
        nodes["weasel-tests"].CloudMarkable.ShouldBeFalse();
    }

    [Fact]
    public void a_worker_can_never_send_its_own_node_to_the_cloud()
    {
        // A worker that could send itself to the cloud would take the runner's slot decision out of a person's hands: the mark's
        // only MCP twin is the plan's live lead relaying a person's (stoat#244).
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("cloud")).ShouldBe(["mark_for_cloud"]);
    }

    [Fact]
    public void a_placement_is_cloud_or_nothing_and_a_link_is_a_web_page()
    {
        ClaimPlacement.Problem(null, null).ShouldBeNull();
        ClaimPlacement.Problem("cloud", "https://claude.ai/code/session_1").ShouldBeNull();
        ClaimPlacement.Problem("laptop", null).ShouldNotBeNull();
        ClaimPlacement.Problem(null, "javascript:alert(1)").ShouldNotBeNull();
        ClaimPlacement.Problem(null, "/relative").ShouldNotBeNull();
    }
    // ------------------------------------------------------------------- the runner

}
