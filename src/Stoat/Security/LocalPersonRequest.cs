using System.Net;
using Microsoft.AspNetCore.Http;

namespace Stoat.Security;

/// <summary>
/// Is this request a person on THIS machine using critterstack's own page? What a route that starts a process here, or does anything else only a
/// person at this machine should, asks first. 5526 is an unauthenticated port on localhost, so any web page open in the person's browser
/// can POST to it; these checks are what keep such a page from passing for the person.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>This machine only</b> (<see cref="LocalRequestGuard.IsLocal"/>): a request from another machine, or through a proxy, is
/// refused, whatever the server is told to serve.</item>
/// <item><b>A loopback host name</b>: a DNS-rebinding page (<c>evil.example</c> answering 127.0.0.1) reaches 5526 from loopback with its
/// own name in <c>Host</c> and <c>Origin</c>, so those agree. Only <c>localhost</c>, <c>*.localhost</c> and loopback addresses are critterstack.</item>
/// <item><b>The page's own header</b> (<see cref="Header"/>, or <see cref="EarlierHeader"/> from a page an earlier Stoat served): a
/// browser sends a custom header cross-origin only after a CORS preflight, and critterstack answers no preflight (it configures no CORS),
/// so a form post or a simple fetch from another site never carries either.</item>
/// <item><b>Its own origin</b>: when the browser says where the request came from, it must be this server.</item>
/// </list>
/// No route asks today: nothing the server exposes starts a process. The rule and its tests stay for the first one that does.
/// </remarks>
public static class LocalPersonRequest
{
    /// <summary>The header critterstack's own page sends on a request only a person at this machine may make.</summary>
    public const string Header = "X-CritterStack-Person";

    /// <summary>The same header by the name an earlier Stoat's page sent, still accepted: the rule is the same for both.</summary>
    public const string EarlierHeader = "X-Stoat-Person";

    /// <summary>Why this request is not a person on this machine using critterstack's own page, or null when it is.</summary>
    public static string? Refusal(HttpContext context)
    {
        if (!LocalRequestGuard.IsLocal(context))
            return "this is for a person at this machine, so a request from another machine (or through a proxy) is refused";

        var host = context.Request.Host.Host;
        if (!IsLoopbackName(host))
            return $"this request names host '{host}', which is not this machine's loopback: refused";

        if (string.IsNullOrWhiteSpace(context.Request.Headers[Header].FirstOrDefault())
            && string.IsNullOrWhiteSpace(context.Request.Headers[EarlierHeader].FirstOrDefault()))
            return $"this request lacks the {Header} header critterstack's own page sends: refused, since any web page in a browser can post to this port";

        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (origin is not null)
        {
            var own = $"{context.Request.Scheme}://{context.Request.Host.Value}";
            if (!string.Equals(origin.TrimEnd('/'), own, StringComparison.OrdinalIgnoreCase))
                return $"this request comes from {origin}, not from critterstack's own page at {own}: refused";
        }

        return null;
    }

    /// <summary><c>localhost</c>, a <c>*.localhost</c> name, or a loopback address.</summary>
    public static bool IsLoopbackName(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>The 403 a refused request gets.</summary>
    public static IResult Refused(string reason) => Results.Json(new { errors = new[] { reason } }, statusCode: StatusCodes.Status403Forbidden);
}
