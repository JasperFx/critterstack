using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Wolverine;

namespace Stoat.Tests;

/// <summary>
/// stoat#191: a resource the whole machine shares. On nov-5-releases the Polecat and Wolverine local gates ran their heavy suites at once and overloaded the
/// box; an exclusive node (#221) would have stopped everything. A heavy node runs one at a time across every plan, runner and repository, and light work carries on.
/// stoat#204: a gate still running holds what its node held, whoever released the claim, and a report meanwhile says the gate has no result yet.
/// </summary>
public class MachineResourceTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("machine-resources");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    internal const string Polecat = """
        schema: 1
        plan: polecat
        repos:
          app: JasperFx/polecat
        nodes:
          - id: pc-gate
            kind: test-run-gate
            repo: app
            uses: [heavy]
        """;

    internal const string Wolverine = """
        schema: 1
        plan: wolverine
        repos:
          app: JasperFx/wolverine
        nodes:
          - id: wv-gate
            kind: test-run-gate
            repo: app
            uses: [heavy]
          - id: wv-light
            kind: test-run-gate
            repo: app
        """;

    internal async Task seed()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("polecat", Polecat, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("wolverine", Wolverine, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    private Task<ClaimResult> claim(string plan, string node, string agent = "worker")
        => ClaimSender.SendAsync(_host.Bus, new ClaimNode(NodeClaim.KeyFor(plan, node), plan, node, agent, TimeSpan.FromMinutes(30)), ct);

    private Task<ReleaseResult> release(string plan, string node, string agent = "worker")
        => _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(NodeClaim.KeyFor(plan, node), agent), ct);

    /// <summary>A gate run started on this host by this (live) process, as `stoat gate exec` records one.</summary>
    private async Task<(Guid RunId, GateCommandResult Result)> startGate(string plan, string node, bool wait = false)
    {
        using var self = Process.GetCurrentProcess();
        var runId = Guid.NewGuid();
        var result = await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted(plan, node, runId, null, "./build.sh LocalGate", null, false,
            Environment.MachineName, Environment.ProcessId, new DateTimeOffset(self.StartTime), wait), ct);
        return (runId, result);
    }

    private async Task<IReadOnlyDictionary<string, PlanStatusView>> withRunners(params string[] plans)
    {
        var runners = new PlanRunnerRegistry(TimeProvider.System, gone: _ => false);
        foreach (var plan in plans)
            runners.Register(new PlanRunnerRegistration($"{plan}-1", plan, $"/code/{plan}", $"JasperFx/{plan}", "box", 4242, false));
        var stores = await _host.Reader.LoadAsync(ct) with
        {
            PlanRunners = new PlanRunnerStateCache(runners.ByPlan(), plans.ToDictionary(x => x, x => runners.All().Where(r => r.Plan == x).ToList() as IReadOnlyList<PlanRunnerView>))
        };
        return PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores);
    }

    [Fact]
    public async Task a_second_heavy_node_waits_while_light_work_carries_on()
    {
        await seed();
        (await claim("polecat", "pc-gate", "polecat-worker")).Succeeded.ShouldBeTrue();

        var held = await claim("wolverine", "wv-gate");
        held.Succeeded.ShouldBeFalse();
        held.Held!.ShouldStartWith("waiting on heavy, held by polecat/pc-gate for ");

        (await claim("wolverine", "wv-light")).Succeeded.ShouldBeTrue();

        (await release("polecat", "pc-gate", "polecat-worker")).Released.ShouldBeTrue();
        (await claim("wolverine", "wv-gate")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_released_claim_never_releases_a_resource_its_running_gate_still_holds()
    {
        await seed();
        (await claim("polecat", "pc-gate", "polecat-worker")).Succeeded.ShouldBeTrue();
        var (runId, started) = await startGate("polecat", "pc-gate");
        started.Appended.ShouldBeTrue();

        // The worker reported and exited with its gate still running (stoat#204), and the runner released its claim.
        var released = await release("polecat", "pc-gate", "polecat-worker");
        released.Released.ShouldBeTrue();
        released.GateRunning!.ShouldContain("still running");

        (await claim("wolverine", "wv-gate")).Held!.ShouldContain("held by polecat/pc-gate");

        await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("polecat", "pc-gate", runId, 0), ct);
        (await claim("wolverine", "wv-gate")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_heavy_gate_started_by_hand_waits_for_room_and_is_never_refused()
    {
        await seed();
        (await claim("polecat", "pc-gate", "polecat-worker")).Succeeded.ShouldBeTrue();

        var (_, waiting) = await startGate("wolverine", "wv-gate", wait: true);
        waiting.Succeeded.ShouldBeTrue();
        waiting.Appended.ShouldBeFalse();
        waiting.WaitFor!.ShouldStartWith("waiting on heavy, held by polecat/pc-gate");

        // --no-wait, or an older gate exec: recorded whatever holds it, since gate exec never fails the command.
        var (_, now) = await startGate("wolverine", "wv-gate");
        now.Appended.ShouldBeTrue();
        now.WaitFor.ShouldBeNull();
    }

    [Fact]
    public async Task a_heavy_gate_run_by_hand_holds_the_resource_against_a_claim()
    {
        await seed();
        (await startGate("polecat", "pc-gate")).Result.Appended.ShouldBeTrue();

        (await claim("wolverine", "wv-gate")).Held!.ShouldContain("held by polecat/pc-gate");
    }

    [Fact]
    public async Task a_ready_heavy_node_says_who_holds_the_resource_and_the_runner_skips_it()
    {
        await seed();
        (await claim("polecat", "pc-gate", "polecat-worker")).Succeeded.ShouldBeTrue();

        var statuses = await withRunners("polecat", "wolverine");
        var wolverine = statuses["wolverine"];
        var gate = wolverine.Nodes.Single(x => x.Id == "wv-gate");
        gate.Launch!.Reason.ShouldBe(LaunchReasons.MachineResource);
        gate.Launch.Detail.ShouldBe("ready, and waiting on heavy, held by polecat/pc-gate for under a minute");
        gate.WaitingOn!.ShouldContain(MachineResources.Heavy);
        wolverine.Nodes.Single(x => x.Id == "wv-light").Launch!.Reason.ShouldBe(LaunchReasons.Next);

        var heavy = wolverine.MachineResources!.Single();
        heavy.Name.ShouldBe(MachineResources.Heavy);
        heavy.Capacity.ShouldBe(1);
        heavy.Holders.Single().Node.ShouldBe("pc-gate");
    }

    [Fact]
    public async Task a_report_while_the_nodes_gate_is_still_running_says_the_gate_has_no_result_yet()
    {
        await seed();
        (await claim("polecat", "pc-gate", "polecat-worker")).Succeeded.ShouldBeTrue();
        var (runId, _) = await startGate("polecat", "pc-gate");

        var report = await _host.Bus.InvokeAsync<ReportResult>(
            new ReportNode(NodeClaim.KeyFor("polecat", "pc-gate"), "polecat-worker", "recorded step CommitGate", TimeSpan.FromMinutes(30)), ct);
        report.Succeeded.ShouldBeTrue();
        report.GateRunning!.ShouldContain("has no result until");

        await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("polecat", "pc-gate", runId, 1), ct);
        var after = await _host.Bus.InvokeAsync<ReportResult>(
            new ReportNode(NodeClaim.KeyFor("polecat", "pc-gate"), "polecat-worker", "gate failed, fixing", TimeSpan.FromMinutes(30)), ct);
        after.GateRunning.ShouldBeNull();
    }

    [Fact]
    public async Task a_machine_scope_resource_is_shared_at_the_smaller_capacity_two_plans_declare()
    {
        const string fleetA = """
            schema: 1
            plan: fleet-a
            resources:
              docker-fleet: { capacity: 2, scope: machine }
            nodes:
              - id: a
                kind: test-run-gate
                uses: [docker-fleet]
            """;
        const string fleetB = """
            schema: 1
            plan: fleet-b
            resources:
              docker-fleet: { capacity: 1, scope: machine }
            nodes:
              - id: b
                kind: test-run-gate
                uses: [docker-fleet]
            """;
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("fleet-a", fleetA, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("fleet-b", fleetB, "seed"), ct)).Succeeded.ShouldBeTrue();

        (await claim("fleet-a", "a")).Succeeded.ShouldBeTrue();
        (await claim("fleet-b", "b", "other")).Held!.ShouldStartWith("waiting on docker-fleet, held by fleet-a/a");
    }

    [Fact]
    public async Task exporting_a_machine_resource_and_importing_it_back_appends_nothing()
    {
        const string fleet = """
            schema: 1
            plan: fleet
            resources:
              docker-fleet: { capacity: 1, scope: machine }
              postgres: { capacity: 2 }
            nodes:
              - id: a
                kind: test-run-gate
                uses: [docker-fleet, heavy, postgres]
            """;
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("fleet", fleet, "seed"), ct)).Succeeded.ShouldBeTrue();
        var document = (await _host.Plans.LoadAsync(ct)).Find("fleet")!.Document!;
        document.MachineResources.ShouldBe(["docker-fleet"]);

        var exported = PlanParser.Export(document);
        exported.ShouldContain("scope: machine");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("fleet", exported, "again"), ct)).EventsAppended.ShouldBe(0);
    }

    [Theory]
    [InlineData("docker-fleet: { capacity: 1, scope: machnie }", "scope 'machnie' is not one of: plan, machine")]
    [InlineData("other: { capacity: 1 }", "uses 'docker-fleet', which the plan does not declare")]
    public void a_mistyped_scope_or_an_undeclared_resource_is_refused(string resources, string error)
    {
        var parsed = PlanParser.Parse($"""
            schema: 1
            plan: fleet
            resources:
              {resources}
            nodes:
              - id: a
                kind: test-run-gate
                uses: [docker-fleet]
            """);

        parsed.Succeeded.ShouldBeFalse();
        parsed.Errors.ShouldContain(x => x.Contains(error));
    }

    [Fact]
    public void heavy_needs_no_declaration()
    {
        PlanParser.Parse("""
            schema: 1
            plan: fleet
            nodes:
              - id: a
                kind: test-run-gate
                uses: [heavy]
            """).Succeeded.ShouldBeTrue();
    }

    // ------------------------------------------------------------------- gate exec waits for room (stoat#191)

    private sealed class FullThenFree(int fullStarts) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var starts = Bodies.Count(x => !request.RequestUri!.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal));
            var body = !request.RequestUri!.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal) && starts <= fullStarts
                ? """{"recorded":false,"wait":"waiting on heavy, held by polecat/pc-gate for 41 minutes"}"""
                : """{"recorded":true}""";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    [Fact]
    public async Task a_gate_exec_waiting_for_room_says_who_holds_it_and_runs_once_there_is_room()
    {
        var handler = new FullThenFree(2);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();

        var exit = await GateExec.RunAsync(new GateExec.Options("wolverine", "wv-gate", null, "http://localhost:5526/", ["/bin/sh", "-c", "exit 0"],
            WaitPoll: TimeSpan.FromMilliseconds(10)), http, Path.GetTempPath(), log, new StringWriter());

        exit.ShouldBe(0);
        handler.Bodies.Count.ShouldBe(4, "two waits, the start that went through, the finish");
        handler.Bodies.Take(3).ShouldAllBe(x => x.Contains("\"wait\":true"));
        log.ToString().ShouldContain("has not started: waiting on heavy, held by polecat/pc-gate for 41 minutes");
        log.ToString().ShouldContain("is running (run ");
    }

    [Fact]
    public void no_wait_asks_for_no_room()
    {
        var errors = new List<string>();
        GateExec.Parse("gate exec epic/a --no-wait -- x".Split(' '), _ => null, errors)!.NoWait.ShouldBeTrue();
        GateRunCommand.Parse("gate run epic/a --no-wait".Split(' '), _ => null, errors)!.NoWait.ShouldBeTrue();
        errors.ShouldBeEmpty();
    }
}

