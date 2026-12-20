namespace CritterStack.Coordination.MachineLocks;

/// <summary>What a machine lock command came to.</summary>
public static class MachineLockOutcomes
{
    /// <summary>The caller holds the lock now (taken, or taken again).</summary>
    public const string Acquired = "acquired";

    /// <summary>Someone else holds it, or a hand-written LOCK does, or others wait ahead; the caller did not ask to wait.</summary>
    public const string Held = "held";

    /// <summary>Someone else holds it; the caller has a place in the queue.</summary>
    public const string Queued = "queued";

    public const string Released = "released";

    /// <summary>A waiter gave up its place.</summary>
    public const string LeftQueue = "left-queue";

    public const string Renewed = "renewed";

    /// <summary>A release or renewal by someone who neither holds the lock nor waits for it.</summary>
    public const string NotHolder = "not-holder";

    /// <summary>A release or renewal while nothing holds it: already true, nothing recorded.</summary>
    public const string Free = "free";

    /// <summary>The sweep found a lease that ran out and recorded it.</summary>
    public const string Expired = "expired";
}

/// <summary>
/// One decision: the events to append, in order, and what the caller is told. <see cref="Errors"/> refuses the command outright
/// (a 400); <see cref="Refused"/> is an answer the caller has to act on (held, not the holder: a 409), with the lock as it stands.
/// </summary>
public record MachineLockDecision(IReadOnlyList<object> Events, string Outcome, IReadOnlyList<string> Errors, int? Position = null)
{
    public bool Refused => Outcome is MachineLockOutcomes.Held or MachineLockOutcomes.NotHolder;

    public static MachineLockDecision Invalid(params string[] errors) => new([], "", errors);
}

/// <summary>Who is asking whether heavy work may run now: the lock's holder may, and so may anyone the reservation names.</summary>
/// <param name="Holder">An agent or session id; the holder may always run its own heavy work.</param>
/// <param name="LockId">The acquisition a command runs under (<c>critterstack lock acquire -- …</c> sets <c>CRITTERSTACK_MACHINE_LOCK</c>).</param>
/// <param name="Repository">The <c>owner/name</c> the work is for.</param>
/// <param name="Tags">Free tags the work carries (a gate's plan slug and <c>{plan}/{node}</c>).</param>
public record MachineLockAsk(string? Holder = null, Guid? LockId = null, string? Repository = null, IReadOnlyList<string>? Tags = null)
{
    public IEnumerable<string> Holders => Holder is { Length: > 0 } one ? [one] : [];
}

/// <summary>
/// The machine lock's rules, pure over the lock, the command and the clock, so each one is tested without a store or a clock to
/// move (<c>MachineLockRulesTests</c>). <see cref="MachineLockHandler"/> appends what these decide.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One lock. A holder is an agent or session id; only it releases or renews.</item>
/// <item>A lease (default 30 minutes): a holder that stops renewing frees the machine by construction, and the next command or the
/// sweep records <see cref="MachineLockExpired"/>.</item>
/// <item>Waiters form a FIFO queue, and only the first live waiter may take a free lock; a waiter keeps its place while it keeps
/// asking (<see cref="MachineLock.WaiterLease"/>, or the shorter place it asked for), so one that went away never holds up the rest
/// for long. A place that lapsed is never counted ahead of anyone: the next live waiter goes first (critterstack#96).</item>
/// <item>A hand-written <c>~/.critter-gate/LOCK</c> (any line that is not this store's own) holds the machine for someone outside
/// critterstack until the file is gone. Nothing here deletes it.</item>
/// <item>A reservation names repositories and tags whose agents may still run heavy work while the lock is held
/// (<see cref="Allows"/>). It never lets them take the lock.</item>
/// </list>
/// </remarks>
public static class MachineLockRules
{
    public const int MaxHolderLength = 128;

    /// <summary>The lock as of <paramref name="now"/>: a lease that ran out is recorded as expired first.</summary>
    public static IReadOnlyList<object> Normalize(MachineLock state, DateTimeOffset now)
    {
        if (!state.LapsedAt(now)) return [];
        var expired = new MachineLockExpired(state.LockId!.Value, state.Holder!, now, state.ExpiresAt!.Value);
        state.Apply(expired);
        return [expired];
    }

