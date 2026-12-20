using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Live;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Coordination.MachineLocks;

/// <summary>A waiter as it leaves the host.</summary>
public record MachineLockWaiterView(int Position, string Waiter, string? Reason, DateTimeOffset QueuedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// The machine lock as it leaves the host (<c>machine_lock_status</c>, <c>GET /api/machine-lock</c>, the roster). <c>State</c> is
/// <c>free</c>, <c>held</c> (by critterstack's lock) or <c>external</c> (a hand-written LOCK holds the machine; <c>External</c> is its line).
/// </summary>
public record MachineLockView(
    string State,
    string Sentence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Holder,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    IReadOnlyList<string> ReservedFor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? LockId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? External,
    IReadOnlyList<MachineLockWaiterView> Waiters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MirrorPath)
{
    public const string Free = "free";
    public const string Held = "held";
    public const string ExternallyHeld = "external";

    public static MachineLockView For(MachineLock? state, string? external, DateTimeOffset now, string? mirrorPath = null)
    {
        var held = state is not null && state.IsHeldAt(now);
        var waiters = (state?.LiveWaiters(now) ?? []).Select((x, i) => new MachineLockWaiterView(i + 1, x.Waiter, x.Reason, x.QueuedAt, x.ExpiresAt)).ToList();
        var sentence = held
            ? $"held by {MachineLockRules.Describe(state!, now)}"
            : external is not null ? $"held outside critterstack by a hand-written LOCK: {external}" : "free";
        if (held && external is not null) sentence += $"; a hand-written LOCK is there too: {external}";
        if (waiters.Count > 0) sentence += $"; {waiters.Count} waiting";

        return new MachineLockView(
            held ? Held : external is not null ? ExternallyHeld : Free,
            sentence,
            held ? state!.Holder : null,
            held ? state!.Reason : null,
            held ? state!.ReservedFor : [],
            held ? state!.Since : null,
            held ? state!.ExpiresAt : null,
            held ? state!.LockId : null,
            external,
            waiters,
            mirrorPath);
    }
}

/// <summary>
/// The one way in to the machine lock (critterstack#94) for the MCP tools, the REST routes, <c>report_activity</c> and the sweep: it
/// reads the hand-written LOCK before an acquire, sends the command through Wolverine (retrying one that lost a race on the lock's
/// stream), mirrors the result to the LOCK file and pulses the change signal, so a parked <c>acquire_machine_lock</c> or
/// <c>await_machine_lock</c> looks again at once. Reads load the inline snapshot.
/// </summary>
public sealed class MachineLockService(IWolverineRuntime runtime, IDocumentSessionFactory store, MachineLockMirror mirror, IServiceProvider services)
{
    public MachineLockMirror Mirror => mirror;

    public async Task<MachineLock?> LoadAsync(CancellationToken ct)
    {
        await using var session = store.QuerySession();
        return await session.LoadAsync<MachineLock>(MachineLock.Key, ct);
    }

    /// <summary>The lock as it stands, with a hand-written LOCK if there is one.</summary>
    public async Task<MachineLockView> StatusAsync(CancellationToken ct)
    {
        var state = await LoadAsync(ct);
        return MachineLockView.For(state, mirror.ExternalHolder(state), DateTimeOffset.UtcNow, mirror.FilePath);
    }

    /// <summary>Null when heavy work may run now for <paramref name="ask"/>; otherwise why not.</summary>
    public async Task<string?> BlocksAsync(MachineLockAsk ask, CancellationToken ct)
    {
        var state = await LoadAsync(ct);
        return MachineLockRules.Blocks(state, mirror.ExternalHolder(state), ask, DateTimeOffset.UtcNow);
    }

    public async Task<MachineLockResult> AcquireAsync(AcquireMachineLock command, CancellationToken ct)
    {
        // The hand-written LOCK is read before every attempt: a retry after a lost race sees the file as it is then.
        return await sendAsync(async () => await bus().InvokeAsync<MachineLockResult>(
            command with { External = mirror.ExternalHolder(await LoadAsync(ct)) }, ct), ct);
    }

    public Task<MachineLockResult> ReleaseAsync(ReleaseMachineLock command, CancellationToken ct)
        => sendAsync(() => bus().InvokeAsync<MachineLockResult>(command, ct), ct);

    public Task<MachineLockResult> RenewAsync(RenewMachineLock command, CancellationToken ct)
        => sendAsync(() => bus().InvokeAsync<MachineLockResult>(command, ct), ct);

    /// <summary>
    /// A holder's <c>report_activity</c> renews its lock too. Asks the store first, so the activity of every agent that holds no lock
    /// costs one document read and sends nothing.
    /// </summary>
    public async Task RenewForActivityAsync(string session, string agent, CancellationToken ct)
    {
        var state = await LoadAsync(ct);
        if (state is null || !state.IsHeldAt(DateTimeOffset.UtcNow) || !(state.HeldBy(session) || state.HeldBy(agent))) return;
        await RenewAsync(new RenewMachineLock([session, agent], null), ct);
    }

    /// <summary>One pass of the sweep: record a lease that ran out, and bring the LOCK file into line (a person may have deleted it, or
    /// a crash left this store's line behind).</summary>
    public async Task<MachineLockResult> SweepAsync(CancellationToken ct, DateTimeOffset? asOf = null)
        => await sendAsync(() => bus().InvokeAsync<MachineLockResult>(new ExpireMachineLock(asOf), ct), ct, asOf);

    private IMessageBus bus() => new MessageBus(runtime);

    /// <summary>
    /// An append to <c>machine-lock</c> that lost a race is sent again, with the same cooldowns as the gate and claim handlers' error policy
    /// (<see cref="Gates.StreamConflicts"/>). Retried here, around the whole send, rather than by a policy on the handler, because an acquire
    /// reads the hand-written LOCK before it sends: each attempt must see the file as it is then.
    /// </summary>
    private static async Task<MachineLockResult> retryConflictsAsync(Func<Task<MachineLockResult>> send, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await send();
            }
            catch (Exception e) when (attempt < Gates.StreamConflicts.Cooldowns.Length && Gates.StreamConflicts.IsConflict(e))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * Gates.StreamConflicts.Cooldowns[attempt].TotalMilliseconds), ct);
            }
        }
    }

    private async Task<MachineLockResult> sendAsync(Func<Task<MachineLockResult>> send, CancellationToken ct, DateTimeOffset? asOf = null)
    {
        var result = await retryConflictsAsync(send, ct);
        mirror.Sync(result.Lock, asOf ?? DateTimeOffset.UtcNow);
        if (result.Appended) services.GetService<CoordinationChangeSignal>()?.Pulse();
        return result;
    }
}

/// <summary>
/// Records a lease that ran out (<see cref="MachineLockExpired"/>) and keeps the LOCK file in line, every
/// <c>CritterStack:MachineLockSweepSeconds</c> (15). Only for a server that binds with Kestrel: an in-process test host drives
/// <see cref="MachineLockService.SweepAsync"/> itself.
/// </summary>
public sealed class MachineLockSweep(MachineLockService locks, IServiceProvider services, IConfiguration configuration, ILogger<MachineLockSweep> logger)
    : BackgroundService
{
    public const string IntervalSetting = "CritterStack:MachineLockSweepSeconds";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Hosting.DefaultAddress.BindsSockets(services)) return;

        var every = TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue(IntervalSetting, 15.0)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await locks.SweepAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "The machine lock sweep failed; trying again in {Seconds}s", every.TotalSeconds);
            }

            await Task.Delay(every, stoppingToken);
        }
    }
}
