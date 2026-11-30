using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Runner;
using Wolverine;

namespace Stoat.Tests;

/// <summary>stoat#221: a node that keeps the machine to itself, waits for it to drain, and holds every other claim in every plan meanwhile.</summary>
public class ExclusiveNodeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("exclusive");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    internal const string Work = """
        schema: 1
        plan: work
        repos:
          app: JasperFx/marten
        nodes:
          - id: build
            kind: test-run-gate
            repo: app
          - id: suite
            kind: test-run-gate
            repo: app
        """;

    internal const string Stress = """
        schema: 1
        plan: stress
        repos:
          app: JasperFx/marten
        nodes:
          - id: stress
            kind: test-run-gate
            repo: app
            exclusive: machine
        """;

    private async Task seed()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("work", Work, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("stress", Stress, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    private Task<ClaimResult> claim(string plan, string node, string agent = "worker")
        => ClaimSender.SendAsync(_host.Bus, new ClaimNode(NodeClaim.KeyFor(plan, node), plan, node, agent, TimeSpan.FromMinutes(30)), ct);

    private Task release(string plan, string node, string agent = "worker")
        => _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor(plan, node), agent), ct);

    /// <summary>The statuses with a runner in each plan, so a ready node's launch reads as a runner would act on it.</summary>
    private async Task<IReadOnlyDictionary<string, PlanStatusView>> withRunners(params string[] plans)
    {
        var runners = new PlanRunnerRegistry(TimeProvider.System, gone: _ => false);
        foreach (var plan in plans)
            runners.Register(new PlanRunnerRegistration($"{plan}-1", plan, "/code/marten", "JasperFx/marten", "box", 4242, false));
        var stores = await _host.Reader.LoadAsync(ct) with
        {
            PlanRunners = new PlanRunnerStateCache(runners.ByPlan(), plans.ToDictionary(x => x, x => runners.All().Where(r => r.Plan == x).ToList() as IReadOnlyList<PlanRunnerView>))
        };
        return PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores);
    }

    [Fact]
    public async Task another_agent_never_claims_while_an_exclusive_node_holds_the_machine()
    {
        await seed();
        (await claim("stress", "stress", "stresser")).Succeeded.ShouldBeTrue();

        var refused = await claim("work", "build");

        refused.Succeeded.ShouldBeFalse();
        refused.Held.ShouldBe("the machine is reserved for stress/stress, which is running alone");
    }

    [Fact]
    public async Task an_exclusive_node_never_launches_while_another_claim_is_live()
    {
        await seed();
        (await claim("work", "build")).Succeeded.ShouldBeTrue();

        var draining = await claim("stress", "stress", "stresser");

        draining.Succeeded.ShouldBeFalse();
        draining.Held!.ShouldContain("waiting for the machine to drain");
        draining.Held.ShouldContain("worker on work/build");

        await release("work", "build");
        (await claim("stress", "stress", "stresser")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task an_exclusive_node_waits_for_a_gate_run_on_this_machine_even_one_run_by_hand()
    {
        await seed();
        using var self = Process.GetCurrentProcess();
        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted("work", "suite", Guid.NewGuid(), null, "dotnet test", null, false,
            Environment.MachineName, Environment.ProcessId, new DateTimeOffset(self.StartTime)), ct)).Appended.ShouldBeTrue();

        var draining = await claim("stress", "stress", "stresser");

        draining.Held!.ShouldContain("a gate run on work/suite");
    }

    [Fact]
    public async Task an_exclusive_node_the_runner_would_not_launch_reserves_nothing()
    {
        await seed();

        // No runner: nothing would launch it, so it holds nobody back.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("stress", Stress, "seed"), ct)).Succeeded.ShouldBeTrue();
        PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["work"].Reservation.ShouldBeNull();
        (await claim("work", "build")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_ready_exclusive_node_a_runner_would_launch_holds_every_other_launch()
    {
        await seed();

        var statuses = await withRunners("work", "stress");

        statuses["work"].Reservation!.Node.ShouldBe("stress");
        statuses["work"].Nodes.Single(x => x.Id == "build").Launch!.Reason.ShouldBe(LaunchReasons.Exclusive);
        statuses["stress"].Nodes.Single().Launch!.Reason.ShouldBe(LaunchReasons.Next);
    }

    [Fact]
    public async Task a_held_exclusive_node_says_what_it_is_waiting_for()
    {
        await seed();
        (await claim("work", "build")).Succeeded.ShouldBeTrue();

        var statuses = await withRunners("work", "stress");

        var launch = statuses["stress"].Nodes.Single().Launch!;
        launch.Reason.ShouldBe(LaunchReasons.Draining);
        launch.Detail.ShouldContain("1 other piece of work is still running (worker on work/build)");
        statuses["work"].Nodes.Single(x => x.Id == "suite").Launch!.Detail.ShouldContain("which runs alone once 1 other piece of work finishes");
    }

    [Fact]
    public async Task a_runner_skips_a_node_the_reservation_holds_and_says_why()
    {
        var nodes = new List<RunnerNode>
        {
            new("build", "test-run-gate", "waiting", true, null, Reserved: "ready, but the machine is reserved for stress/stress, which is running alone"),
            new("suite", "test-run-gate", "waiting", true, null)
        };
        var none = new HashSet<string>();

        var decision = ChapterRun.Decide(nodes, none, new Dictionary<string, int>(), none, new RunnerConfig(2, 1));

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["suite"]);
        decision.Skipped.Single().Reason.ShouldContain("reserved for stress/stress");
    }

    [Fact]
    public void exclusive_is_refused_on_a_node_the_runner_does_not_launch_and_for_any_other_value()
    {
        var publish = PlanParser.Parse("""
            schema: 1
            plan: p
            nodes:
              - id: ship
                kind: publish
                package: Marten
                bump: minor
                exclusive: machine
            """);
        publish.Errors.ShouldContain(x => x.Contains("'exclusive' is for the nodes the plan runner launches"));

        var other = PlanParser.Parse("""
            schema: 1
            plan: p
            nodes:
              - id: gate
                kind: test-run-gate
                exclusive: repository
            """);
        other.Errors.ShouldContain(x => x.Contains("exclusive 'repository' is not one of: machine"));
    }

    [Fact]
    public async Task exporting_an_exclusive_node_and_importing_it_back_appends_nothing()
    {
        await seed();
        var registry = await _host.Plans.LoadAsync(ct);
        var exported = PlanParser.Export(registry.Find("stress")!.Document!);
        exported.ShouldContain("exclusive: machine");

        var again = await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("stress", exported, "seed"), ct);

        again.EventsAppended.ShouldBe(0);
    }

    [Fact]
    public void a_start_answer_names_the_reservation_and_an_older_answer_names_none()
    {
        GateExec.Reserved("""{"runId":"x","recorded":true,"reserved":"the machine is reserved for stress/stress, which is running alone"}""")
            .ShouldBe("the machine is reserved for stress/stress, which is running alone");
        GateExec.Reserved("""{"runId":"x","recorded":true}""").ShouldBeNull();
        GateExec.Reserved("not json").ShouldBeNull();
    }
}