/// <summary>stoat#191: two heavy claims landing together, from two plans and two repositories, cannot both count an empty machine.</summary>
public class MachineResourceRaceTests : IAsyncLifetime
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
                // Once: Polecat's heavy gate is claimed in this same flow, after Wolverine's claim fetched its streams and before it counts.
                armed.Value = false;
                Interlocked.Increment(ref Interfered);
                var rival = await bus().InvokeAsync<ClaimResult>(
                    new ClaimNode(NodeClaim.KeyFor("polecat", "pc-gate"), "polecat", "pc-gate", "polecat-worker", TimeSpan.FromMinutes(30)), ct);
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
        _host = await StoatHost.StartAsync("machine-resource-race", opts =>
            opts.Services.AddSingleton<IObservationReader>(sp => _observations = new RivalClaimAfterTheCount(
                ActivatorUtilities.CreateInstance<StoatObservationReader>(sp), sp.GetRequiredService<IMessageBus>)));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task two_heavy_gates_never_run_at_once_across_plans_and_repositories()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("polecat", MachineResourceTests.Polecat, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("wolverine", MachineResourceTests.Wolverine, "seed"), ct)).Succeeded.ShouldBeTrue();

        _observations.Arm();
        var result = await ClaimSender.SendAsync(_host.Bus,
            new ClaimNode(NodeClaim.KeyFor("wolverine", "wv-gate"), "wolverine", "wv-gate", "wolverine-worker", TimeSpan.FromMinutes(30)), ct);

        _observations.Interfered.ShouldBe(1);
        result.Succeeded.ShouldBeFalse();
        result.Held!.ShouldStartWith("waiting on heavy, held by polecat/pc-gate");
    }
}
