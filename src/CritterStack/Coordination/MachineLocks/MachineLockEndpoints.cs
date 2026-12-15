using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Wolverine.Http;

namespace CritterStack.Coordination.MachineLocks;

// REST bodies (critterstack#94). `holder` is who is speaking: an agent or session id.

/// <param name="WaiterLeaseSeconds">With <c>wait</c>: how long the place in the queue lasts after this ask (15 to 300 seconds; left out,
/// 300). A caller that asks every few seconds, as <c>critterstack lock acquire</c> does, takes a short one, so a caller that dies while
/// it waits stops holding up the queue within seconds (critterstack#96).</param>
public record AcquireMachineLockRequest(string? Holder, string? Reason = null, IReadOnlyList<string>? ReservedFor = null, double? LeaseMinutes = null,
    bool? Wait = null, double? WaiterLeaseSeconds = null);

public record ReleaseMachineLockRequest(string? Holder);

public record RenewMachineLockRequest(string? Holder, double? LeaseMinutes = null);

/// <summary>An accepted command: what it came to, whether anything was recorded, the caller's place in the queue, and the lock.</summary>
public record MachineLockAnswer(
    string Outcome,
    bool Recorded,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Position,
    string Said,
    MachineLockView MachineLock);

/// <summary>409: the lock is held by someone else (and the caller did not ask to wait), or a release or renewal by someone who is not
/// its holder.</summary>
[Microsoft.AspNetCore.Mvc.ProducesResponseType(StatusCodes.Status409Conflict)]
public record MachineLockConflict(IReadOnlyList<string> Errors, string Outcome, MachineLockView MachineLock);

/// <summary>Whether heavy work may run now for the asker, and if not, why.</summary>
public record MachineLockAllowed(
    bool Allowed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BlockedBy,
    MachineLockView MachineLock);

/// <summary>200 with what the command came to, 409 when it is held by someone else or the caller is not its holder, 400 refused.</summary>
public union MachineLockOutcome(MachineLockAnswer, MachineLockConflict, BadRequestErrors);

/// <summary>
/// The machine lock over REST (critterstack#94): what <c>critterstack lock</c> calls, and the twins of the MCP tools. An acquire that
/// asks to wait is given a place in the queue and answered at once (<c>queued</c>); it does not park here, and the caller asks again
/// to keep its place.
/// </summary>
public static class MachineLockEndpoints
{
    [WolverineGet("/api/machine-lock")]
    public static Task<MachineLockView> Status(MachineLockService locks, CancellationToken ct) => locks.StatusAsync(ct);

    /// <summary>May heavy work run now for <c>?repository=</c>, <c>?tag=</c>, <c>?session=</c> (its declared repository) or
    /// <c>?holder=</c>? What <c>critterstack lock wait</c> polls.</summary>
    [WolverineGet("/api/machine-lock/allowed")]
    public static async Task<MachineLockAllowed> Allowed(HttpRequest request, MachineLockService locks, IDocumentSessionFactory store, CancellationToken ct)
    {
        string? query(string name) => request.Query[name].FirstOrDefault() is { Length: > 0 } value ? value : null;
        var ask = await MachineLockTools.AskFor(store, query("repository"), query("tag"), query("session"), query("holder"), ct);
        var blocked = await locks.BlocksAsync(ask, ct);
        return new MachineLockAllowed(blocked is null, blocked, await locks.StatusAsync(ct));
    }

    [WolverinePost("/api/machine-lock/acquire")]
    public static async Task<MachineLockOutcome> Acquire(AcquireMachineLockRequest request, MachineLockService locks, CancellationToken ct)
        => relay(await locks.AcquireAsync(new AcquireMachineLock(request.Holder ?? "", request.Reason, request.ReservedFor, Lease(request.LeaseMinutes),
            request.Wait == true, WaiterLease: request.WaiterLeaseSeconds is > 0 ? TimeSpan.FromSeconds(request.WaiterLeaseSeconds.Value) : null), ct), locks);

    [WolverinePost("/api/machine-lock/release")]
    public static async Task<MachineLockOutcome> Release(ReleaseMachineLockRequest request, MachineLockService locks, CancellationToken ct)
        => relay(await locks.ReleaseAsync(new ReleaseMachineLock(request.Holder ?? ""), ct), locks);

    [WolverinePost("/api/machine-lock/renew")]
    public static async Task<MachineLockOutcome> Renew(RenewMachineLockRequest request, MachineLockService locks, CancellationToken ct)
        => relay(await locks.RenewAsync(new RenewMachineLock([request.Holder ?? ""],
            request.LeaseMinutes is > 0 ? TimeSpan.FromMinutes(request.LeaseMinutes.Value) : null), ct), locks);

    /// <summary>A lease in minutes as the tools and routes take it: left out or not positive, the default.</summary>
    public static TimeSpan? Lease(double? minutes) => minutes is { } m && m > 0 ? TimeSpan.FromMinutes(m) : null;

    /// <summary>One sentence for what a command came to, said the same way by the tools, the routes and the command line.</summary>
    public static string Why(MachineLockResult result, MachineLockView view) => result.Outcome switch
    {
        MachineLockOutcomes.Acquired => $"you hold the machine lock: {view.Sentence}",
        MachineLockOutcomes.Queued => $"queued at place {result.Position}: the machine is {view.Sentence}",
        MachineLockOutcomes.Held => view.State == MachineLockView.Free
            ? $"the lock is free, but {view.Waiters.Count} waiting {(view.Waiters.Count == 1 ? "caller is" : "callers are")} ahead of you: ask with wait to queue"
            : $"the machine is {view.Sentence}: ask with wait to queue",
        MachineLockOutcomes.NotHolder => $"you do not hold the machine lock: it is {view.Sentence}",
        MachineLockOutcomes.Released => "released",
        MachineLockOutcomes.LeftQueue => "you left the queue",
        MachineLockOutcomes.Renewed => $"renewed: {view.Sentence}",
        MachineLockOutcomes.Expired => "a lease that ran out was recorded as expired",
        _ => $"nothing to do: the machine lock is {view.Sentence}"
    };

    private static MachineLockOutcome relay(MachineLockResult result, MachineLockService locks)
    {
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);

        var view = MachineLockView.For(result.Lock, result.External ?? locks.Mirror.ExternalHolder(result.Lock), DateTimeOffset.UtcNow, locks.Mirror.FilePath);
        var why = Why(result, view);
        if (result.Refused) return new MachineLockConflict([why], result.Outcome, view);
        return new MachineLockAnswer(result.Outcome, result.Appended, result.Position, why, view);
    }
}