    /// <param name="external">The hand-written LOCK's line, or null when there is none (<see cref="MachineLockMirror.ExternalHolder"/>).</param>
    /// <param name="newLockId">The id a fresh acquisition takes.</param>
    /// <param name="waiterLease">With <paramref name="wait"/>: how long the place lasts after this ask (critterstack#96); null for
    /// <see cref="MachineLock.WaiterLease"/>. A caller that asks again every few seconds takes a short one.</param>
    public static MachineLockDecision Acquire(MachineLock state, string holder, string? reason, IReadOnlyList<string>? reservedFor, TimeSpan? lease,
        bool wait, string? external, DateTimeOffset now, Guid newLockId, TimeSpan? waiterLease = null)
    {
        var errors = validateHolder(holder);
        var reserved = Reservation(reservedFor, errors);
        if (errors.Count > 0) return MachineLockDecision.Invalid([.. errors]);

        holder = holder.Trim();
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var events = Normalize(state, now).ToList();

        // Taken again by its holder: the same acquisition, with the reason, reservation and lease as now said. Unchanged and early in
        // its lease, it records nothing, so asking again is cheap.
        if (state.IsHeldAt(now) && state.HeldBy(holder))
        {
            var length = lease is null ? state.Lease : MachineLock.ClampLease(lease);
            var changed = reason != state.Reason || !reserved.SequenceEqual(state.ReservedFor) || length.TotalMinutes != state.LeaseMinutes;
            if (changed || renewalDue(state, now, length))
            {
                var again = new MachineLockAcquired(state.LockId!.Value, holder, reason, reserved, length.TotalMinutes, now, now + length);
                state.Apply(again);
                events.Add(again);
            }

            return new MachineLockDecision(events, MachineLockOutcomes.Acquired, []);
        }

        var ahead = state.LiveWaiters(now).TakeWhile(x => x.Waiter != holder).Count();
        var free = !state.IsHeldAt(now) && external is null;

        if (free && ahead == 0)
        {
            var length = MachineLock.ClampLease(lease);
            var acquired = new MachineLockAcquired(newLockId, holder, reason, reserved, length.TotalMinutes, now, now + length);
            state.Apply(acquired);
            events.Add(acquired);
            return new MachineLockDecision(events, MachineLockOutcomes.Acquired, []);
        }

        if (!wait) return new MachineLockDecision(events, MachineLockOutcomes.Held, []);

        var placeLease = MachineLock.ClampWaiterLease(waiterLease);
        var place = state.LiveWaiters(now).FirstOrDefault(x => x.Waiter == holder);
        if (place is null || place.ExpiresAt - now < placeLease / 2 || place.Lease != placeLease || reason is not null && reason != place.Reason)
        {
            // The default place is written as it always was (no lease on the event), so a store read by the code before #96 folds the same.
            var queued = new MachineLockWaiterQueued(holder, reason, now, now + placeLease,
                placeLease == MachineLock.WaiterLease ? null : placeLease.TotalSeconds);
            state.Apply(queued);
            events.Add(queued);
        }

        return new MachineLockDecision(events, MachineLockOutcomes.Queued, [], PositionOf(state, holder, now));
    }

    public static MachineLockDecision Release(MachineLock state, string holder, DateTimeOffset now)
    {
        var errors = validateHolder(holder);
        if (errors.Count > 0) return MachineLockDecision.Invalid([.. errors]);

        holder = holder.Trim();
        var events = Normalize(state, now).ToList();

        if (state.IsHeldAt(now) && state.HeldBy(holder))
        {
            var released = new MachineLockReleased(state.LockId!.Value, holder, now);
            state.Apply(released);
            events.Add(released);
            return new MachineLockDecision(events, MachineLockOutcomes.Released, []);
        }

        // A waiter that no longer wants it gives up its place.
        if (state.LiveWaiters(now).Any(x => x.Waiter == holder))
        {
            var left = new MachineLockWaiterLeft(holder, now);
            state.Apply(left);
            events.Add(left);
            return new MachineLockDecision(events, MachineLockOutcomes.LeftQueue, []);
        }

        return new MachineLockDecision(events, state.IsHeldAt(now) ? MachineLockOutcomes.NotHolder : MachineLockOutcomes.Free, []);
    }

    /// <param name="lease">The new lease; null keeps the one it was taken with.</param>
    /// <param name="holders">Who is renewing: one id, or a session and its agent name (<c>report_activity</c> renews for either).</param>
    public static MachineLockDecision Renew(MachineLock state, IReadOnlyList<string> holders, TimeSpan? lease, DateTimeOffset now)
    {
        var errors = holders.Count == 0 ? validateHolder("") : holders.SelectMany(validateHolder).ToList();
        if (errors.Count > 0) return MachineLockDecision.Invalid([.. errors]);

        var events = Normalize(state, now).ToList();
        if (!state.IsHeldAt(now)) return new MachineLockDecision(events, MachineLockOutcomes.Free, []);
        if (!holders.Any(x => state.HeldBy(x.Trim()))) return new MachineLockDecision(events, MachineLockOutcomes.NotHolder, []);

        var length = lease is null ? state.Lease : MachineLock.ClampLease(lease);
        if (length.TotalMinutes != state.LeaseMinutes)
        {
            // A new lease length is the holder saying so: recorded as the acquisition taken again.
            var again = new MachineLockAcquired(state.LockId!.Value, state.Holder!, state.Reason, state.ReservedFor, length.TotalMinutes, now, now + length);
            state.Apply(again);
            events.Add(again);
        }
        else if (renewalDue(state, now, length))
        {
            var renewed = new MachineLockRenewed(state.LockId!.Value, now, now + length);
            state.Apply(renewed);
            events.Add(renewed);
        }

        return new MachineLockDecision(events, MachineLockOutcomes.Renewed, []);
    }

