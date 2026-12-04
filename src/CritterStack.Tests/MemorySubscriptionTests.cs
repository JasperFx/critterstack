using System.Diagnostics;
using System.Text.Json;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Memories;

namespace CritterStack.Tests;

/// <summary>
/// Issue #39: memory is reactive. A memory recorded in the store reaches the Fisher → Wolverine
/// relay, pulses <see cref="MemoryChangeSignal"/> with its scope, pushes a memory_changed frame,
/// and wakes an <c>await_memories</c> parked on that scope — and does none of that to the
/// coordination signal. Like <see cref="LiveUpdateTests"/>, these wait on the real async daemon,
/// so the bounds are generous.
/// </summary>
public class MemorySubscriptionTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("memory-live");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<MemoryCommandResult> record(string id, string title, MemoryScope? scope = null)
        => _host.Bus.InvokeAsync<MemoryCommandResult>(
            new RecordMemory(id, title, "body", null, null, scope?.Kind.ToString().ToLowerInvariant(), scope?.Key,
                null, null, false, "agent-a"), ct);

    [Fact]
    public async Task a_recorded_memory_pulses_the_memory_signal_with_its_scope()
    {
        var changed = _host.MemorySignal.Changed;

        await record("m1", "Codegen", MemoryScope.Repository("o/r"));

        var scope = await MemoryChangeSignal.WaitAsync(changed, TimeSpan.FromSeconds(15), ct);
        scope.ShouldBe("repository/o/r", "the subscription never relayed the memory event");
    }

    [Fact]
    public async Task a_memory_event_does_not_pulse_the_coordination_signal()
    {
        var coordination = _host.Signal.Changed;
        var memory = _host.MemorySignal.Changed;

        await record("m1", "Codegen");

        (await MemoryChangeSignal.WaitAsync(memory, TimeSpan.FromSeconds(15), ct)).ShouldNotBeNull();
        // The relay delivers in order and the memory pulse has landed, so a coordination pulse
        // from the same event would have landed too.
        coordination.IsCompleted.ShouldBeFalse("a memory event woke the coordination waiters");
    }

    [Fact]
    public async Task every_memory_change_pushes_a_frame_for_the_browser()
    {
        var changed = _host.MemorySignal.Changed;
        await record("m1", "Codegen", MemoryScope.Repository("o/r"));
        await MemoryChangeSignal.WaitAsync(changed, TimeSpan.FromSeconds(15), ct);

        var batch = _host.Accumulator.DrainOnce();
        batch.ShouldNotBeNull();
        var item = batch.Items.Single(i => i.Type == "memory_changed");
        var pushed = item.Data.ShouldBeOfType<MemoryChanged>();
        pushed.MemoryId.ShouldBe("m1");
        pushed.Scope.ShouldBe("repository/o/r");
        pushed.Change.ShouldBe("recorded");
        pushed.By.ShouldBe("agent-a");
    }

    [Fact]
    public async Task await_memories_wakes_on_a_memory_in_its_scope_not_on_a_timer()
    {
        var pending = MemoryTools.AwaitMemories(
            _host.Memories, _host.MemorySignal, "repository", "o/r", timeoutSeconds: 120, cancellationToken: ct);

        await Task.Delay(300, ct);
        var clock = Stopwatch.StartNew();
        var pulse = _host.MemorySignal.Changed;
        await record("m1", "The listener holds the lock", MemoryScope.Repository("o/r"));

        // Measured against the pulse itself, not a fixed bound: under a full parallel run the store's
        // async relay alone can take longer than the 5s backstop, and a fixed 4.5s then failed with
        // nothing wrong. What matters is that the await returns when the event arrives, not a tick later.
        (await MemoryChangeSignal.WaitAsync(pulse, TimeSpan.FromSeconds(30), ct)).ShouldBe("repository/o/r");
        var pulsedAt = clock.Elapsed;

        var result = JsonDocument.Parse(await pending).RootElement;
        var returnedAt = clock.Elapsed;

        result.GetProperty("outcome").GetString().ShouldBe("memories");
        result.GetProperty("memories")[0].GetProperty("id").GetString().ShouldBe("m1");
        (returnedAt - pulsedAt).ShouldBeLessThan(TimeSpan.FromSeconds(1.5), "the await waited out a backstop tick instead of waking on the event");
    }

    [Fact]
    public async Task await_memories_ignores_another_scope_and_times_out_honestly()
    {
        var pending = MemoryTools.AwaitMemories(
            _host.Memories, _host.MemorySignal, "repository", "o/r", timeoutSeconds: 2, cancellationToken: ct);

        await record("elsewhere", "Not about o/r", MemoryScope.Plan("some-plan"));

        var result = JsonDocument.Parse(await pending).RootElement;
        result.GetProperty("outcome").GetString().ShouldBe("timeout");
        result.GetProperty("scope").GetString().ShouldBe("repository/o/r");
    }

    [Fact]
    public async Task await_memories_returns_at_once_when_something_already_arrived_after_since()
    {
        await record("m1", "Already here", MemoryScope.Repository("o/r"));

        var result = JsonDocument.Parse(await MemoryTools.AwaitMemories(
            _host.Memories, _host.MemorySignal, "repository", "o/r",
            since: DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"), timeoutSeconds: 30, cancellationToken: ct)).RootElement;

        result.GetProperty("outcome").GetString().ShouldBe("memories");
        result.GetProperty("memories").GetArrayLength().ShouldBe(1);

        JsonDocument.Parse(await MemoryTools.AwaitMemories(_host.Memories, _host.MemorySignal, "galaxy", cancellationToken: ct))
            .RootElement.GetProperty("error").GetString().ShouldContain("scope 'galaxy'");
        JsonDocument.Parse(await MemoryTools.AwaitMemories(_host.Memories, _host.MemorySignal, "repository", "o/r", since: "yesterday", cancellationToken: ct))
            .RootElement.GetProperty("error").GetString().ShouldContain("not an ISO-8601 instant");
    }
}
