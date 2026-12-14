using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Sessions;

// REST bodies. `agent` is who is speaking; the session id is the route, the same first-class key
// GET /api/agents/{sessionId} reads.

public record DeclareAgentRequest(
    string Agent,
    string Host,
    string? Cwd = null,
    string? Repository = null,
    string? Branch = null,
    string? Intent = null,
    string? Activity = null,
    double? LeaseMinutes = null);

public record ReportActivityRequest(string Agent, string? Activity = null, double? LeaseMinutes = null);

public record DepartAgentRequest(string Agent, string? Reason = null);

/// <summary>An accepted declaration command: whether it was news, and the declaration as it stands.</summary>
public record DeclarationResponse(bool Recorded, DeclarationView Declaration);

/// <summary>409: another agent holds the session's declaration until <c>HeldUntil</c>.</summary>
[Microsoft.AspNetCore.Mvc.ProducesResponseType(Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict)]
public record DeclarationConflict(IReadOnlyList<string> Errors, string HeldBy, DateTimeOffset HeldUntil);

/// <summary>
/// REST twins of the declaration tools — the half of this that matters most, because an
/// agent on another box, or one with no MCP client, can always reach HTTP.
/// </summary>
public static class AgentDeclarationEndpoints
{
    /// <summary>200 with the declaration, 409 naming the holder, 400 for a command that could not be read.</summary>
    public union Outcome(DeclarationResponse, DeclarationConflict, BadRequestErrors);

    [WolverinePost("/api/agents/{sessionId}/declare")]
    public static async Task<Outcome> Declare(
        string sessionId, DeclareAgentRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<DeclarationResult>(new DeclareAgent(
            sessionId, request.Agent, request.Host, request.Cwd, request.Repository, request.Branch,
            request.Intent, request.Activity, lease(request.LeaseMinutes)), ct);
        return relay(result);
    }

    [WolverinePost("/api/agents/{sessionId}/activity")]
    public static async Task<Outcome> Activity(
        string sessionId, ReportActivityRequest request, IMessageBus bus, MachineLocks.MachineLockService locks, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<DeclarationResult>(
            new ReportAgentActivity(sessionId, request.Agent, request.Activity, lease(request.LeaseMinutes)), ct);
        // The holder's activity renews its machine lock too (critterstack#94).
        if (result.Succeeded) await locks.RenewForActivityAsync(sessionId, request.Agent, ct);
        return relay(result);
    }

    [WolverinePost("/api/agents/{sessionId}/depart")]
    public static async Task<Outcome> Depart(
        string sessionId, DepartAgentRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<DeclarationResult>(new DepartAgent(sessionId, request.Agent, request.Reason), ct);
        return relay(result);
    }

    internal static TimeSpan lease(double? minutes)
        => minutes is { } m && m > 0 ? TimeSpan.FromMinutes(m) : AgentDeclaration.DefaultLease;

    /// <summary>200 with the declaration; 409 naming the holder when another agent has the session;
    /// 400 for a command that could not be read.</summary>
    private static Outcome relay(DeclarationResult result)
    {
        if (result.Conflict is { } holder)
        {
            return new DeclarationConflict(
                [$"session '{holder.SessionId}' is declared by '{holder.Agent}' until {holder.ExpiresAt:O}"], holder.Agent, holder.ExpiresAt);
        }

        if (!result.Succeeded) return new BadRequestErrors(result.Errors);

        return new DeclarationResponse(result.Appended, AgentDeclarationViews.View(result.Declaration!, DateTimeOffset.UtcNow));
    }

}

/// <summary>The one spelling of a declaration as it leaves the host, shared by the roster, REST and MCP.</summary>
public static class AgentDeclarationViews
{
    public static DeclarationView View(AgentDeclaration x, DateTimeOffset now)
        => new(x.Agent, x.Host, x.Repository, x.Intent, x.Activity, x.DeclaredAt, x.LastReportedAt, x.ExpiresAt,
            x.IsLiveAt(now));
}
