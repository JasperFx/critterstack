using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#140: a node the plan keeps for a cloud agent (its own <c>agent: cloud</c>), and a claim that says where its holder
/// runs. Each test refuses one way it could quietly be wrong.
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

    // ------------------------------------------------------------------- the plan's word

    [Fact]
    public async Task only_the_plans_own_agent_cloud_keeps_a_node_for_a_cloud_agent()
    {
        await seed();

        var declared = (await node("weasel-tests")).Cloud.ShouldNotBeNull();
        declared.Declared.ShouldBeTrue();
        declared.By.ShouldBe("plan");
        (await node("weasel-tests")).Launch.ShouldBeNull();

        (await node("polecat-tests")).Cloud.ShouldBeNull();
    }

    [Fact]
    public async Task the_export_carries_the_plans_agent_cloud_and_imports_back_as_no_change()
    {
        await seed();

        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("fanout")!.Document!);
        yaml.Split("agent: cloud").Length.ShouldBe(2);
        (await send(new ImportPlan("fanout", yaml, "file"))).EventsAppended.ShouldBe(0);
    }

    // ------------------------------------------------------------------- the claim

    [Fact]
    public async Task a_cloud_claim_says_where_its_holder_runs_and_its_link_and_is_unlinked_by_construction()
    {
        await seed();

        var claimed = await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("fanout", "weasel-tests"), "fanout", "weasel-tests",
            "worker", NodeClaim.MaxLease, Where: AgentPlacement.Cloud), ct);
        claimed.Succeeded.ShouldBeTrue();

        var view = await node("weasel-tests");
        view.ClaimWhere.ShouldBe("cloud");
        view.ClaimLink.ShouldBeNull();
        view.ClaimHealth.ShouldBe("unlinked");
        view.ClaimHealthReason.ShouldNotBeNull().ShouldContain("a cloud agent");

        // The session's page arrives on a renewal, once the cloud agent knows it.
        (await _host.Bus.InvokeAsync<ReportResult>(new ReportNode(NodeClaim.KeyFor("fanout", "weasel-tests"), "worker", "cloning",
            NodeClaim.MaxLease, Link: "https://claude.ai/code/session_123"), ct)).Succeeded.ShouldBeTrue();
        (await node("weasel-tests")).ClaimLink.ShouldBe("https://claude.ai/code/session_123");
    }

}

/// <summary>stoat#140's rules that need no host: the YAML word and the placement.
/// Apart from <see cref="CloudAgentTests"/> so they boot no host each (every host-backed test boots one).</summary>
public class CloudAgentRuleTests
{
    private const string Document = CloudAgentTests.Document;

    [Fact]
    public void agent_is_only_cloud_and_only_on_a_node_an_agent_works()
    {
        PlanParser.Parse(Document.Replace("agent: cloud", "agent: laptop")).Errors.ShouldContain(x => x.Contains("agent 'laptop' is not one of: cloud"));
        PlanParser.Parse(Document.Replace("    bump: minor", "    bump: minor\n    agent: cloud")).Errors
            .ShouldContain(x => x.Contains("'agent' is for the nodes an agent works"));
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
}
