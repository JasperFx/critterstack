namespace CritterStack.Coordination.Live;

/// <summary>
/// "Something in the coordination store changed" — the in-process fan-out of the store's event
/// stream. Pulsed by <see cref="CoordinationChangeHandler"/> for every coordination event the
/// Fisher → Wolverine subscription relays, awaited by the <c>await_*</c> MCP tools (which used to
/// sleep on a timer) and by <see cref="PlanStatusDerivations"/> (which re-derives plan status once
/// for the browser's push and the supervisor stream alike). Deliberately carries no payload: the waiters re-derive from the
/// snapshot, so a missed pulse costs one extra check and a spurious one costs nothing.
/// </summary>
public sealed class CoordinationChangeSignal
{
    private readonly Lock _gate = new();
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Monotonic count of pulses — handy for tests and diagnostics.</summary>
    public long Version { get; private set; }

    /// <summary>
    /// A task that completes on the NEXT pulse. Grab it BEFORE reading the state you are about
    /// to wait on, so a change landing between the read and the wait still wakes you.
    /// </summary>
    public Task Changed
    {
        get { lock (_gate) return _next.Task; }
    }

    public void Pulse()
    {
        TaskCompletionSource completed;
        lock (_gate)
        {
            Version++;
            completed = _next;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        completed.TrySetResult();
    }

    /// <summary>
    /// Wait for <paramref name="changed"/> (a <see cref="Changed"/> task taken earlier) or for
    /// <paramref name="maxWait"/>, whichever is first. True when it was the change. The timer
    /// is a backstop, not the mechanism — a subscription that stalls must not strand an agent.
    /// </summary>
    public static async Task<bool> WaitAsync(Task changed, TimeSpan maxWait, CancellationToken ct)
    {
        if (changed.IsCompleted) return true;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(maxWait, timeout.Token);
        var first = await Task.WhenAny(changed, delay);

        ct.ThrowIfCancellationRequested();
        if (first == changed)
        {
            timeout.Cancel();
            return true;
        }

        return false;
    }
}
