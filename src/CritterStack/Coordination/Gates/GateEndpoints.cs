using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Security;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.Coordination.Gates;

/// <summary>What <c>critterstack gate exec</c> posts when it starts a command. <c>RunId</c> is the
/// caller's, so a retried POST is recognised as the same run. <c>Wait</c>: hold the start while another node holds a machine
/// resource this node uses, answering <c>wait</c> with who holds it. <c>Session</c> and <c>MachineLock</c>: who is running it, so the
/// machine lock's own holder is never held up by it (critterstack#94).</summary>
public record GateRunStartRequest(Guid RunId, string? Step, string Command, string? Commit, bool Dirty, string? Host,
    int? Pid = null, DateTimeOffset? ProcessStartedAt = null, bool? Wait = null, string? Session = null, Guid? MachineLock = null);

/// <summary>What <c>critterstack gate exec</c> posts when the command exits: its exit code, how long it ran, and
/// the last lines it printed, which say why a failure failed and decide nothing. <c>TimeoutSeconds</c>
/// is the limit the command was killed at, absent when it exited on its own.</summary>
public record GateRunFinishRequest(int ExitCode, double? DurationSeconds = null, string? OutputTail = null, double? TimeoutSeconds = null);

/// <summary>An agent's own word on a gate.</summary>
public record GateResultRequest(bool Passed, string? By, string? Note);

/// <summary>A gate run's start or finish as recorded: <c>wait</c> when the start is held for a machine resource (nothing recorded),
/// <c>reserved</c> when an exclusive node keeps the machine (the start is still recorded). Each is left out when it does not apply.</summary>
public record GateRunRecorded(Guid RunId, bool Recorded,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Wait = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reserved = null);

/// <summary>An asserted result: whether it was recorded, and whether it decides the gate.</summary>
public record GateResultRecorded(bool Recorded, bool Counts);

/// <summary>200 with what was recorded, 404 for no such plan or node, 400 refused, 409 when the gate's stream kept moving.</summary>
public union GateRunOutcome(GateRunRecorded, ProblemDetails);

/// <summary>200 with the asserted result, 404 for no such plan or node, 400 refused, 409 when the gate's stream kept moving.</summary>
public union GateResultOutcome(GateResultRecorded, ProblemDetails);

/// <summary>
/// A test-run gate's own evidence over REST, every route under
/// <c>/api/plans</c>. The run routes are what <c>critterstack gate exec</c> calls; the result route is the
/// twin of the <c>report_gate_result</c> MCP tool; the allow and re-verify routes are a person's, relayed over MCP only by the
/// plan's live lead.
/// </summary>
public static class GateEndpoints
{
    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-runs")]
    public static async Task<GateRunOutcome> StartRun(string slug, string id, GateRunStartRequest request, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var appended = await appendAsync(() => bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted(slug, id, request.RunId, request.Step, request.Command, request.Commit, request.Dirty, request.Host,
                request.Pid, request.ProcessStartedAt, request.Wait == true, request.Session, request.MachineLock), ct));
        if (appended.Value is ProblemDetails refused) return refused;
        var result = (GateCommandResult)appended.Value!;

        // Held for a machine resource: nothing recorded, and `gate exec` asks again until it has room.
        if (result.WaitFor is { } waitFor) return new GateRunRecorded(request.RunId, false, Wait: waitFor);

