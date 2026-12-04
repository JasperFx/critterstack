using Microsoft.AspNetCore.Http;

namespace CritterStack.Security;

/// <summary>
/// critterstack's ports have no authentication, so where a request comes from is the only thing the server knows about its
/// caller. By default it serves this machine only: it listens on loopback (<see cref="ListenAddresses"/>), and this
/// guard refuses every request that is not local, on every route, before anything else runs.
/// </summary>
/// <remarks>
/// <para>
/// <b>Serving other machines takes two deliberate steps</b>: an address they can reach (<c>ASPNETCORE_URLS</c>, or a
/// reverse proxy on this machine), and <see cref="AllowRemoteKey"/> set to true. The first alone changes nothing a
/// remote caller can do: every request of theirs is still refused here.
/// </para>
/// <para>
/// <b>A web page in a browser on this machine is on loopback too</b> (critterstack#45), so two more checks run on every route,
/// <c>/api/mcp</c> and the SignalR hub included: a request whose <c>Origin</c> is not this server's own (<c>{scheme}://{host}</c>) is
/// refused, whatever its content type (a browser's "simple" POST needs no preflight), and while the server serves its own machine
/// only, a <c>Host</c> that is not a loopback name is refused, against DNS rebinding. A request with no <c>Origin</c> (an MCP client,
/// <c>curl</c>, the command line, <c>gate exec</c>) is unaffected.
/// </para>
/// <para>
/// Opting in never reaches the routes that start a process on this machine. Those pass
/// <see cref="LocalPersonRequest"/>, which asks <see cref="IsLocal"/> for itself and adds the browser checks.
/// </para>
/// </remarks>
public static class LocalRequestGuard
{
    /// <summary>The setting that lets requests from other machines in: <c>CritterStack__AllowRemoteRequests</c> in the environment. Off by default.</summary>
    public const string AllowRemoteKey = "CritterStack:AllowRemoteRequests";

    /// <summary>The same setting by its critterstack name, which messages give (<c>CritterStack__AllowRemoteRequests</c>);
    /// either name works, and this one wins.</summary>
    public const string AllowRemoteSetting = "CritterStack:AllowRemoteRequests";

    /// <summary>Is this caller this machine: a loopback address (or none, in process) with no forwarding header? A
    /// reverse proxy on the box forwards for someone else, so its requests are not local.</summary>
    public static bool IsLocal(HttpContext context)
    {
        if (context.Request.Headers.ContainsKey("X-Forwarded-For") || context.Request.Headers.ContainsKey("Forwarded")) return false;

        var address = context.Connection.RemoteIpAddress;
        if (address is null) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return System.Net.IPAddress.IsLoopback(address);
    }

    /// <summary>Whether this server was told to serve other machines.</summary>
    public static bool AllowsRemote(IConfiguration configuration) => configuration.GetValue(AllowRemoteKey, false);

    /// <summary>Why this request is not served, or null when it is.</summary>
    public static string? Refusal(HttpContext context, bool allowRemote)
    {
        if (!allowRemote && !IsLocal(context))
            return $"this server has no authentication and serves its own machine only, so a request from another machine (or through a proxy) is refused: set {AllowRemoteSetting} to true where the server starts to serve other machines";

        // DNS rebinding: a page at evil.example answering 127.0.0.1 reaches this port from loopback under its own name.
        var host = context.Request.Host.Host;
        if (!allowRemote && !string.IsNullOrEmpty(host) && !LocalPersonRequest.IsLoopbackName(host))
            return $"this request names host '{host}', which is not this machine's loopback: refused, since a page can rename itself to reach this port";

        // A page on another origin, open in a browser on this machine: a "simple" POST needs no preflight, so no route trusts it.
        if (ForeignOrigin(context) is { } origin)
            return $"this request comes from {origin}, not from critterstack's own page at {OwnOrigin(context)}: refused, since any web page in a browser can send to this port";

        return null;
    }

    /// <summary>This server as a browser names it: <c>{scheme}://{host}</c>.</summary>
    public static string OwnOrigin(HttpContext context) => $"{context.Request.Scheme}://{context.Request.Host.Value}";

    /// <summary>The request's <c>Origin</c> when it is present and not this server's own, else null.</summary>
    public static string? ForeignOrigin(HttpContext context)
    {
        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (origin is null) return null;
        return string.Equals(origin.Trim().TrimEnd('/'), OwnOrigin(context), StringComparison.OrdinalIgnoreCase) ? null : origin;
    }

    /// <summary>Refuse every request that is not local, unless the server opted in. First in the pipeline, so it covers the
    /// API, the MCP endpoint, the SignalR hub and the page alike.</summary>
    public static WebApplication UseLocalRequestGuard(this WebApplication app)
    {
        var allowRemote = AllowsRemote(app.Configuration);

        app.Use(async (context, next) =>
        {
            if (Refusal(context, allowRemote) is { } refused)
            {
                await LocalPersonRequest.Refused(refused).ExecuteAsync(context);
                return;
            }

            await next(context);
        });

        return app;
    }
}
