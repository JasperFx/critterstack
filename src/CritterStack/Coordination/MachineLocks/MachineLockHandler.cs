using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.MachineLocks;

// Commands. MachineLockId is the stream key ("machine/lock"), named so by convention, so [WriteModel] finds it. Send them through
// MachineLockService, which reads the hand-written LOCK first, retries a lost race and mirrors the result to the file.

/// <param name="External">The hand-written LOCK's line at the time of asking, or null (filled in by <see cref="MachineLockService"/>).</param>
/// <param name="WaiterLease">With <paramref name="Wait"/>: how long a place in the queue lasts after this ask; null for
/// <see cref="MachineLock.WaiterLease"/> (critterstack#96).</param>
public record AcquireMachineLock(string Holder, string? Reason, IReadOnlyList<string>? ReservedFor, TimeSpan? Lease, bool Wait, string? External = null,
    TimeSpan? WaiterLease = null)
{
    public string MachineLockId => MachineLock.Key;
}

public record ReleaseMachineLock(string Holder)
{
    public string MachineLockId => MachineLock.Key;
}

/// <param name="Holders">Who renews: one id, or a session and its agent name (<c>report_activity</c> renews for either).</param>
/// <param name="Lease">The new lease; null keeps the one the lock was taken with.</param>
public record RenewMachineLock(IReadOnlyList<string> Holders, TimeSpan? Lease)
{
    public string MachineLockId => MachineLock.Key;
}

/// <summary>The sweep's command: record a lease that ran out. <paramref name="AsOf"/> is the clock it reads, the handler's own when null.</summary>
public record ExpireMachineLock(DateTimeOffset? AsOf = null)
{
    public string MachineLockId => MachineLock.Key;
}

/// <summary>What a machine lock command came to, with the lock as it stands after it.</summary>
public record MachineLockResult(MachineLock Lock, string Outcome, IReadOnlyList<string> Errors, bool Appended, int? Position = null,
    string? External = null)
{
    public bool Succeeded => Errors.Count == 0;

    public bool Refused => Outcome is MachineLockOutcomes.Held or MachineLockOutcomes.NotHolder;
}

/// <summary>
/// The machine lock's decisions (critterstack#94), store-agnostic like the claim and declaration handlers: each takes the stream,
/// appends what <see cref="MachineLockRules"/> decided, and answers with a result for the route or tool that asked.
/// </summary>
public static class MachineLockHandler
{
    public static MachineLockResult Handle(AcquireMachineLock command, [WriteModel(Required = false)] IEventStream<MachineLock> stream, DateTimeOffset now)
    {
        var state = stream.Aggregate ?? new MachineLock();
        var decision = MachineLockRules.Acquire(state, command.Holder, command.Reason, command.ReservedFor, command.Lease, command.Wait,
            command.External, now, Guid.NewGuid(), command.WaiterLease);
        return append(stream, state, decision, command.External);
    }

    public static MachineLockResult Handle(ReleaseMachineLock command, [WriteModel(Required = false)] IEventStream<MachineLock> stream, DateTimeOffset now)
    {
        var state = stream.Aggregate ?? new MachineLock();
        return append(stream, state, MachineLockRules.Release(state, command.Holder, now));
    }

    public static MachineLockResult Handle(RenewMachineLock command, [WriteModel(Required = false)] IEventStream<MachineLock> stream, DateTimeOffset now)
    {
        var state = stream.Aggregate ?? new MachineLock();
        return append(stream, state, MachineLockRules.Renew(state, command.Holders, command.Lease, now));
    }

    public static MachineLockResult Handle(ExpireMachineLock command, [WriteModel(Required = false)] IEventStream<MachineLock> stream, DateTimeOffset now)
    {
        var state = stream.Aggregate ?? new MachineLock();
        return append(stream, state, MachineLockRules.Expire(state, command.AsOf ?? now));
    }

    private static MachineLockResult append(IEventStream<MachineLock> stream, MachineLock state, MachineLockDecision decision, string? external = null)
    {
        if (decision.Errors.Count > 0) return new MachineLockResult(state, decision.Outcome, decision.Errors, false);

        foreach (var e in decision.Events) stream.AppendOne(e);
        return new MachineLockResult(state, decision.Outcome, [], decision.Events.Count > 0, decision.Position, external);
    }
}
