using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Runner;
using Stoat.Hosting;
using Wolverine;

namespace Stoat.Tests;

/// <summary>stoat#197: a limit per repository and per machine, across every plan and runner, with zero as the hold.</summary>
public class SessionLimitTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("session-limit");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static string document(string plan, string repo, params string[] ids)
        => $"""
           schema: 1
           plan: {plan}
           repos:
             app: {repo}
           nodes:
           {string.Join("\n", ids.Select(x => $"  - id: {x}\n    kind: issue\n    repo: app\n    issue: {Math.Abs(x.GetHashCode()) % 9000 + 1}"))}
           """;

    private async Task seed()
    {
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("one", document("one", "JasperFx/marten", "a", "b"), "seed"), ct);
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("two", document("two", "JasperFx/marten", "c"), "seed"), ct);
        await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("three", document("three", "JasperFx/polecat", "d"), "seed"), ct);
    }

    private Task<ClaimResult> claim(string plan, string node, string agent = "worker")
        => ClaimSender.SendAsync(_host.Bus, new ClaimNode(NodeClaim.KeyFor(plan, node), plan, node, agent, TimeSpan.FromMinutes(30)), ct);

    private Task<SessionLimitResult> limit(string scope, int? value, string? reason = null, bool release = false)
        => _host.Bus.InvokeAsync<SessionLimitResult>(new SetSessionLimit(scope, value, reason, "jeremy", release), ct);

    private async Task<PlanStatusView> status(string plan)
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))[plan];

    [Fact]
    public async Task zero_on_the_machine_stops_every_new_claim_and_says_who_and_why()
    {
        await seed();
        await limit(SessionLimit.Machine, 0, "PushGate");

        var refused = await claim("three", "d");

        refused.Succeeded.ShouldBeFalse();
        refused.Held.ShouldBe("Held: the machine is on hold, set by jeremy: PushGate");
    }

    [Fact]
    public async Task a_repository_limit_holds_across_plans_and_leaves_other_repositories_alone()
    {
        await seed();
        await limit("JasperFx/marten", 1);

        (await claim("one", "a")).Succeeded.ShouldBeTrue();

        (await claim("two", "c")).Held.ShouldBe("JasperFx/marten is at its limit of 1 session");
        (await claim("three", "d")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_limit_never_stops_work_already_running_or_a_renewal()
    {
        await seed();
        (await claim("one", "a")).Succeeded.ShouldBeTrue();
        await limit(SessionLimit.Machine, 0);

        (await claim("one", "a")).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task releasing_a_hold_puts_the_earlier_limit_back()
    {
        await seed();
        await limit("JasperFx/marten", 3);
        await limit("JasperFx/marten", 0, "reset");

        await limit("JasperFx/marten", null, release: true);

        (await status("one")).Limits.Single().Limit.ShouldBe(3);
    }

    [Fact]
    public async Task releasing_a_hold_that_had_no_limit_before_leaves_none()
    {
        await seed();
        await limit(SessionLimit.Machine, 0, "reset");

        await limit(SessionLimit.Machine, null, release: true);

        (await status("one")).Limits.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_held_node_says_so_and_a_limit_reaches_only_the_plans_it_touches()
    {
        await seed();
        await limit("JasperFx/marten", 0, "docker");

        (await status("one")).Limits.Select(x => x.Scope).ShouldBe(["JasperFx/marten"]);
        (await status("three")).Limits.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_hold_is_the_reason_a_ready_node_is_not_launching()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("gates", """
            schema: 1
            plan: gates
            repos:
              app: JasperFx/marten
            nodes:
              - id: suite
                kind: test-run-gate
                repo: app
                title: Suite green
            """, "seed"), ct)).Succeeded.ShouldBeTrue();
        await limit("JasperFx/marten", 0, "docker");
        var runners = new PlanRunnerRegistry(TimeProvider.System, gone: _ => false);
        runners.Register(new PlanRunnerRegistration("gates-1", "gates", "/code/marten", "JasperFx/marten", "box", 4242, false));

        var stores = await _host.Reader.LoadAsync(ct) with { PlanRunners = new PlanRunnerStateCache(runners.ByPlan()) };
        var launch = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores)["gates"].Nodes.Single().Launch;

        launch!.Reason.ShouldBe(LaunchReasons.SessionLimit);
        launch.Detail.ShouldBe("Held: JasperFx/marten is on hold, set by jeremy: docker");
    }

    [Theory]
    [InlineData("""{"limits":[{"scope":"machine","limit":3,"inUse":1}]}""", "JasperFx/marten", 2)]
    [InlineData("""{"limits":[{"scope":"JasperFx/marten","limit":1,"inUse":1}]}""", "JasperFx/marten", 0)]
    [InlineData("""{"limits":[{"scope":"JasperFx/polecat","limit":1,"inUse":1}]}""", "JasperFx/marten", null)]
    [InlineData("""{"agentCap":{"cap":4,"inUse":1},"limits":[{"scope":"machine","limit":3,"inUse":2}]}""", "jasperfx/marten", 1)]
    [InlineData("""{"agentCap":{"cap":2,"inUse":1},"limits":[{"scope":"machine","limit":9,"inUse":0}]}""", null, 1)]
    public void a_runner_gets_the_least_room_of_the_cap_and_the_limits_that_bind_it(string status, string? repository, int? free)
    {
        using var document = System.Text.Json.JsonDocument.Parse(status);

        RunPlanCommand.planSlots(document.RootElement, repository).ShouldBe(free);
    }

    [Fact]
    public void a_limit_with_room_never_says_it_is_at_its_limit()
    {
        var limit = new SessionLimitView("JasperFx/marten", 2, 0, null, "jeremy", DateTimeOffset.UtcNow, null);

        limit.Sentence.ShouldBe("JasperFx/marten allows 2 sessions");
    }

    [Fact]
    public async Task a_negative_limit_is_refused()
    {
        (await limit(SessionLimit.Machine, -1)).Error.ShouldContain("0 is the hold");
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_set_a_limit()
    {
        // stoat#244: a limit or a hold is a person's, relayed over MCP only by the plan's live lead.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("limit") || x.Contains("hold")).ShouldBe(["set_session_limit"]);
    }

    [Theory]
    [InlineData("limit --machine 0 --reason PushGate", null, 0, false, "PushGate")]
    [InlineData("limit JasperFx/marten 2", "JasperFx/marten", 2, false, null)]
    [InlineData("limit --machine release", null, null, true, null)]
    [InlineData("limit JasperFx/marten clear", "JasperFx/marten", null, false, null)]
    public void the_command_line_reads_a_limit(string line, string? repository, int? value, bool release, string? reason)
    {
        var errors = new List<string>();

        var options = LimitCommand.Parse(line.Split(' '), "jeremy", errors)!;

        errors.ShouldBeEmpty();
        (options.Repository, options.Limit, options.Release, options.Reason).ShouldBe((repository, value, release, reason));
    }

    [Theory]
    [InlineData("limit 0")]
    [InlineData("limit --machine")]
    [InlineData("limit --machine lots")]
    [InlineData("limit --machine JasperFx/marten 1 extra")]
    public void the_command_line_refuses_what_it_cannot_read(string line)
    {
        var errors = new List<string>();

        LimitCommand.Parse(line.Split(' '), "jeremy", errors).ShouldBeNull();
        errors.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task a_hold_that_did_not_land_never_reads_as_one_that_did()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromSeconds(2) };
        var log = new StringWriter();

        var exit = await LimitCommand.RunAsync(new LimitCommand.Options(null, 0, false, "PushGate", "jeremy", "http://localhost:1"), http, log);

        exit.ShouldBe(1);
        log.ToString().ShouldContain("nothing is held");
    }
}

