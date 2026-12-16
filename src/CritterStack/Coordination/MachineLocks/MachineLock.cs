namespace CritterStack.Coordination.MachineLocks;

// The machine lock (critterstack#94): one lock per critterstack instance, for heavy work on the box. ASSERTED, like a claim: the
// holder's word that it is using the machine, leased so a holder that dies frees it by construction. One stream
// (`machine/lock`), folded into the inline MachineLock the reads serve, and mirrored to ~/.critter-gate/LOCK (MachineLockMirror)
// so a session that only knows that file's convention keeps working.
//
// ⚠️ The event types' namespace and names are stored names (CLAUDE.md, "The names the store keys on"): never move them.

/// <summary>The lock was taken, or its holder took it again (same <paramref name="LockId"/>) with a new reason or reservation.</summary>
/// <param name="LockId">This acquisition's id, carried on the LOCK file's line so the mirror knows a line as its own.</param>
/// <param name="Holder">An agent or session id: who may release and renew it.</param>
/// <param name="ReservedFor">Repositories (<c>owner/name</c>) and free tags whose agents may still run heavy work while it is held.</param>
/// <param name="LeaseMinutes">The lease each renewal extends it by.</param>
public record MachineLockAcquired(
    Guid LockId, string Holder, string? Reason, IReadOnlyList<string> ReservedFor, double LeaseMinutes, DateTimeOffset At, DateTimeOffset ExpiresAt);

/// <summary>The holder renewed the lease: by <c>renew_machine_lock</c>, or by its own <c>report_activity</c>.</summary>
public record MachineLockRenewed(Guid LockId, DateTimeOffset At, DateTimeOffset ExpiresAt);

/// <summary>The holder let it go.</summary>
public record MachineLockReleased(Guid LockId, string Holder, DateTimeOffset At);

/// <summary>The lease ran out with no renewal: the lock freed itself. <paramref name="At"/> is when this was recorded,
/// <paramref name="ExpiredAt"/> when the lease ended.</summary>
public record MachineLockExpired(Guid LockId, string Holder, DateTimeOffset At, DateTimeOffset ExpiredAt);

/// <summary>Someone asked for the lock while it was held, and waits its turn; a repeat keeps its place and renews it.</summary>
/// <param name="LeaseSeconds">How long the place lasts after each ask (critterstack#96): what the waiter asked for, or null for
/// <see cref="MachineLock.WaiterLease"/>. Null on every event written before it existed.</param>
public record MachineLockWaiterQueued(string Waiter, string? Reason, DateTimeOffset At, DateTimeOffset ExpiresAt, double? LeaseSeconds = null);

/// <summary>A waiter gave up its place.</summary>
public record MachineLockWaiterLeft(string Waiter, DateTimeOffset At);

/// <summary>One place in the queue. Live while <see cref="ExpiresAt"/> is ahead: a waiter that stopped asking loses its place.</summary>
public class MachineLockWaiter
{
    public string Waiter { get; set; } = "";
    public string? Reason { get; set; }
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The place's own lease (critterstack#96); 0 (a snapshot from before it) is <see cref="MachineLock.WaiterLease"/>.</summary>
    public double LeaseSeconds { get; set; }

    public TimeSpan Lease => LeaseSeconds > 0 ? TimeSpan.FromSeconds(LeaseSeconds) : MachineLock.WaiterLease;
}

/// <summary>
/// The machine lock as it stands: the write model the handler decides against (<see cref="MachineLockRules"/>) and the inline
/// snapshot the reads load. Liveness is read-time (<see cref="IsHeldAt"/>), as a claim's is, and <see cref="MachineLockExpired"/>
/// records the moment a lease that ran out was noticed, by the sweep or by the next command.
/// </summary>
public class MachineLock
{
    /// <summary>The one stream: one machine lock per critterstack instance.</summary>
    public const string Key = "machine/lock";

    /// <summary>A heavy suite can run for most of an hour, and a holder renews while it works.</summary>
    public static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(30);

    /// <summary>The longest one renewal may hold it: a holder that dies never keeps the machine for a day.</summary>
    public static readonly TimeSpan MaxLease = TimeSpan.FromHours(4);

    /// <summary>A waiter keeps its place this long after it last asked, unless it asked for less. <c>acquire_machine_lock</c> parks at
    /// most 240 seconds, so a waiter that calls again keeps it, and one that went away gives it up.</summary>
    public static readonly TimeSpan WaiterLease = TimeSpan.FromMinutes(5);

    /// <summary>The shortest place a waiter may ask for (critterstack#96): a caller that asks every few seconds, as
    /// <c>critterstack lock acquire</c> does, takes a short one, so a waiter killed while it waits loses its place within seconds
    /// instead of holding up the queue for <see cref="WaiterLease"/>.</summary>
    public static readonly TimeSpan MinWaiterLease = TimeSpan.FromSeconds(15);

