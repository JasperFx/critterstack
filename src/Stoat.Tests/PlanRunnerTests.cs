using Shouldly;
using Stoat.Coordination.PlanRunners;

namespace Stoat.Tests;

/// <summary>
/// stoat#102: the resident plan runner's decisions (pure) and the registry that carries a person's
/// commands to it. The wire end to end is in PlanRunnerHttpSpecs.
/// </summary>
public class PlanRunnerTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private static PlanRunnerCommand command(string kind, string? node = null) => new(Guid.NewGuid(), kind, node, "jeremy", Noon);

    // ------------------------------------------------------------------- what a command does

    // ------------------------------------------------------------------- callouts

    // ------------------------------------------------------------------- merge-on-green

    // ------------------------------------------------------------------- stoat#113: the way back into the agent

    // ------------------------------------------------------------------- the registry

    private static PlanRunnerRegistration registration(string id = "outbox-1", bool paused = false)
        => new(id, "outbox", "/code/wolverine", "JasperFx/wolverine", "box", 4242, paused);

    private static async Task<PlanRunnerCommand?> next(IAsyncEnumerator<PlanRunnerCommand?> stream)
    {
        (await stream.MoveNextAsync()).ShouldBeTrue();
        return stream.Current;
    }

    [Fact]
    public async Task a_queued_command_reaches_the_runner_and_its_acknowledgement_shows_on_the_list()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var id = registry.Enqueue("outbox-1", "pause", null, "jeremy")!.Value;

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream))!.CommandId.ShouldBe(id);

        registry.Acknowledge("outbox-1", new PlanRunnerAck(id, true, "paused by jeremy")).ShouldBeTrue();
        var view = registry.Find("outbox-1")!;
        view.Commands.Single().State.ShouldBe("accepted");
        view.Connected.ShouldBeTrue();
    }

    [Fact]
    public async Task a_command_nobody_acknowledged_goes_again_to_a_replacement_stream()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var id = registry.Enqueue("outbox-1", "start", null, "jeremy")!.Value;

        await using (var first = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator())
        {
            (await next(first))!.CommandId.ShouldBe(id);
        }

        // The process died before acknowledging: its replacement hears the command again.
        await using var second = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(second))!.CommandId.ShouldBe(id);
    }

    [Fact]
    public async Task a_reconnecting_stream_resumes_after_the_last_event_it_had()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        var first = registry.Enqueue("outbox-1", "pause", null, "jeremy")!.Value;
        var second = registry.Enqueue("outbox-1", "resume", null, "jeremy")!.Value;

        await using var stream = registry.Stream("outbox-1", first, TimeSpan.FromSeconds(5), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream))!.CommandId.ShouldBe(second);
    }

    [Fact]
    public async Task an_idle_stream_sends_a_keep_alive()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromMilliseconds(50), CancellationToken.None).GetAsyncEnumerator();
        (await next(stream)).ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#112: runners that are gone

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PlanRunnerStatus runningNode(string node, params PlanRunnerCallout[] callouts)
        => new("running", [node], callouts);

    /// <summary>Open the runner's stream and close it again: a runner that was connected and is not now.</summary>
    private static async Task connectAndDrop(PlanRunnerRegistry registry, string runnerId)
    {
        await using var stream = registry.Stream(runnerId, null, TimeSpan.FromMilliseconds(20), CancellationToken.None).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task a_crashed_runner_never_reads_as_running_a_node()
    {
        // 05:38 on 2026-10-15: EMFILE killed the runner mid-oracle-outbox, and the list still said so hours later.
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("oracle-outbox"));
        await connectAndDrop(registry, "outbox-1");

        var view = registry.Find("outbox-1")!;
        view.Connected.ShouldBeFalse();
        view.State.ShouldBe("gone");
        view.Running.ShouldBeEmpty();
        view.Callouts.ShouldBeEmpty();
        view.Detail!.ShouldContain("was running oracle-outbox");
    }

    [Fact]
    public async Task a_replaced_runners_callouts_never_reach_the_plan_page()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration("outbox-1"));
        registry.Report("outbox-1", new PlanRunnerStatus("waiting", [],
            [new PlanRunnerCallout("give-up", "multi-tenant-outbox", "given up after 1 attempt(s)", Noon)]));
        await connectAndDrop(registry, "outbox-1");

        // The same plan, box and checkout starts a new runner: the old one is superseded, not a second runner.
        registry.Register(registration("outbox-2"));

        registry.All().Select(x => x.RunnerId).ShouldBe(["outbox-2"]);
    }

    [Fact]
    public async Task a_connected_runner_is_never_retired_by_another_registration()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration("outbox-1"));
        using var cancel = new CancellationTokenSource();
        var stream = registry.Stream("outbox-1", null, TimeSpan.FromSeconds(5), cancel.Token).GetAsyncEnumerator();
        var waiting = stream.MoveNextAsync();

        // An open stream outranks the probe and any newer registration: it IS a live runner. The newcomer on its
        // checkout is the one turned away (stoat#198), and it is told which runner it met.
        registry.Register(registration("outbox-2"))!.RunnerId.ShouldBe("outbox-1");

        registry.All().Select(x => x.RunnerId).ShouldBe(["outbox-1"]);
        registry.Find("outbox-1")!.State.ShouldBe("running");

        await cancel.CancelAsync();
        (await waiting).ShouldBeFalse();
        await stream.DisposeAsync();
    }

    [Fact]
    public async Task a_dropped_stream_is_not_called_gone_while_it_may_still_reconnect()
    {
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("core-mode"));
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace - TimeSpan.FromSeconds(1);

        var view = registry.Find("outbox-1")!;
        view.State.ShouldBe("running");
        view.Running.ShouldBe(["core-mode"]);
        registry.Unreachable("outbox-1").ShouldBeNull();
    }

    [Fact]
    public async Task a_runner_disconnected_past_the_grace_is_disconnected_not_running()
    {
        // Another box's runner: the probe cannot see it, so only time can say it went quiet.
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        registry.Report("outbox-1", runningNode("core-mode"));
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.ReconnectGrace + TimeSpan.FromSeconds(1);

        var view = registry.Find("outbox-1")!;
        view.State.ShouldBe("disconnected");
        view.Running.ShouldBeEmpty();
        view.Detail!.ShouldContain("was running core-mode");
    }

    [Fact]
    public async Task a_runner_quiet_past_the_retirement_age_is_dropped()
    {
        var clock = new Clock(Noon);
        var registry = new PlanRunnerRegistry(clock, gone: _ => false);
        registry.Register(registration());
        await connectAndDrop(registry, "outbox-1");

        clock.Now = Noon + PlanRunnerRegistry.RetireAfter + TimeSpan.FromMinutes(1);

        registry.All().ShouldBeEmpty();
        registry.Exists("outbox-1").ShouldBeFalse();
    }

    [Fact]
    public async Task a_command_to_a_runner_that_is_gone_is_refused_not_left_pending_forever()
    {
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => true);
        registry.Register(registration());
        await connectAndDrop(registry, "outbox-1");

        registry.Unreachable("outbox-1")!.ShouldContain("gone");
    }

    [Fact]
    public void a_runner_that_registered_and_has_not_connected_yet_still_takes_a_command()
    {
        // Registration comes a moment before the stream: that gap is not a disconnection.
        var registry = new PlanRunnerRegistry(new Clock(Noon), gone: _ => false);
        registry.Register(registration());

        registry.Unreachable("outbox-1").ShouldBeNull();
    }

    [Theory]
    [InlineData("box", false, true)]
    [InlineData("BOX", false, true)]
    [InlineData("box", true, false)]
    [InlineData("other-box", false, false)]
    public void only_a_runner_on_this_machine_whose_process_is_gone_is_called_gone(string host, bool alive, bool expected)
    {
        var runner = registration() with { Host = host, ProcessStartedAt = Noon };

        PlanRunnerLiveness.IsGone(runner, "box", (_, _) => alive).ShouldBe(expected);
    }

    [Fact]
    public void a_runner_registering_again_keeps_its_commands_and_a_status_from_a_stranger_is_refused()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(registration());
        registry.Enqueue("outbox-1", "pause", null, "jeremy");

        registry.Register(registration());

        registry.Find("outbox-1")!.Commands.Count.ShouldBe(1);
        registry.Report("nobody", new PlanRunnerStatus("running", [], [])).ShouldBeFalse();
        registry.Enqueue("nobody", "pause", null, "jeremy").ShouldBeNull();
    }
}
