using JasperFx.Events;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Gates;

// [WriteModel] finds the stream on the command as {modelTypeName}Id.

/// <summary><c>critterstack gate exec</c> started a command against a gate.</summary>
/// <param name="Wait">The caller waits for room on a machine resource the node uses: when another node holds it, nothing is recorded
/// and the answer says who holds it. False (an older <c>gate exec</c>, or <c>--no-wait</c>) records the start whatever holds it.</param>
/// <param name="Session">The session that ran <c>gate exec</c> (<c>CLAUDE_CODE_SESSION_ID</c>): the machine lock's holder runs its own heavy gates.</param>
/// <param name="MachineLock">The machine lock acquisition the command runs under (<c>CRITTERSTACK_MACHINE_LOCK</c>, set by <c>critterstack lock acquire -- …</c>).</param>
public record RecordGateRunStarted(string Plan, string NodeId, Guid RunId, string? Step, string Command, string? Commit, bool Dirty, string? Host,
    int? Pid = null, DateTimeOffset? ProcessStartedAt = null, bool Wait = false, string? Session = null, Guid? MachineLock = null)
{
    public string GateEvidenceId => GateEvidence.KeyFor(Plan, NodeId);

    /// <summary>The stream two starts on one machine resource collide on, as two claims do.</summary>
    public string MachineSlotsId => Claims.MachineSlots.Key;
}

/// <summary>That command exited. <paramref name="Timeout"/> is the limit it was killed at, null when it exited on its own.</summary>
public record RecordGateRunFinished(string Plan, string NodeId, Guid RunId, int ExitCode, TimeSpan? Duration = null, string? OutputTail = null,
    TimeSpan? Timeout = null)
{
    public string GateEvidenceId => GateEvidence.KeyFor(Plan, NodeId);
}

/// <summary>An agent's own word on a gate. Recorded always; decides the gate only where a person allowed it.</summary>
public record AssertGateResult(string Plan, string NodeId, bool Passed, string By, string? Note)
{
    public string GateEvidenceId => GateEvidence.KeyFor(Plan, NodeId);
}

/// <summary>What a gate command did. <see cref="Counts"/> is false for an assertion no person has
/// allowed to decide the gate: recorded, visible, and moving nothing. <see cref="WaitFor"/> says what a start that asked to wait is waiting
/// on: nothing was recorded, and the caller asks again.</summary>
public record GateCommandResult(IReadOnlyList<string> Errors, bool Appended, bool NotFound = false, bool Counts = true, string? WaitFor = null)
{
    public bool Succeeded => Errors.Count == 0 && !NotFound;

    public static GateCommandResult Refused(params string[] errors) => new(errors, false);
}

/// <summary>
/// Records a gate's own evidence. Every command names a test-run gate of an active plan, or a run of its repository's gate on an
/// issue or pr node, or is refused: evidence about a node that takes none, or that is not there, is evidence about nothing.
/// </summary>
public static class GateHandler
{
    /// <summary>Parallel steps of one gate race on its one stream: an append that lost is retried (<see cref="StreamConflicts"/>).</summary>
    public static void Configure(Wolverine.Runtime.Handlers.HandlerChain chain) => StreamConflicts.Retry(chain);