    /// <summary>A waiter's place as asked for: left out, <see cref="WaiterLease"/>; otherwise between <see cref="MinWaiterLease"/> and it.</summary>
    public static TimeSpan ClampWaiterLease(TimeSpan? lease)
        => lease is not { } given || given <= TimeSpan.Zero ? WaiterLease : given < MinWaiterLease ? MinWaiterLease : given > WaiterLease ? WaiterLease : given;

    /// <summary>How many ended acquisitions are remembered, so a LOCK line left by one is known as this store's own.</summary>
    public const int EndedKept = 20;

    public static TimeSpan ClampLease(TimeSpan? lease)
        => lease is not { } given || given <= TimeSpan.Zero ? DefaultLease : given > MaxLease ? MaxLease : given;

    public string Id { get; set; } = Key;

    public Guid? LockId { get; set; }
    public string? Holder { get; set; }
    public string? Reason { get; set; }
    public List<string> ReservedFor { get; set; } = [];
    public double LeaseMinutes { get; set; }
    public DateTimeOffset? Since { get; set; }
    public DateTimeOffset? RenewedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>The queue, oldest first. Places whose lease ran out are dropped at the next event, and ignored before it.</summary>
    public List<MachineLockWaiter> Waiters { get; set; } = [];

    /// <summary>The ids of the last <see cref="EndedKept"/> acquisitions that were released or expired, newest last.</summary>
    public List<Guid> Ended { get; set; } = [];

    /// <summary>The last time the lock changed hands, for the status line.</summary>
    public DateTimeOffset? LastChangedAt { get; set; }

    public bool IsHeldAt(DateTimeOffset now) => LockId is not null && ExpiresAt > now;

    /// <summary>Held by the events, but its lease ran out and nothing has recorded that yet.</summary>
    public bool LapsedAt(DateTimeOffset now) => LockId is not null && ExpiresAt <= now;

    public TimeSpan Lease => LeaseMinutes > 0 ? TimeSpan.FromMinutes(LeaseMinutes) : DefaultLease;

    public IReadOnlyList<MachineLockWaiter> LiveWaiters(DateTimeOffset now) => Waiters.Where(x => x.ExpiresAt > now).ToList();

    /// <summary>Is this the holder (an agent or session id, compared exactly)?</summary>
    public bool HeldBy(string? who) => who is { Length: > 0 } && Holder == who;

    public void Apply(MachineLockAcquired e)
    {
        drop(e.At);
        // The same acquisition taken again keeps the time it was first taken.
        if (LockId != e.LockId) Since = e.At;
        LockId = e.LockId;
        Holder = e.Holder;
        Reason = e.Reason;
        ReservedFor = [.. e.ReservedFor];
        LeaseMinutes = e.LeaseMinutes;
        RenewedAt = e.At;
        ExpiresAt = e.ExpiresAt;
        LastChangedAt = e.At;
        Waiters.RemoveAll(x => x.Waiter == e.Holder);
    }

    public void Apply(MachineLockRenewed e)
    {
        drop(e.At);
        if (LockId != e.LockId) return;
        RenewedAt = e.At;
        ExpiresAt = e.ExpiresAt;
    }

    public void Apply(MachineLockReleased e)
    {
        drop(e.At);
        end(e.LockId, e.At);
    }

    public void Apply(MachineLockExpired e)
    {
        drop(e.At);
        end(e.LockId, e.At);
    }

    public void Apply(MachineLockWaiterQueued e)
    {
        drop(e.At);
        if (Waiters.FirstOrDefault(x => x.Waiter == e.Waiter) is { } place)
        {
            // A repeat keeps its place in the queue.
            place.Reason = e.Reason ?? place.Reason;
            place.ExpiresAt = e.ExpiresAt;
            place.LeaseSeconds = e.LeaseSeconds ?? 0;
            return;
        }

        Waiters.Add(new MachineLockWaiter
            { Waiter = e.Waiter, Reason = e.Reason, QueuedAt = e.At, ExpiresAt = e.ExpiresAt, LeaseSeconds = e.LeaseSeconds ?? 0 });
    }

    public void Apply(MachineLockWaiterLeft e)
    {
        drop(e.At);
        Waiters.RemoveAll(x => x.Waiter == e.Waiter);
    }

    private void end(Guid lockId, DateTimeOffset at)
    {
        if (LockId != lockId) return;

        Ended.Add(lockId);
        if (Ended.Count > EndedKept) Ended.RemoveRange(0, Ended.Count - EndedKept);

        LockId = null;
        Holder = null;
        Reason = null;
        ReservedFor = [];
        LeaseMinutes = 0;
        Since = null;
        RenewedAt = null;
        ExpiresAt = null;
        LastChangedAt = at;
    }

    // A place whose lease ran out by the time of this event is gone: deterministic, so a rebuild folds to the same snapshot.
    private void drop(DateTimeOffset at) => Waiters.RemoveAll(x => x.ExpiresAt <= at);
}
