using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A claim that says where its holder runs: a cloud agent claims <c>where: cloud</c> with its session's page. A plan's
/// <c>agent: cloud</c> no longer holds a node back (critterstack#42). Each test refuses one way it could quietly be wrong.
/// </summary>
public class CloudAgentTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("cloud-agents");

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

    // ------------------------------------------------------------------- the plan's word, gone (critterstack#42)

    [Fact]
    public async Task a_plans_agent_cloud_holds_nothing_back_and_the_export_drops_it()
    {
        await seed();

        (await node("weasel-tests")).Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Next);
        (await node("weasel-tests")).Stance.ShouldNotBe("held");

        var yaml = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("fanout")!.Document!);
        yaml.ShouldNotContain("agent: cloud");
        (await send(new ImportPlan("fanout", yaml, "file"))).EventsAppended.ShouldBe(0);
    }

    // ------------------------------------------------------------------- the claim

    [Fact]
    public async Task a_cloud_claim_says_where_its_holder_runs_and_its_link_and_is_unlinked_by_construction()
    {
        await seed();

        var claimed = await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("fanout", "weasel-tests"), "fanout", "weasel-tests",
            "worker", NodeClaim.MaxLease, Where: ClaimPlacement.Cloud), ct);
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

/// <summary>The cloud agent's rules that need no host: the YAML word, ignored, and the claim's placement.
/// Apart from <see cref="CloudAgentTests"/> so they boot no host each (every host-backed test boots one).</summary>
public class CloudAgentRuleTests
{
    private const string Document = CloudAgentTests.Document;

    [Fact]
    public void agent_on_a_node_is_read_and_ignored_with_a_warning()
    {
        var parsed = PlanParser.Parse(Document.Replace("agent: cloud", "agent: laptop"));
        parsed.Errors.ShouldBeEmpty();
        parsed.Warnings.ShouldContain(x => x.StartsWith("node 'weasel-tests': 'agent' is ignored"));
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