    public static async Task<GateCommandResult> Handle(
        RecordGateRunStarted command, [WriteModel(Required = false)] IEventStream<GateEvidence> stream,
        [WriteModel(Required = false)] IEventStream<Claims.MachineSlots> machine,
        IPlanReader plans, IObservationReader observations, MachineLocks.MachineLockService locks, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct, runOf: command.Step ?? "") is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(command.Command)) return GateCommandResult.Refused("'command' (what is being run) is required");

        // A retried POST of a start already recorded is the same fact, not a second run.
        if (stream.Aggregate?.Runs.Values.Any(x => x.RunId == command.RunId) == true) return new GateCommandResult([], false);

        // A machine resource the node uses: the run takes the lease. One that asked to wait is told who holds it and records nothing, so
        // it never starts on a full fleet; one that did not is recorded whatever holds it, since gate exec never fails the command. Either way the start
        // appends to the machine's slots, so two starts at once, or a start and a claim, cannot both count an empty machine.
        var registry = await plans.LoadAsync(ct);
        var document = registry.Find(command.Plan)!.Document!;
        var used = Claims.MachineResources.UsedBy(document, document.FindNode(command.NodeId)!);
        if (used.Count > 0)
        {
            if (command.Wait)
            {
                var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct)).GetValueOrDefault(command.Plan);
                if (Claims.MachineResources.Blocking(status?.MachineResources ?? [], used, command.Plan, command.NodeId) is { Count: > 0 } blocking)
                    return new GateCommandResult([], false, WaitFor: Claims.MachineResources.Waiting(blocking, now));

                // A heavy gate honours the machine lock (critterstack#94): it waits while someone else holds it, unless the lock is its own
                // (the session that took it, or a command run under `critterstack lock acquire --`) or reserved for the gate's repository,
                // its plan or the gate itself. Only critterstack's own lock: a hand-written ~/.critter-gate/LOCK cannot say who wrote it,
                // and a session that wrote one by hand would wait on itself.
                if (used.Contains(Claims.MachineResources.Heavy))
                {
                    var node = document.FindNode(command.NodeId)!;
                    var ask = new MachineLocks.MachineLockAsk(command.Session, command.MachineLock, node.Repo,
                        [command.Plan, $"{command.Plan}/{command.NodeId}"]);
                    if (MachineLocks.MachineLockRules.Blocks(await locks.LoadAsync(ct), null, ask, now) is { } held)
                        return new GateCommandResult([], false, WaitFor: held);
                }
            }

            machine.AppendOne(new Claims.PlanAgentSlotTaken(command.NodeId, command.Step ?? "gate exec", now));
        }

        stream.AppendOne(new GateRunStarted(command.RunId, command.Step, command.Command, command.Commit, command.Dirty, command.Host, now,
            command.Pid, command.ProcessStartedAt));
        return new GateCommandResult([], true);
    }

    public static async Task<GateCommandResult> Handle(
        RecordGateRunFinished command, [WriteModel(Required = false)] IEventStream<GateEvidence> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct, runOf: "finish") is { } refusal) return refusal;

        var run = stream.Aggregate?.Runs.Values.FirstOrDefault(x => x.RunId == command.RunId);
        if (run is null) return GateCommandResult.Refused($"no run '{command.RunId}' was started on this gate, or a newer one replaced it");
        if (run.Finished) return new GateCommandResult([], false);

        // The tail is bounded here as well as in the wrapper: anyone can post to this route.
        var duration = command.Duration is { } took && took >= TimeSpan.Zero ? took : (TimeSpan?)null;
        var timeout = command.Timeout is { } limit && limit > TimeSpan.Zero ? limit : (TimeSpan?)null;
        stream.AppendOne(new GateRunFinished(command.RunId, command.ExitCode, now, duration, GateOutput.Bound(command.OutputTail), timeout));
        return new GateCommandResult([], true);
    }

    public static async Task<GateCommandResult> Handle(
        AssertGateResult command, [WriteModel(Required = false)] IEventStream<GateEvidence> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (await refusalFor(command.Plan, command.NodeId, plans, ct) is { } refusal) return refusal;
        if (string.IsNullOrWhiteSpace(command.By)) return GateCommandResult.Refused("'by' (who is asserting) is required");

        var allowed = (await plans.LoadAsync(ct)).Find(command.Plan)!.Document!.AssertionsAllowed.ContainsKey(command.NodeId);

        if (stream.Aggregate?.Asserted is { } said && said.Passed == command.Passed && said.By == command.By && said.Note == command.Note)
        {
            return new GateCommandResult([], false, Counts: allowed);
        }

        stream.AppendOne(new GateResultAsserted(command.Passed, command.By, command.Note, now));
        return new GateCommandResult([], true, Counts: allowed);
    }

    /// <param name="runOf">The step a run names, for a run rather than an assertion: an issue or pr node takes a run of a repository's gate, which always names one.</param>
    private static async Task<GateCommandResult?> refusalFor(string plan, string nodeId, IPlanReader plans, CancellationToken ct, string? runOf = null)
    {
        var registered = (await plans.LoadAsync(ct)).Find(plan);
        if (registered?.Document is not { } document) return new GateCommandResult([$"no active plan '{plan}'"], false, NotFound: true);

        var node = document.FindNode(nodeId);
        if (node is null) return new GateCommandResult([$"plan '{plan}' has no node '{nodeId}'"], false, NotFound: true);

        if (node.Kind == PlanNodeKind.TestRunGate) return null;

        if (LocalGates.Applies(node.Kind) && runOf is not null)
            return runOf.Length > 0 ? null : GateCommandResult.Refused($"node '{nodeId}' is a {PlanWire.ToWire(node.Kind)} node: a run on it names the repository gate it ran, with --step");

        return GateCommandResult.Refused($"node '{nodeId}' is a {PlanWire.ToWire(node.Kind)} node — only a test-run gate takes run evidence");
    }
}
