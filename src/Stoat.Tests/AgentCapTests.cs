using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Plans;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Runner;
using Stoat.Coordination.Observations;
using Wolverine;

namespace Stoat.Tests;

/// <summary>stoat#181: a plan's agent cap is a guarantee, across every runner and every agent working by hand.</summary>
public class AgentCapTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("agent-cap");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private static string document(int nodes)
        => $"""
           schema: 1
           plan: capped
           nodes:
           {string.Join("\n", Enumerable.Range(1, nodes).Select(x => $"  - id: gate-{x}\n    kind: test-run-gate"))}
           """;

    private Task<ClaimResult> claim(string node, string agent)
        => ClaimSender.SendAsync(_host.Bus, new ClaimNode(NodeClaim.KeyFor("capped", node), "capped", node, agent, TimeSpan.FromMinutes(30)), ct);

    private async Task<PlanStatusView> status()
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["capped"];

    private async Task seed(int nodes, int? cap)
    {
        (await send(new ImportPlan("capped", document(nodes), "seed"))).Succeeded.ShouldBeTrue();
        if (cap is not null) (await send(new SetPlanAgentCap("capped", cap, "jeremy"))).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_claim_past_the_cap_is_refused_and_names_who_holds_it()
    {
        await seed(2, cap: 1);
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();

        var refused = await claim("gate-2", "second");

        refused.Succeeded.ShouldBeFalse();
        refused.Capped!.Reason.ShouldBe("this plan runs at most 1 agent at a time, and first on 'gate-1' holds it");
        (await status()).AgentCap.ShouldBe(new AgentCapView(1, 1, [new AgentCapHolder("gate-1", "first")]), new AgentCapComparer());
    }

    private sealed class AgentCapComparer : IEqualityComparer<AgentCapView>
    {
        public bool Equals(AgentCapView? x, AgentCapView? y)
            => x is not null && y is not null && x.Cap == y.Cap && x.InUse == y.InUse && x.Holders.SequenceEqual(y.Holders);

        public int GetHashCode(AgentCapView obj) => obj.Cap;
    }

    [Fact]
    public async Task a_released_claim_frees_its_slot()
    {
        await seed(2, cap: 1);
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor("capped", "gate-1"), "first"), ct)).Released.ShouldBeTrue();

        (await claim("gate-2", "second")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task renewing_a_claim_is_never_refused_by_the_cap()
    {
        await seed(1, cap: 1);
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();

        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task an_uncapped_plan_refuses_nobody()
    {
        await seed(3, cap: null);

        (await Task.WhenAll(claim("gate-1", "a"), claim("gate-2", "b"), claim("gate-3", "c"))).ShouldAllBe(x => x.Succeeded);
        (await status()).AgentCap.ShouldBeNull();
    }

    [Fact]
    public void an_orphaned_claim_takes_no_slot_and_a_stalled_one_does()
    {
        static NodeStatusView holding(string id, string health)
            => new(id, "test-run-gate", id, "waiting", false, null, null, null, null, null, null, []) { ClaimedBy = "agent", ClaimHealth = health };

        var cap = AgentCap.Of(2, [holding("gone", Stoat.Coordination.Sessions.ClaimHealth.Orphaned), holding("idle", Stoat.Coordination.Sessions.ClaimHealth.Stalled)])!;

        cap.InUse.ShouldBe(1);
        cap.Holders.Single().Node.ShouldBe("idle");
    }

    [Fact]
    public async Task a_full_cap_is_the_reason_a_ready_node_is_not_launching()
    {
        await seed(2, cap: 1);
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();
        var runners = new PlanRunnerRegistry(TimeProvider.System, gone: _ => false);
        runners.Register(new PlanRunnerRegistration("capped-1", "capped", "/code/bobcat", "JasperFx/bobcat", "box", 4242, false));

        var stores = await _host.Reader.LoadAsync(ct) with { PlanRunners = new PlanRunnerStateCache(runners.ByPlan()) };
        var launch = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores)["capped"].Nodes.Single(x => x.Id == "gate-2").Launch;

        launch!.Reason.ShouldBe(LaunchReasons.AgentCap);
        launch.Detail.ShouldContain("first on 'gate-1' holds it");
    }

    [Fact]
    public async Task a_full_cap_never_hides_that_no_runner_is_attached()
    {
        await seed(2, cap: 1);
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();

        (await status()).Nodes.Single(x => x.Id == "gate-2").Launch!.Reason.ShouldBe(LaunchReasons.NoRunner);
    }

    [Fact]
    public async Task a_cap_below_one_is_refused_and_clearing_it_lifts_it()
    {
        await seed(2, cap: 1);
        (await send(new SetPlanAgentCap("capped", 0, "jeremy"))).Succeeded.ShouldBeFalse();
        (await claim("gate-1", "first")).Succeeded.ShouldBeTrue();

        (await send(new SetPlanAgentCap("capped", null, "jeremy"))).Succeeded.ShouldBeTrue();

        (await claim("gate-2", "second")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task the_cap_is_never_exported()
    {
        await seed(1, cap: 1);

        PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("capped")!.Document!).ShouldNotContain("agent");
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_raise_the_cap()
    {
        // An agent able to raise the cap could let itself in: the only tool that sets it is the plan's live lead relaying a person (stoat#244).
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("cap")).ShouldBe(["set_agent_cap"]);
    }

    [Fact]
    public void a_runner_launches_no_further_than_what_the_cap_has_free()
    {
        var nodes = Enumerable.Range(1, 3).Select(x => new RunnerNode($"gate-{x}", "test-run-gate", "waiting", true, null)).ToList();
        var none = new HashSet<string>();

        ChapterRun.Decide(nodes, none, new Dictionary<string, int>(), none, new RunnerConfig(3, 1, PlanSlots: 1)).Spawn.Count.ShouldBe(1);
        ChapterRun.Decide(nodes, none, new Dictionary<string, int>(), none, new RunnerConfig(3, 1, PlanSlots: 0)).Spawn.ShouldBeEmpty();
        ChapterRun.Decide(nodes, none, new Dictionary<string, int>(), none, new RunnerConfig(3, 1)).Spawn.Count.ShouldBe(3);
    }
}

/// <summary>
/// The guarantee itself: a rival claim landing between a claim's count and its commit. In-process handlers rarely overlap on
/// their own, so a test that only fires claims at once passes with the guard deleted. This one lands the rival at the exact gap.
/// </summary>
public class AgentCapRaceTests : IAsyncLifetime
{
    private sealed class RivalClaimAfterTheCount(IObservationReader inner, Func<IMessageBus> bus) : IObservationReader
    {
        private readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<bool>?> _armed = new();

        public int Interfered;

        public void Arm() => _armed.Value = new System.Runtime.CompilerServices.StrongBox<bool>(true);

        public async Task<ObservationStores> LoadAsync(CancellationToken ct)
        {
            var stores = await inner.LoadAsync(ct);
            if (_armed.Value is { Value: true } armed)
            {
                // Once: the rival reads the observations too, in this same flow. The snapshot it is handed back predates the rival.
                armed.Value = false;
                Interlocked.Increment(ref Interfered);
                var rival = await bus().InvokeAsync<ClaimResult>(
                    new ClaimNode(NodeClaim.KeyFor("capped", "gate-2"), "capped", "gate-2", "rival", TimeSpan.FromMinutes(30)), ct);
                rival.Succeeded.ShouldBeTrue();
            }

            return stores;
        }
    }

    private StoatHost _host = null!;
    private RivalClaimAfterTheCount _observations = null!;

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("agent-cap-race", opts =>
            opts.Services.AddSingleton<IObservationReader>(sp => _observations = new RivalClaimAfterTheCount(
                ActivatorUtilities.CreateInstance<StoatObservationReader>(sp), sp.GetRequiredService<IMessageBus>)));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task a_claim_that_lost_the_race_is_refused_once_it_counts_again()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("capped", """
            schema: 1
            plan: capped
            nodes:
              - id: gate-1
                kind: test-run-gate
              - id: gate-2
                kind: test-run-gate
            """, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new SetPlanAgentCap("capped", 1, "jeremy"), ct)).Succeeded.ShouldBeTrue();

        _observations.Arm();
        var result = await ClaimSender.SendAsync(_host.Bus,
            new ClaimNode(NodeClaim.KeyFor("capped", "gate-1"), "capped", "gate-1", "first", TimeSpan.FromMinutes(30)), ct);

        _observations.Interfered.ShouldBe(1);
        result.Capped.ShouldNotBeNull();
        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["capped"];
        status.AgentCap!.Holders.Single().Agent.ShouldBe("rival");
    }
}