    /// <summary>The sweep: a lease that ran out is recorded as expired, and nothing else.</summary>
    public static MachineLockDecision Expire(MachineLock state, DateTimeOffset now)
    {
        var events = Normalize(state, now);
        return new MachineLockDecision(events, events.Count > 0 ? MachineLockOutcomes.Expired : MachineLockOutcomes.Free, []);
    }

    /// <summary>
    /// May heavy work run now for <paramref name="ask"/>? Yes when nothing holds the machine, when the asker holds the lock, or when the
    /// lock's reservation names the asker's repository or one of its tags. A hand-written LOCK holds it for everyone: its line cannot
    /// say who it reserves the machine for. Null when it may; otherwise why not.
    /// </summary>
    public static string? Blocks(MachineLock? state, string? external, MachineLockAsk ask, DateTimeOffset now)
    {
        if (external is not null) return $"the machine is held by a hand-written LOCK: {external}";
        if (state is null || !state.IsHeldAt(now)) return null;
        if (ask.Holders.Any(state.HeldBy) || ask.LockId is { } id && id == state.LockId) return null;
        if (ReservedFor(state, ask)) return null;
        return $"the machine lock is held by {Describe(state, now)}";
    }

    public static bool Allows(MachineLock? state, string? external, MachineLockAsk ask, DateTimeOffset now) => Blocks(state, external, ask, now) is null;

    /// <summary>Does the lock's reservation name the asker's repository or one of its tags? Case never splits a repository or a tag.</summary>
    public static bool ReservedFor(MachineLock state, MachineLockAsk ask)
    {
        var names = new List<string>();
        if (ask.Repository is { Length: > 0 } repository) names.Add(repository.Trim());
        names.AddRange((ask.Tags ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
        return names.Any(x => state.ReservedFor.Contains(x, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>"net11-lead (Marten 10.2 release) for 12 minutes, reserved for JasperFx/marten, until 15:04Z".</summary>
    public static string Describe(MachineLock state, DateTimeOffset now)
    {
        var said = state.Holder ?? "nobody";
        if (state.Reason is { } reason) said += $" ({reason})";
        if (state.Since is { } since) said += $" for {Claims.MachineResources.Took(now - since)}";
        if (state.ReservedFor.Count > 0) said += $", reserved for {string.Join(", ", state.ReservedFor)}";
        if (state.ExpiresAt is { } expires) said += $", lease until {expires.UtcDateTime:HH:mm}Z";
        return said;
    }

    /// <summary>1-based place among the live waiters, or null when not queued.</summary>
    public static int? PositionOf(MachineLock state, string waiter, DateTimeOffset now)
    {
        var live = state.LiveWaiters(now);
        for (var i = 0; i < live.Count; i++)
        {
            if (live[i].Waiter == waiter) return i + 1;
        }

        return null;
    }

    /// <summary>A reservation as stored: trimmed, no blanks, each once (ignoring case), in the order given. A repository is <c>owner/name</c>;
    /// anything without a slash is a free tag.</summary>
    public static IReadOnlyList<string> Reservation(IReadOnlyList<string>? reservedFor, List<string> errors)
    {
        var kept = new List<string>();
        foreach (var raw in reservedFor ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var name = raw.Trim();
            if (name.Contains('/') && name.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
            {
                errors.Add($"reservedFor '{name}' is neither a repository (owner/name) nor a tag (no '/')");
                continue;
            }

            if (!kept.Contains(name, StringComparer.OrdinalIgnoreCase)) kept.Add(name);
        }

        return kept;
    }

    // Less than half the lease left: a heartbeat early in a lease records nothing, as a declaration's does.
    private static bool renewalDue(MachineLock state, DateTimeOffset now, TimeSpan lease) => state.ExpiresAt is not { } expires || expires - now < lease / 2;

    private static List<string> validateHolder(string? holder)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(holder)) errors.Add("'holder' (your agent or session id) is required");
        else if (holder.Trim().Length > MaxHolderLength) errors.Add($"holder '{holder}' is longer than {MaxHolderLength} characters");
        return errors;
    }
}
