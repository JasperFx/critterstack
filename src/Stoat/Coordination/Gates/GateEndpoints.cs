using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination.Gates;

/// <summary>What <c>critterstack gate exec</c> posts when it starts a command. <c>RunId</c> is the
/// caller's, so a retried POST is recognised as the same run.</summary>
/// <c>Wait</c> (stoat#191): hold the start while another node holds a machine resource this node uses, answering <c>wait</c> with who holds it.
public record GateRunStartRequest(Guid RunId, string? Step, string Command, string? Commit, bool Dirty, string? Host,
    int? Pid = null, DateTimeOffset? ProcessStartedAt = null, bool? Wait = null);

/// <summary>What <c>critterstack gate exec</c> posts when the command exits: its exit code, how long it ran, and
/// the last lines it printed (stoat#121), which say why a failure failed and decide nothing. <c>TimeoutSeconds</c>
/// is the limit the command was killed at (stoat#154), absent when it exited on its own.</summary>
public record GateRunFinishRequest(int ExitCode, double? DurationSeconds = null, string? OutputTail = null, double? TimeoutSeconds = null);

/// <summary>An agent's own word on a gate.</summary>
public record GateResultRequest(bool Passed, string? By, string? Note);

/// <summary>
/// A test-run gate's own evidence over REST (stoat#98), every route under
/// <c>/api/plans</c>. The run routes are what <c>critterstack gate exec</c> calls; the result route is the
/// twin of the <c>report_gate_result</c> MCP tool; the allow and re-verify routes are a person's, relayed over MCP only by the
/// plan's live lead (stoat#244).
/// </summary>
public static class GateEndpoints
{
    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-runs")]
    public static async Task<IResult> StartRun(string slug, string id, GateRunStartRequest request, IMessageBus bus,
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        GateCommandResult? appended = null;
        var started = await appendAsync(() => bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted(slug, id, request.RunId, request.Step, request.Command, request.Commit, request.Dirty, request.Host,
                request.Pid, request.ProcessStartedAt, request.Wait == true), ct), result => new { runId = request.RunId, recorded = (appended = result).Appended }, ct);

        // Held for a machine resource (stoat#191): nothing recorded, and `gate exec` asks again until it has room.
        if (appended is { Succeeded: true, WaitFor: { } waitFor }) return Results.Ok(new { runId = request.RunId, recorded = false, wait = waitFor });

