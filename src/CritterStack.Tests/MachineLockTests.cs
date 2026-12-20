using System.Text.Json;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.MachineLocks;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using Wolverine;

namespace CritterStack.Tests;

/// <summary>
/// The machine lock (critterstack#94) against the REAL store: the commands append to <c>machine/lock</c>, the tools park and wake, the
/// LOCK file is mirrored (in a temporary folder, never this machine's <c>~/.critter-gate</c>), the holder's <c>report_activity</c>
/// renews it, and a heavy gate honours it. The rules themselves are <c>MachineLockRulesTests</c>.
/// </summary>
public class MachineLockTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;
    private readonly string _gate = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"critter-gate-{Guid.NewGuid():N}");

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("machine-lock",
            opts => opts.Services.AddSingleton(new MachineLockMirror(_gate)));

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_gate, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private MachineLockService locks => _host.Services.GetRequiredService<MachineLockService>();

    private string lockFile => Path.Combine(_gate, MachineLockMirror.FileName);

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private Task<MachineLockResult> acquire(string holder, bool wait = false, double? leaseMinutes = null, params string[] reservedFor)
        => locks.AcquireAsync(new AcquireMachineLock(holder, "a heavy suite", reservedFor, MachineLockEndpoints.Lease(leaseMinutes), wait), ct);

    private async Task<Type[]> stream()
    {
        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(MachineLock.Key, token: ct);
        return events.Select(x => x.Data.GetType()).ToArray();
    }

    [Fact]
    public async Task acquire_and_release_land_on_the_lock_stream_and_the_lock_file_follows()
    {
        var acquired = await acquire("marten-release", reservedFor: "JasperFx/marten");

        acquired.Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        (await stream()).ShouldBe([typeof(MachineLockAcquired)]);
        File.ReadAllText(lockFile).ShouldContain("held by marten-release (a heavy suite), reserved for JasperFx/marten");

        var status = await locks.StatusAsync(ct);
        status.State.ShouldBe(MachineLockView.Held);
        status.Holder.ShouldBe("marten-release");
        status.ReservedFor.ShouldBe(["JasperFx/marten"]);
        status.MirrorPath.ShouldBe(lockFile);

        (await locks.ReleaseAsync(new ReleaseMachineLock("marten-release"), ct)).Outcome.ShouldBe(MachineLockOutcomes.Released);
        (await stream()).ShouldBe([typeof(MachineLockAcquired), typeof(MachineLockReleased)]);
        File.Exists(lockFile).ShouldBeFalse();
        (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.Free);
    }

    [Fact]
    public async Task an_expired_lease_is_recorded_by_the_sweep_and_its_line_deleted()
    {
        await acquire("gone-agent", leaseMinutes: 10);
        File.Exists(lockFile).ShouldBeTrue();

        var swept = await locks.SweepAsync(ct, asOf: DateTimeOffset.UtcNow.AddMinutes(11));

        swept.Outcome.ShouldBe(MachineLockOutcomes.Expired);
        (await stream()).ShouldBe([typeof(MachineLockAcquired), typeof(MachineLockExpired)]);
        File.Exists(lockFile).ShouldBeFalse();
        (await locks.LoadAsync(ct))!.LockId.ShouldBeNull();
    }

    [Fact]
    public async Task a_hand_written_lock_holds_the_machine_until_it_is_gone_and_is_never_deleted()
    {
        Directory.CreateDirectory(_gate);
        File.WriteAllText(lockFile, "supervisor (wolverine): LocalGate, started 14:33\n");

        var refused = await acquire("marten-release");
        refused.Outcome.ShouldBe(MachineLockOutcomes.Held);
        refused.External.ShouldBe("supervisor (wolverine): LocalGate, started 14:33");
        (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.ExternallyHeld);
        (await locks.BlocksAsync(new MachineLockAsk(Repository: "JasperFx/marten"), ct)).ShouldNotBeNull().ShouldContain("hand-written LOCK");

        File.Delete(lockFile);
        (await acquire("marten-release")).Outcome.ShouldBe(MachineLockOutcomes.Acquired);

        // Someone writes one by hand while critterstack holds it: the release leaves theirs where it is.
        File.WriteAllText(lockFile, "a person: hands off\n");
        await locks.ReleaseAsync(new ReleaseMachineLock("marten-release"), ct);
        File.ReadAllText(lockFile).ShouldBe("a person: hands off\n");
    }

    [Fact]
    public async Task a_waiter_parked_in_acquire_machine_lock_takes_it_when_the_holder_releases()
    {
        await acquire("first");
        var signal = _host.Signal;

        var waiting = MachineLockTools.Acquire(locks, signal, "second", "next in line", null, null, wait: true, timeoutSeconds: 30, cancellationToken: ct);
        // The waiter is queued before the holder lets go.
        for (var i = 0; i < 100 && (await locks.LoadAsync(ct))!.Waiters.Count == 0; i++) await Task.Delay(50, ct);
        (await locks.LoadAsync(ct))!.Waiters.ShouldHaveSingleItem().Waiter.ShouldBe("second");

        await locks.ReleaseAsync(new ReleaseMachineLock("first"), ct);

        var answer = parse(await waiting);
        answer.GetProperty("outcome").GetString().ShouldBe(MachineLockOutcomes.Acquired);
        answer.GetProperty("machineLock").GetProperty("holder").GetString().ShouldBe("second");
        (await stream()).ShouldBe([typeof(MachineLockAcquired), typeof(MachineLockWaiterQueued), typeof(MachineLockReleased), typeof(MachineLockAcquired)]);
    }

    [Fact]
    public async Task a_waiter_whose_park_runs_out_is_told_its_place_and_keeps_it()
    {
        await acquire("first");

        var answer = parse(await MachineLockTools.Acquire(locks, _host.Signal, "second", null, null, null, wait: true, timeoutSeconds: 1, cancellationToken: ct));

        answer.GetProperty("outcome").GetString().ShouldBe(MachineLockOutcomes.Queued);
        answer.GetProperty("position").GetInt32().ShouldBe(1);
        answer.GetProperty("pending").GetBoolean().ShouldBeTrue();
        (await locks.StatusAsync(ct)).Waiters.ShouldHaveSingleItem().Waiter.ShouldBe("second");
    }

    [Fact]
    public async Task await_machine_lock_answers_at_once_for_the_reservation_and_waits_for_everyone_else()
    {
        await acquire("marten-release", reservedFor: "JasperFx/marten");
        var store = _host.Services.GetRequiredService<IDocumentSessionFactory>();

        var reserved = parse(await MachineLockTools.AwaitHeavyWork(locks, _host.Signal, store, repository: "JasperFx/marten", timeoutSeconds: 30,
            cancellationToken: ct));
        reserved.GetProperty("outcome").GetString().ShouldBe("allowed");

        var other = parse(await MachineLockTools.AwaitHeavyWork(locks, _host.Signal, store, repository: "JasperFx/wolverine", timeoutSeconds: 1,
            cancellationToken: ct));
        other.GetProperty("outcome").GetString().ShouldBe("timeout");
        other.GetProperty("blockedBy").GetString().ShouldNotBeNull().ShouldContain("held by marten-release");

        // A session's declared repository counts as its own word.
        (await _host.Bus.InvokeAsync<DeclarationResult>(new DeclareAgent("s-marten", "marten-worker", Environment.MachineName, "/code/marten",
            "JasperFx/marten", "main", null, null, TimeSpan.FromMinutes(10)), ct)).Succeeded.ShouldBeTrue();
        parse(await MachineLockTools.AwaitHeavyWork(locks, _host.Signal, store, session: "s-marten", timeoutSeconds: 30, cancellationToken: ct))
            .GetProperty("outcome").GetString().ShouldBe("allowed");
    }

    [Fact]
    public async Task the_holders_report_activity_renews_its_lease()
    {
        (await _host.Bus.InvokeAsync<DeclarationResult>(new DeclareAgent("s-holder", "holder-agent", Environment.MachineName, null, null, null,
            null, null, TimeSpan.FromMinutes(10)), ct)).Succeeded.ShouldBeTrue();
        // A 3-second lease, so that within a couple of seconds it is past its first half and a renewal is due.
        await acquire("s-holder", leaseMinutes: 0.05);
        var before = (await locks.LoadAsync(ct))!.ExpiresAt!.Value;
        await Task.Delay(TimeSpan.FromSeconds(1.7), ct);

        await AgentTools.ReportActivity(_host.Bus, locks, "s-holder", "holder-agent", "still building", null, ct);

        (await stream()).ShouldBe([typeof(MachineLockAcquired), typeof(MachineLockRenewed)]);
        (await locks.LoadAsync(ct))!.ExpiresAt!.Value.ShouldBeGreaterThan(before);
    }

    [Fact]
    public async Task only_the_holder_releases_or_renews_and_the_answer_says_who_holds_it()
    {
        await acquire("marten-release");

        var release = parse(await MachineLockTools.Release(locks, "someone-else", ct));
        release.GetProperty("error").GetString().ShouldBe(MachineLockOutcomes.NotHolder);
        release.GetProperty("errors")[0].GetString().ShouldNotBeNull().ShouldContain("held by marten-release");

        parse(await MachineLockTools.Renew(locks, "someone-else", null, ct)).GetProperty("error").GetString().ShouldBe(MachineLockOutcomes.NotHolder);
        parse(await MachineLockTools.Status(locks, ct)).GetProperty("holder").GetString().ShouldBe("marten-release");
    }

    // ------------------------------------------------------------------- a heavy gate honours the lock

    private async Task<GateCommandResult> startHeavyGate(string? session = null, Guid? machineLock = null)
        => await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted("polecat", "pc-gate", Guid.NewGuid(), null, "dotnet test", null, false,
            Environment.MachineName, Wait: true, Session: session, MachineLock: machineLock), ct);

    private async Task finish(GateCommandResult _)
    {
        await using var session = _host.Store.QuerySession();
        var evidence = await session.LoadAsync<GateEvidence>(GateEvidence.KeyFor("polecat", "pc-gate"), ct);
        foreach (var run in evidence!.Runs.Values.Where(x => !x.Finished))
            (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("polecat", "pc-gate", run.RunId, 0), ct)).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_heavy_gate_waits_while_someone_else_holds_the_machine_lock_and_its_holder_or_reservation_goes_ahead()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("polecat", MachineResourceTests.Polecat, "seed"), ct)).Succeeded.ShouldBeTrue();
        var held = await acquire("marten-release");

        var waiting = await startHeavyGate();
        waiting.Appended.ShouldBeFalse();
        waiting.WaitFor.ShouldNotBeNull().ShouldContain("the machine lock is held by marten-release");

        // The holder's own session, and a command run under the lock's id, go ahead.
        var own = await startHeavyGate(session: "marten-release");
        own.Appended.ShouldBeTrue();
        await finish(own);
        var underTheLock = await startHeavyGate(machineLock: held.Lock.LockId);
        underTheLock.Appended.ShouldBeTrue();
        await finish(underTheLock);

        // Reserved for the gate's repository, anyone's run of it goes ahead.
        (await acquire("marten-release", reservedFor: "JasperFx/polecat")).Outcome.ShouldBe(MachineLockOutcomes.Acquired);
        var reserved = await startHeavyGate();
        reserved.Appended.ShouldBeTrue();
        reserved.WaitFor.ShouldBeNull();
    }

    [Fact]
    public async Task a_heavy_gate_ignores_a_hand_written_lock_it_cannot_tell_from_its_own()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("polecat", MachineResourceTests.Polecat, "seed"), ct)).Succeeded.ShouldBeTrue();
        Directory.CreateDirectory(_gate);
        File.WriteAllText(lockFile, "supervisor: running this very gate\n");

        (await startHeavyGate()).Appended.ShouldBeTrue();
    }
}
