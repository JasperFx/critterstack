using Shouldly;
using CritterStack.Coordination.MachineLocks;

namespace CritterStack.Tests;

/// <summary>
/// The machine lock's rules (critterstack#94), pure over the lock and a clock that a test moves: acquire and release, the lease and
/// its expiry, the FIFO queue, the reservation's allow rule and a hand-written LOCK. <c>MachineLockTests</c> pins the same rules
/// through the store, the tools and the gate.
/// </summary>
public class MachineLockRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private static MachineLockDecision acquire(MachineLock state, string holder, DateTimeOffset at, bool wait = false, string? external = null,
        string? reason = null, IReadOnlyList<string>? reservedFor = null, TimeSpan? lease = null, TimeSpan? waiterLease = null)
        => MachineLockRules.Acquire(state, holder, reason, reservedFor, lease, wait, external, at, Guid.NewGuid(), waiterLease);

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(30);

    [Fact]
    public void a_free_lock_is_taken_with_a_thirty_minute_lease()
    {
        var state = new MachineLock();
        var decision = acquire(state, "marten-release", T0, reason: "Marten 10.2");

        decision.Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        var acquired = decision.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockAcquired>();
        acquired.ExpiresAt.ShouldBe(T0 + TimeSpan.FromMinutes(30));
        state.IsHeldAt(T0.AddMinutes(29)).ShouldBeTrue();
        state.Holder.ShouldBe("marten-release");
        state.Reason.ShouldBe("Marten 10.2");
        state.Since.ShouldBe(T0);
    }

    [Fact]
    public void someone_else_asking_without_waiting_is_told_held_and_nothing_is_recorded()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        var decision = acquire(state, "b", T0.AddMinutes(1));

        decision.Outcome.ShouldBe(MachineLockOutcomes.Held);
        decision.Refused.ShouldBeTrue();
        decision.Events.ShouldBeEmpty();
        state.Holder.ShouldBe("a");
    }

    [Fact]
    public void only_the_holder_releases_it()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        MachineLockRules.Release(state, "b", T0.AddMinutes(1)).Outcome.ShouldBe(MachineLockOutcomes.NotHolder);
        state.IsHeldAt(T0.AddMinutes(1)).ShouldBeTrue();

        var released = MachineLockRules.Release(state, "a", T0.AddMinutes(2));
        released.Outcome.ShouldBe(MachineLockOutcomes.Released);
        released.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockReleased>();
        state.IsHeldAt(T0.AddMinutes(2)).ShouldBeFalse();

        // Releasing what nobody holds is already true.
        var again = MachineLockRules.Release(state, "a", T0.AddMinutes(3));
        again.Outcome.ShouldBe(MachineLockOutcomes.Free);
        again.Events.ShouldBeEmpty();
    }

    [Fact]
    public void a_lease_that_runs_out_frees_the_lock_and_the_sweep_records_it_as_expired()
    {
        var state = new MachineLock();
        acquire(state, "a", T0, lease: TimeSpan.FromMinutes(10));
        var id = state.LockId!.Value;

        MachineLockRules.Expire(state, T0.AddMinutes(9)).Events.ShouldBeEmpty();
        state.IsHeldAt(T0.AddMinutes(11)).ShouldBeFalse("liveness is read-time: a dead holder frees it before anything is recorded");

        var swept = MachineLockRules.Expire(state, T0.AddMinutes(11));
        swept.Outcome.ShouldBe(MachineLockOutcomes.Expired);
        var expired = swept.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockExpired>();
        expired.Holder.ShouldBe("a");
        expired.ExpiredAt.ShouldBe(T0.AddMinutes(10));
        state.LockId.ShouldBeNull();
        state.Ended.ShouldContain(id);

        MachineLockRules.Expire(state, T0.AddMinutes(12)).Events.ShouldBeEmpty("an expiry is recorded once");
    }

    [Fact]
    public void the_next_command_after_a_lapsed_lease_records_the_expiry_before_it_takes_the_lock()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        var decision = acquire(state, "b", T0.AddMinutes(31));

        decision.Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        decision.Events.Select(x => x.GetType()).ShouldBe([typeof(MachineLockExpired), typeof(MachineLockAcquired)]);
        state.Holder.ShouldBe("b");
    }

    [Fact]
    public void a_renewal_extends_the_lease_and_one_early_in_it_records_nothing()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        var early = MachineLockRules.Renew(state, ["a"], null, T0.AddMinutes(5));
        early.Outcome.ShouldBe(MachineLockOutcomes.Renewed);
        early.Events.ShouldBeEmpty();

        var due = MachineLockRules.Renew(state, ["a"], null, T0.AddMinutes(20));
        due.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockRenewed>().ExpiresAt.ShouldBe(T0.AddMinutes(50));
        state.IsHeldAt(T0.AddMinutes(45)).ShouldBeTrue();

        MachineLockRules.Renew(state, ["b"], null, T0.AddMinutes(21)).Outcome.ShouldBe(MachineLockOutcomes.NotHolder);
        MachineLockRules.Renew(state, ["some-session", "a"], null, T0.AddMinutes(21)).Outcome
            .ShouldBe(MachineLockOutcomes.Renewed, "report_activity renews for the session or its agent name");
    }

    [Fact]
    public void the_holder_asking_again_keeps_the_same_acquisition_with_what_it_now_says()
    {
        var state = new MachineLock();
        acquire(state, "a", T0, reason: "first");
        var id = state.LockId;

        var again = acquire(state, "a", T0.AddMinutes(1), reason: "second", reservedFor: ["JasperFx/marten"]);

        again.Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        again.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockAcquired>().LockId.ShouldBe(id!.Value);
        state.Since.ShouldBe(T0);
        state.Reason.ShouldBe("second");
        state.ReservedFor.ShouldBe(["JasperFx/marten"]);

        acquire(state, "a", T0.AddMinutes(2), reason: "second", reservedFor: ["JasperFx/marten"]).Events.ShouldBeEmpty("unchanged, early in its lease");
    }

    [Fact]
    public void waiters_take_the_lock_first_come_first_served()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        acquire(state, "b", T0.AddMinutes(1), wait: true).ShouldSatisfyAllConditions(
            x => x.Outcome.ShouldBe(MachineLockOutcomes.Queued),
            x => x.Position.ShouldBe(1));
        acquire(state, "c", T0.AddMinutes(2), wait: true).Position.ShouldBe(2);

        MachineLockRules.Release(state, "a", T0.AddMinutes(3));

        // Free, but b was first: c keeps waiting, and one that never queued is told it is held.
        acquire(state, "c", T0.AddMinutes(3), wait: true).ShouldSatisfyAllConditions(
            x => x.Outcome.ShouldBe(MachineLockOutcomes.Queued),
            x => x.Position.ShouldBe(2));
        acquire(state, "d", T0.AddMinutes(3)).Outcome.ShouldBe(MachineLockOutcomes.Held);

        acquire(state, "b", T0.AddMinutes(3), wait: true).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        state.LiveWaiters(T0.AddMinutes(3)).Select(x => x.Waiter).ShouldBe(["c"]);

        MachineLockRules.Release(state, "b", T0.AddMinutes(4));
        acquire(state, "c", T0.AddMinutes(4), wait: true).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
    }

    [Fact]
    public void asking_again_keeps_a_waiters_place_and_records_nothing_early_in_it()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "b", T0, wait: true);
        acquire(state, "c", T0, wait: true);

        var again = acquire(state, "b", T0.AddMinutes(1), wait: true);
        again.Events.ShouldBeEmpty();
        again.Position.ShouldBe(1);

        // Past half its place's lease, asking again renews the place without moving it.
        var renewed = acquire(state, "b", T0.AddMinutes(3), wait: true);
        renewed.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterQueued>();
        renewed.Position.ShouldBe(1);
    }

    [Fact]
    public void a_waiter_that_stops_asking_loses_its_place()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "b", T0, wait: true);
        MachineLockRules.Release(state, "a", T0.AddMinutes(1));

        // b went away: past its place's lease, the next caller takes the free lock.
        acquire(state, "c", T0.AddMinutes(1) + MachineLock.WaiterLease).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        state.Waiters.ShouldBeEmpty("a place whose lease ran out is dropped at the next event");
    }

    [Fact]
    public void a_waiter_with_a_short_place_that_dies_stops_holding_up_the_queue_within_its_place()
    {
        // critterstack#96: `lock acquire --wait` asks every few seconds for a 30-second place. Killed while it waits, it stops asking.
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "dead", T0, wait: true, waiterLease: Short).Position.ShouldBe(1);
        acquire(state, "c", T0.AddSeconds(1), wait: true).Position.ShouldBe(2);
        acquire(state, "dead", T0.AddSeconds(20), wait: true, waiterLease: Short); // its last ask: the place now runs to T0+50s
        MachineLockRules.Release(state, "a", T0.AddSeconds(30));

        // Free, and the dead waiter is still first while its place lasts: the lock waits for it, and nobody else takes it.
        acquire(state, "c", T0.AddSeconds(40), wait: true).ShouldSatisfyAllConditions(
            x => x.Outcome.ShouldBe(MachineLockOutcomes.Queued),
            x => x.Position.ShouldBe(2));
        acquire(state, "d", T0.AddSeconds(40)).Outcome.ShouldBe(MachineLockOutcomes.Held);

        // Its place lapsed: it is never counted ahead of anyone again, and the next live waiter takes the lock.
        state.LiveWaiters(T0.AddSeconds(50)).Select(x => x.Waiter).ShouldBe(["c"]);
        MachineLockRules.PositionOf(state, "c", T0.AddSeconds(50)).ShouldBe(1);
        acquire(state, "c", T0.AddSeconds(50), wait: true).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        state.Holder.ShouldBe("c");
        state.Waiters.ShouldBeEmpty("the lapsed place is dropped at the next event");
    }

    [Fact]
    public void a_dead_waiter_is_never_given_the_lock()
    {
        // A dead waiter cannot ask, so the lock is only ever taken by a caller that asks: once its place lapsed, even a dead waiter's
        // own late ask starts again at the back.
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "dead", T0, wait: true, waiterLease: Short);
        acquire(state, "c", T0.AddSeconds(25), wait: true, waiterLease: Short);
        MachineLockRules.Release(state, "a", T0.AddSeconds(30));

        acquire(state, "c", T0.AddSeconds(31), wait: true, waiterLease: Short).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        acquire(state, "dead", T0.AddSeconds(32), wait: true, waiterLease: Short).ShouldSatisfyAllConditions(
            x => x.Outcome.ShouldBe(MachineLockOutcomes.Queued),
            x => x.Position.ShouldBe(1));
    }

    [Fact]
    public void a_short_place_is_renewed_by_asking_and_records_an_event_only_once_half_of_it_is_gone()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);

        var queued = acquire(state, "b", T0, wait: true, waiterLease: Short).Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterQueued>();
        queued.LeaseSeconds.ShouldBe(30);
        queued.ExpiresAt.ShouldBe(T0 + Short);
        state.Waiters.Single().Lease.ShouldBe(Short);

        // Asking every five seconds: the first two asks record nothing, the one past half the place renews it in place.
        acquire(state, "b", T0.AddSeconds(5), wait: true, waiterLease: Short).Events.ShouldBeEmpty();
        acquire(state, "b", T0.AddSeconds(10), wait: true, waiterLease: Short).Events.ShouldBeEmpty();
        var renewed = acquire(state, "b", T0.AddSeconds(16), wait: true, waiterLease: Short);
        renewed.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterQueued>().ExpiresAt.ShouldBe(T0.AddSeconds(46));
        renewed.Position.ShouldBe(1);
    }

    [Fact]
    public void a_place_is_five_minutes_unless_a_shorter_one_is_asked_for_and_never_shorter_than_fifteen_seconds()
    {
        MachineLock.ClampWaiterLease(null).ShouldBe(MachineLock.WaiterLease);
        MachineLock.ClampWaiterLease(TimeSpan.Zero).ShouldBe(MachineLock.WaiterLease);
        MachineLock.ClampWaiterLease(TimeSpan.FromSeconds(1)).ShouldBe(MachineLock.MinWaiterLease);
        MachineLock.ClampWaiterLease(TimeSpan.FromHours(1)).ShouldBe(MachineLock.WaiterLease);
        MachineLock.ClampWaiterLease(Short).ShouldBe(Short);

        // The default place is written as it was before a waiter could choose (no lease on the event), so the fold reads it the same.
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "b", T0, wait: true).Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterQueued>().LeaseSeconds.ShouldBeNull();
        state.Waiters.Single().Lease.ShouldBe(MachineLock.WaiterLease);

        // Asking for a different place renews it without moving it.
        acquire(state, "c", T0, wait: true);
        var shorter = acquire(state, "b", T0.AddSeconds(1), wait: true, waiterLease: Short);
        shorter.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterQueued>().ExpiresAt.ShouldBe(T0.AddSeconds(31));
        shorter.Position.ShouldBe(1);
    }

    [Fact]
    public void a_waiter_that_releases_gives_up_its_place()
    {
        var state = new MachineLock();
        acquire(state, "a", T0);
        acquire(state, "b", T0, wait: true);

        var left = MachineLockRules.Release(state, "b", T0.AddMinutes(1));

        left.Outcome.ShouldBe(MachineLockOutcomes.LeftQueue);
        left.Events.ShouldHaveSingleItem().ShouldBeOfType<MachineLockWaiterLeft>();
        state.LiveWaiters(T0.AddMinutes(1)).ShouldBeEmpty();
        state.Holder.ShouldBe("a");
    }

    [Fact]
    public void a_hand_written_lock_holds_the_machine_until_it_is_gone()
    {
        var state = new MachineLock();
        const string line = "supervisor (wolverine): LocalGate, started 14:33";

        acquire(state, "a", T0, external: line).Outcome.ShouldBe(MachineLockOutcomes.Held);
        acquire(state, "a", T0, wait: true, external: line).Outcome.ShouldBe(MachineLockOutcomes.Queued);
        state.IsHeldAt(T0).ShouldBeFalse();

        acquire(state, "a", T0.AddMinutes(1)).Outcome.ShouldBe(MachineLockOutcomes.Acquired, "the file is gone");
    }

    [Fact]
    public void a_reservation_lets_the_repositories_and_tags_it_names_run_heavy_work_and_nobody_else()
    {
        var state = new MachineLock();
        acquire(state, "marten-release", T0, reservedFor: ["JasperFx/marten", "net11-train"]);
        var now = T0.AddMinutes(1);

        MachineLockRules.Allows(state, null, new MachineLockAsk(Repository: "JasperFx/marten"), now).ShouldBeTrue();
        MachineLockRules.Allows(state, null, new MachineLockAsk(Repository: "jasperfx/MARTEN"), now).ShouldBeTrue("case never splits a repository");
        MachineLockRules.Allows(state, null, new MachineLockAsk(Tags: ["net11-train"]), now).ShouldBeTrue();
        MachineLockRules.Allows(state, null, new MachineLockAsk(Holder: "marten-release"), now).ShouldBeTrue("the holder runs its own heavy work");
        MachineLockRules.Allows(state, null, new MachineLockAsk(LockId: state.LockId), now).ShouldBeTrue("a command run under the lock");

        MachineLockRules.Blocks(state, null, new MachineLockAsk(Repository: "JasperFx/wolverine", Tags: ["wolverine"]), now)
            .ShouldNotBeNull().ShouldContain("held by marten-release");
        MachineLockRules.Blocks(state, null, new MachineLockAsk(), now).ShouldNotBeNull();

        // Free, everyone may; a hand-written LOCK, nobody may, whatever the reservation said.
        MachineLockRules.Release(state, "marten-release", now);
        MachineLockRules.Allows(state, null, new MachineLockAsk(), now).ShouldBeTrue();
        MachineLockRules.Allows(state, "someone's LOCK", new MachineLockAsk(Repository: "JasperFx/marten"), now).ShouldBeFalse();
    }

    [Fact]
    public void a_reservation_is_repositories_and_tags_and_nothing_else()
    {
        var decision = acquire(new MachineLock(), "a", T0, reservedFor: ["JasperFx/marten", "a/b/c", " ", "jasperfx/marten"]);

        decision.Errors.ShouldHaveSingleItem().ShouldContain("'a/b/c'");

        var state = new MachineLock();
        acquire(state, "a", T0, reservedFor: ["JasperFx/marten", " ", "jasperfx/marten", "release"]);
        state.ReservedFor.ShouldBe(["JasperFx/marten", "release"]);
    }

    [Fact]
    public void a_holder_is_required_and_the_lease_is_bounded()
    {
        acquire(new MachineLock(), " ", T0).Errors.ShouldHaveSingleItem().ShouldContain("'holder'");
        MachineLockRules.Release(new MachineLock(), "", T0).Errors.ShouldNotBeEmpty();

        var state = new MachineLock();
        acquire(state, "a", T0, lease: TimeSpan.FromDays(3));
        state.ExpiresAt.ShouldBe(T0 + MachineLock.MaxLease);
    }

    [Fact]
    public void the_fold_is_the_same_whether_an_event_is_applied_once_or_twice()
    {
        // The handler applies what it appends to the aggregate it decided on; a fold that sees the event again must not move.
        var state = new MachineLock();
        var events = new List<object>();
        events.AddRange(acquire(state, "a", T0).Events);
        events.AddRange(acquire(state, "b", T0, wait: true).Events);
        events.AddRange(acquire(state, "c", T0, wait: true, waiterLease: Short).Events);
        events.AddRange(MachineLockRules.Release(state, "a", T0.AddMinutes(1)).Events);

        var twice = new MachineLock();
        foreach (var e in events)
        {
            apply(twice, e);
            apply(twice, e);
        }

        twice.LockId.ShouldBe(state.LockId);
        twice.Ended.ShouldBe(state.Ended);
        twice.Waiters.Select(x => x.Waiter).ShouldBe(state.Waiters.Select(x => x.Waiter));
        twice.Waiters.Select(x => x.Lease).ShouldBe(state.Waiters.Select(x => x.Lease));
    }

    private static void apply(MachineLock state, object e)
    {
        switch (e)
        {
            case MachineLockAcquired x: state.Apply(x); break;
            case MachineLockRenewed x: state.Apply(x); break;
            case MachineLockReleased x: state.Apply(x); break;
            case MachineLockExpired x: state.Apply(x); break;
            case MachineLockWaiterQueued x: state.Apply(x); break;
            case MachineLockWaiterLeft x: state.Apply(x); break;
        }
    }
}