        // A gate run is never refused, even while an exclusive node keeps the machine: `gate exec` never fails the command. It is told,
        // after the append, so the start is on record whatever the reservation read finds.
        return await reservedFor(slug, id, plans, observations, ct) is { } reserved
            ? new GateRunRecorded(request.RunId, result.Appended, Reserved: reserved)
            : new GateRunRecorded(request.RunId, result.Appended);
    }

    /// <summary>What a gate run starting on this node should hear about an exclusive node's reservation, or null.</summary>
    private static async Task<string?> reservedFor(string slug, string id, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        if (!Claims.MachineReservation.Any(registry.All().Where(x => x.IsValid))) return null;

        var reservation = PlanStatus.ForAll(registry, await observations.LoadAsync(ct)).Values.FirstOrDefault()?.Reservation;
        return reservation is null || reservation.Plan == slug && reservation.Node == id ? null : reservation.HeldSentence;
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-runs/{runId}/finish")]
    public static async Task<GateRunOutcome> FinishRun(string slug, string id, Guid runId, GateRunFinishRequest request, IMessageBus bus, CancellationToken ct)
    {
        var appended = await appendAsync(() => bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(slug, id, runId, request.ExitCode,
            request.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null, request.OutputTail,
            request.TimeoutSeconds is { } limit ? TimeSpan.FromSeconds(limit) : null), ct));
        return appended.Value is GateCommandResult result ? new GateRunRecorded(runId, result.Appended) : (ProblemDetails)appended.Value!;
    }

    /// <summary>An asserted result. 200 says whether it was recorded and whether it COUNTS: it decides
    /// the gate only where a person allowed asserted results on it.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-result")]
    public static async Task<GateResultOutcome> AssertResult(string slug, string id, GateResultRequest request, IMessageBus bus, CancellationToken ct)
    {
        var appended = await appendAsync(() => bus.InvokeAsync<GateCommandResult>(new AssertGateResult(slug, id, request.Passed, request.By ?? "", request.Note), ct));
        return appended.Value is GateCommandResult result ? new GateResultRecorded(result.Appended, result.Counts) : (ProblemDetails)appended.Value!;
    }

    /// <summary>A person allows this gate to be decided by an agent's asserted result. A person's; over MCP only the plan's live lead
    /// relays it (<c>allow_asserted_results</c>). <c>by</c> as <c>?by=</c> or a JSON body (gotcha 17).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/allow-asserted")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> AllowAsserted(string slug, string id, string? by, PersonWordRequest? body, IMessageBus bus, CancellationToken ct)
        => plan(await bus.InvokeAsync<PlanCommandResult>(new AllowGateAssertions(slug, id, PersonWord.Of(by, null, body).By!), ct));

    /// <summary>A person asks for a done gate to be verified again: a pass from before now stops counting.
    /// A person's; over MCP only the plan's live lead relays it (<c>reverify_gate</c>). <c>by</c> as <c>?by=</c> or a JSON
    /// body (gotcha 17: a body's <c>by</c> used to be dropped, and the re-verify recorded as the anonymous actor).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/reverify")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> Reverify(string slug, string id, string? by, PersonWordRequest? body, IMessageBus bus, CancellationToken ct)
        => plan(await bus.InvokeAsync<PlanCommandResult>(new RequestGateReverify(slug, id, PersonWord.Of(by, null, body).By!), ct));

    /// <summary>A person accepts a gate's stale pass as it stands: one on a dirty tree, or behind its release branch, which
    /// otherwise reads stale. Refused for a gate with no stale pass. A person's; over MCP only the plan's live lead relays it
    /// (<c>accept_stale_gate_pass</c>). <c>by</c> as <c>?by=</c> or a JSON body.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/accept-stale")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> AcceptStale(string slug, string id, string? by, PersonWordRequest? body, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var (commit, refusal) = await StalePasses.ForAsync(plans, observations, slug, id, ct);
        if (refusal is not null) return Refusals.BadRequest(refusal);
        return plan(await bus.InvokeAsync<PlanCommandResult>(new AcceptStaleGatePass(slug, id, PersonWord.Of(by, null, body).By!, Commit: commit), ct));
    }

    /// <summary>A person takes an acceptance of a stale pass back: the gate reads stale again.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/accept-stale")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> WithdrawStaleAcceptance(string slug, string id, string? by, PersonWordRequest? body, IMessageBus bus,
        CancellationToken ct)
        => plan(await bus.InvokeAsync<PlanCommandResult>(new AcceptStaleGatePass(slug, id, PersonWord.Of(by, null, body).By!, Accept: false), ct));

    /// <summary>A person takes back allowing asserted results on this gate.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/allow-asserted")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<ChangeOutcome> WithdrawAsserted(string slug, string id, string? by, IMessageBus bus, CancellationToken ct)
        => plan(await bus.InvokeAsync<PlanCommandResult>(new WithdrawGateAssertions(slug, id, PersonWord.Of(by)), ct));

    /// <summary>
    /// One append to the gate's stream. A lost race with another append (parallel steps of one gate finishing together) is retried
    /// by the gate handlers' own error policy (<see cref="StreamConflicts.Retry"/>), each attempt a whole new handler invocation that
    /// re-reads the stream; a conflict still standing after every attempt is a 409, which says what happened, never a 500.
    /// </summary>
    /// <returns>The handler's result, or the refusal: 404, 400, or that 409.</returns>
    private static async Task<GateAppend> appendAsync(Func<Task<GateCommandResult>> append)
    {
        try
        {
            var result = await append();
            if (result.NotFound) return Refusals.NotFound(result.Errors);
            if (!result.Succeeded) return Refusals.BadRequest(result.Errors);
            return result;
        }
        catch (Exception e) when (StreamConflicts.IsConflict(e))
        {
            return Refusals.Conflict($"the gate's evidence stream kept moving under this append ({StreamConflicts.Attempts} attempts): try again");
        }
    }

    private static ChangeOutcome plan(PlanCommandResult result)
    {
        if (result.NotFound) return Refusals.NotFound(result.Errors);
        if (!result.Succeeded) return Refusals.BadRequest(result.Errors);
        return new ChangedView(result.EventsAppended > 0);
    }
}

/// <summary>A gate append's answer: the handler's result, or the refusal to write instead.</summary>
internal union GateAppend(GateCommandResult, ProblemDetails);