/// <summary>stoat#221: an exclusive claim and an ordinary one landing together cannot both count an empty machine.</summary>
public class ExclusiveNodeRaceTests : IAsyncLifetime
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
                // Once: the rival claims in this same flow, after the exclusive claim fetched its streams and before it counts.
                armed.Value = false;
                Interlocked.Increment(ref Interfered);
                var rival = await bus().InvokeAsync<ClaimResult>(
                    new ClaimNode(NodeClaim.KeyFor("work", "build"), "work", "build", "rival", TimeSpan.FromMinutes(30)), ct);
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
        _host = await StoatHost.StartAsync("exclusive-race", opts =>
            opts.Services.AddSingleton<IObservationReader>(sp => _observations = new RivalClaimAfterTheCount(
                ActivatorUtilities.CreateInstance<StoatObservationReader>(sp), sp.GetRequiredService<IMessageBus>)));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task an_exclusive_claim_that_lost_the_race_waits_for_the_rival_it_counts_again()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("work", ExclusiveNodeTests.Work, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("stress", ExclusiveNodeTests.Stress, "seed"), ct)).Succeeded.ShouldBeTrue();

        _observations.Arm();
        var result = await ClaimSender.SendAsync(_host.Bus,
            new ClaimNode(NodeClaim.KeyFor("stress", "stress"), "stress", "stress", "stresser", TimeSpan.FromMinutes(30)), ct);

        _observations.Interfered.ShouldBe(1);
        result.Succeeded.ShouldBeFalse();
        result.Held!.ShouldContain("rival on work/build");
    }
}
