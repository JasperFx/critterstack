using JasperFx.Events.Documents;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A plan stream written by an earlier version carries events for controls that are gone: an expedite, a person's cloud mark,
/// letting agents create issues, and the card's heavy and exclusive toggle. The stream still loads; the first three fold to
/// nothing, and the toggle still sets the node's own <c>uses</c> and <c>exclusive</c>.
/// </summary>
public class EarlierPlanEventsTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("earlier-plan-events");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: earlier
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: fix
            kind: issue
            repo: bobcat
            issue: 565
          - id: suite
            kind: test-run-gate
        """;

    [Fact]
    public async Task a_stream_carrying_events_for_controls_that_are_gone_still_loads()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("earlier", Document, "seed"), ct)).Succeeded.ShouldBeTrue();

        var at = DateTimeOffset.UtcNow;
        await using (var session = _host.Store.LightweightSession())
        {
            session.Events.Append(PlanRecord.KeyFor("earlier"),
                new NodeExpedited("fix", "jeremy", at),
                new NodeMarkedForCloud("fix", "jeremy", at),
                new PlanRealizeIssuesSet(true, "jeremy", at),
                new NodeMachineUseChanged("suite", [MachineResources.Heavy], ExclusiveScope.Machine, "jeremy", at),
                new NodeExpediteWithdrawn("fix", "jeremy", at),
                new NodeCloudMarkWithdrawn("fix", "jeremy", at),
                new NodeMarkedForCloud("fix", "jeremy", at),
                // The go-ahead, gone since critterstack#41.
                new NodeApprovedForAgents("fix", "jeremy", at),
                new NodeApprovalWithdrawn("fix", "jeremy", at),
                new NodeApprovedForAgents("fix", "jeremy", at));
            await session.SaveChangesAsync(ct);
        }

        var plan = (await _host.Plans.LoadAsync(ct)).Find("earlier").ShouldNotBeNull();
        var nodes = PlanStatus.For(plan, await _host.Reader.LoadAsync(ct)).Nodes.ToDictionary(x => x.Id);

        // Nothing keeps "fix" for a cloud agent (critterstack#42).
        nodes["fix"].Stance.ShouldNotBe("held");
        nodes["suite"].Heavy.ShouldBeTrue();
        nodes["suite"].Exclusive.ShouldBeTrue();

        // A go-ahead is no need and holds nothing: the bound issue is free to take.
        nodes["fix"].Needs.ShouldNotContain("go-ahead");
        nodes["fix"].Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Next);

        // And a command still decides against the folded record.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy("earlier", "fix", "merge-on-green", "jeremy"), ct)).EventsAppended.ShouldBe(1);
    }
}