        // A gate run is never refused, even while an exclusive node keeps the machine (stoat#221): `gate exec` never fails the command. It is told,
        // after the append, so the start is on record whatever the reservation read finds.
        if (appended is not { Succeeded: true } || await reservedFor(slug, id, plans, observations, ct) is not { } reserved) return started;
        return Results.Ok(new { runId = request.RunId, recorded = appended.Appended, reserved });
    }

    /// <summary>What a gate run starting on this node should hear about an exclusive node's reservation (stoat#221), or null.</summary>
    private static async Task<string?> reservedFor(string slug, string id, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        if (!Claims.MachineReservation.Any(registry.All().Where(x => x.IsValid))) return null;

        var reservation = PlanStatus.ForAll(registry, await observations.LoadAsync(ct)).Values.FirstOrDefault()?.Reservation;
        return reservation is null || reservation.Plan == slug && reservation.Node == id ? null : reservation.HeldSentence;
    }

    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-runs/{runId}/finish")]
    public static async Task<IResult> FinishRun(string slug, string id, Guid runId, GateRunFinishRequest request, IMessageBus bus, CancellationToken ct)
    {
        return await appendAsync(() => bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(slug, id, runId, request.ExitCode,
            request.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null, request.OutputTail,
            request.TimeoutSeconds is { } limit ? TimeSpan.FromSeconds(limit) : null), ct), result => new { runId, recorded = result.Appended }, ct);
    }

    /// <summary>An asserted result. 200 says whether it was recorded and whether it COUNTS: it decides
    /// the gate only where a person allowed asserted results on it.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/gate-result")]
    public static async Task<IResult> AssertResult(string slug, string id, GateResultRequest request, IMessageBus bus, CancellationToken ct)
    {
        return await appendAsync(() => bus.InvokeAsync<GateCommandResult>(new AssertGateResult(slug, id, request.Passed, request.By ?? "", request.Note), ct),
            result => new { recorded = result.Appended, counts = result.Counts }, ct);
    }

    /// <summary>A person allows this gate to be decided by an agent's asserted result. A person's; over MCP only the plan's live lead
    /// relays it (stoat#244, <c>allow_asserted_results</c>). <c>by</c> as <c>?by=</c> or a JSON body (gotcha 17).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/allow-asserted")]
    public static async Task<IResult> AllowAsserted(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var said = await PersonWord.ReadAsync(request);
        return plan(await bus.InvokeAsync<PlanCommandResult>(new AllowGateAssertions(slug, id, said.By!), request.HttpContext.RequestAborted));
    }

    /// <summary>A person asks for a done gate to be verified again (stoat#124): a pass from before now stops counting.
    /// A person's; over MCP only the plan's live lead relays it (stoat#244, <c>reverify_gate</c>). <c>by</c> as <c>?by=</c> or a JSON
    /// body (gotcha 17: a body's <c>by</c> used to be dropped, and the re-verify recorded as <c>stoat-ui</c>).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/reverify")]
    public static async Task<IResult> Reverify(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var said = await PersonWord.ReadAsync(request);
        return plan(await bus.InvokeAsync<PlanCommandResult>(new RequestGateReverify(slug, id, said.By!), request.HttpContext.RequestAborted));
    }

    /// <summary>A person accepts a gate's stale pass as it stands (stoat#256): one on a dirty tree, or behind its release branch, which
    /// otherwise reads stale. Refused for a gate with no stale pass. A person's; over MCP only the plan's live lead relays it
    /// (<c>accept_stale_gate_pass</c>). <c>by</c> as <c>?by=</c> or a JSON body.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/accept-stale")]
    public static async Task<IResult> AcceptStale(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus,
        [NotBody] IPlanReader plans, [NotBody] IObservationReader observations)
    {
        var said = await PersonWord.ReadAsync(request);
        var ct = request.HttpContext.RequestAborted;
        var (commit, refusal) = await StalePasses.ForAsync(plans, observations, slug, id, ct);
        if (refusal is not null) return Results.BadRequest(new { errors = new[] { refusal } });
        return plan(await bus.InvokeAsync<PlanCommandResult>(new AcceptStaleGatePass(slug, id, said.By!, Commit: commit), ct));
    }

    /// <summary>A person takes an acceptance of a stale pass back (stoat#256): the gate reads stale again.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/accept-stale")]
    public static async Task<IResult> WithdrawStaleAcceptance(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var said = await PersonWord.ReadAsync(request);
        return plan(await bus.InvokeAsync<PlanCommandResult>(new AcceptStaleGatePass(slug, id, said.By!, Accept: false), request.HttpContext.RequestAborted));
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}/allow-asserted")]
    public static async Task<IResult> WithdrawAsserted(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return plan(await bus.InvokeAsync<PlanCommandResult>(
            new WithdrawGateAssertions(slug, id, request.Query["by"].FirstOrDefault() ?? "critterstack-ui"), request.HttpContext.RequestAborted));
    }

    /// <summary>
    /// One append to the gate's stream, retried when it lost a race with another (stoat#155: parallel steps of one gate
    /// finishing together). A conflict still standing after every attempt is a 409, which says what happened, never a 500.
    /// </summary>
    private static async Task<IResult> appendAsync(Func<Task<GateCommandResult>> append, Func<GateCommandResult, object> ok, CancellationToken ct)
    {
        try
        {
            var result = await GateAppendRetry.RunAsync(append, ct);
            return respond(result, ok(result));
        }
        catch (Exception e) when (GateAppendRetry.IsConflict(e))
        {
            return Results.Conflict(new
            {
                errors = new[] { $"the gate's evidence stream kept moving under this append ({GateAppendRetry.MaxAttempts} attempts): try again" }
            });
        }
    }

    private static IResult respond(GateCommandResult result, object ok)
    {
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });
        return Results.Ok(ok);
    }

    private static IResult plan(PlanCommandResult result)
    {
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });
        return Results.Ok(new { changed = result.EventsAppended > 0 });
    }
}