/// <summary>The guarantee: a rival landing between a claim's count and its commit, the same way <see cref="AgentCapRaceTests"/> does it.</summary>
public class SessionLimitRaceTests : IAsyncLifetime
{
    private sealed class RivalClaimAfterTheCount(IObservationReader inner, Func<IMessageBus> bus) : IObservationReader
    {
        private readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<bool>?> _armed = new();

        public void Arm() => _armed.Value = new System.Runtime.CompilerServices.StrongBox<bool>(true);

        public async Task<ObservationStores> LoadAsync(CancellationToken ct)
        {
            var stores = await inner.LoadAsync(ct);
            if (_armed.Value is { Value: true } armed)
            {
                armed.Value = false;
                var rival = await bus().InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("race", "b"), "race", "b", "rival", TimeSpan.FromMinutes(30)), ct);
                rival.Succeeded.ShouldBeTrue();
            }

            return stores;
        }
    }

    private StoatHost _host = null!;
    private RivalClaimAfterTheCount _observations = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("session-limit-race", opts =>
            opts.Services.AddSingleton<IObservationReader>(sp => _observations = new RivalClaimAfterTheCount(
                ActivatorUtilities.CreateInstance<StoatObservationReader>(sp), sp.GetRequiredService<IMessageBus>)));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task a_claim_that_lost_the_race_for_the_last_session_is_refused_once_it_counts_again()
    {
        var ct = TestContext.Current.CancellationToken;
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("race", """
            schema: 1
            plan: race
            repos:
              app: JasperFx/marten
            nodes:
              - id: a
                kind: issue
                repo: app
                issue: 1
              - id: b
                kind: issue
                repo: app
                issue: 2
            """, "seed"), ct)).Succeeded.ShouldBeTrue();
        await _host.Bus.InvokeAsync<SessionLimitResult>(new SetSessionLimit("JasperFx/marten", 1, null, "jeremy"), ct);

        _observations.Arm();
        var result = await ClaimSender.SendAsync(_host.Bus, new ClaimNode(NodeClaim.KeyFor("race", "a"), "race", "a", "first", TimeSpan.FromMinutes(30)), ct);

        result.Held.ShouldBe("JasperFx/marten is at its limit of 1 session");
    }
}
