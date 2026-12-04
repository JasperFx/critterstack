using JasperFx.Events;

namespace CritterStack.Coordination.Memories;

/// <summary>The memory events the store relays to Wolverine. Kept OFF
/// <see cref="Live.CoordinationEvents.All"/>: none of them changes a plan's derived status, so
/// none should wake the status broadcaster or an <c>await_dependencies</c>; they wake
/// <see cref="MemoryChangeSignal"/> instead.</summary>
public static class MemoryEventTypes
{
    public static readonly Type[] Relayed =
    [
        typeof(MemoryRecorded),
        typeof(MemoryRevised),
        typeof(MemoryRefiled),
        typeof(MemoryLinked),
        typeof(MemoryArchived),
        typeof(MemoryRestored)
    ];
}

/// <summary>
/// "A memory changed" — the in-process fan-out of the memory streams, the twin of
/// <see cref="Live.CoordinationChangeSignal"/> for a different set of waiters. Pulsed by
/// <see cref="MemoryChangeHandler"/> for every relayed memory event, awaited by
/// <c>await_memories</c>. Carries the scope path of the memory that changed so a waiter on one
/// repository can skip a pulse about another plan's memories without a read, and otherwise no
/// payload: waiters re-read from the store, so a missed pulse costs one extra check and a
/// spurious one costs nothing.
/// </summary>
public sealed class MemoryChangeSignal
{
    private readonly Lock _gate = new();
    private TaskCompletionSource<string> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Monotonic count of pulses — for tests and diagnostics.</summary>
    public long Version { get; private set; }

    /// <summary>The scope path of the most recent pulse, or null before the first.</summary>
    public string? LastScopePath { get; private set; }

    /// <summary>
    /// Completes on the NEXT pulse with the scope path of the memory that changed. Grab it
    /// BEFORE reading the state you are about to wait on, so a change landing between the read
    /// and the wait still wakes you.
    /// </summary>
    public Task<string> Changed
    {
        get { lock (_gate) return _next.Task; }
    }

    public void Pulse(string scopePath)
    {
        TaskCompletionSource<string> completed;
        lock (_gate)
        {
            Version++;
            LastScopePath = scopePath;
            completed = _next;
            _next = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        completed.TrySetResult(scopePath);
    }

    /// <summary>
    /// Wait for <paramref name="changed"/> (a <see cref="Changed"/> task taken earlier) or for
    /// <paramref name="maxWait"/>, whichever is first. The scope path when it was the change,
    /// null when it was the timer. The timer is a backstop, not the mechanism.
    /// </summary>
    public static async Task<string?> WaitAsync(Task<string> changed, TimeSpan maxWait, CancellationToken ct)
    {
        if (changed.IsCompleted) return await changed;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(maxWait, timeout.Token);
        var first = await Task.WhenAny(changed, delay);

        ct.ThrowIfCancellationRequested();
        if (first == changed)
        {
            timeout.Cancel();
            return await changed;
        }

        return null;
    }
}

/// <summary>What the browser is told when a memory changes — one item per relayed event, so a
/// memories view can update live once one exists. The front end's dispatcher ignores types it
/// does not know, so this is additive.</summary>
public record MemoryChanged(string MemoryId, string Scope, string Change, string By, DateTimeOffset At) : CritterStackEvent;

/// <summary>
/// Turns each relayed memory event into a pulse on <see cref="MemoryChangeSignal"/> and a
/// <see cref="MemoryChanged"/> push. Going through the store rather than the tools is what
/// makes it fire for a memory recorded by anyone — another process sharing the file, a replay,
/// the CritterWatch host when critterstack is an add-on. One method per event type because Wolverine
/// routes on the concrete message type. The scope comes from the snapshot rather than the
/// event, since only <see cref="MemoryRecorded"/> and <see cref="MemoryRefiled"/> carry one.
/// </summary>
public static class MemoryChangeHandler
{
    public static Task Handle(IEvent<MemoryRecorded> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "recorded", e.Data.By, e.Data.At, memories, signal, accumulator);

    public static Task Handle(IEvent<MemoryRevised> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "revised", e.Data.By, e.Data.At, memories, signal, accumulator);

    public static Task Handle(IEvent<MemoryRefiled> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "refiled", e.Data.By, e.Data.At, memories, signal, accumulator);

    public static Task Handle(IEvent<MemoryLinked> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "linked", e.Data.By, e.Data.At, memories, signal, accumulator);

    public static Task Handle(IEvent<MemoryArchived> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "archived", e.Data.By, e.Data.At, memories, signal, accumulator);

    public static Task Handle(IEvent<MemoryRestored> e, IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
        => relay(e, "restored", e.Data.By, e.Data.At, memories, signal, accumulator);

    /// <summary>"memory/{id}" → "{id}".</summary>
    public static string MemoryIdFrom(string streamKey)
        => streamKey.StartsWith("memory/", StringComparison.Ordinal) ? streamKey["memory/".Length..] : streamKey;

    private static async Task relay(
        IEvent e, string change, string by, DateTimeOffset at,
        IMemoryReader memories, MemoryChangeSignal signal, SignalRBatchAccumulator accumulator)
    {
        var memoryId = MemoryIdFrom(e.StreamKey ?? "");
        var memory = await memories.FindAsync(memoryId, CancellationToken.None);
        var scope = memory?.ScopePath ?? "global";

        accumulator.Enqueue([new MemoryChanged(memoryId, scope, change, by, at)]);
        signal.Pulse(scope);
    }
}
