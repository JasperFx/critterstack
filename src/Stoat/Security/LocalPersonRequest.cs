using System.Net;
using Microsoft.AspNetCore.Http;

namespace Stoat.Security;

/// <summary>
/// Is this request a person on THIS machine using Stoat's own page (stoat#245)? Asked by the routes that start a process here, a plan
/// runner whose agents carry a permission posture like <c>--dangerously-skip-permissions</c>. 5526 is an unauthenticated port on
/// localhost, so any web page open in the person's browser can POST to it; these checks are what keep such a page from starting one.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>This machine only</b> (<see cref="LocalRequestGuard.IsLocal"/>): a runner launches here, so a request from another machine, or
/// through a proxy, is refused.</item>
/// <item><b>A loopback host name</b>: a DNS-rebinding page (<c>evil.example</c> answering 127.0.0.1) reaches 5526 from loopback with its
/// own name in <c>Host</c> and <c>Origin</c>, so those agree. Only <c>localhost</c>, <c>*.localhost</c> and loopback addresses are Stoat.</item>
/// <item><b>The page's own header</b> (<see cref="Header"/>): a browser sends a custom header cross-origin only after a CORS preflight,
/// and Stoat answers no preflight (it configures no CORS), so a form post or a simple fetch from another site never carries it.</item>
/// <item><b>Its own origin</b>: when the browser says where the request came from, it must be this server.</item>
/// </list>
/// </remarks>
public static class LocalPersonRequest
{
    /// <summary>The header Stoat's own page sends on a request that starts a process here.</summary>
    public const string Header = "X-Stoat-Person";

    /// <summary>Why this request may not start a process on this machine, or null when it may.</summary>
    public static string? Refusal(HttpContext context)
    {
        if (!LocalRequestGuard.IsLocal(context))
            return "a runner starts on this machine, so a request from another machine (or through a proxy) is refused";

        var host = context.Request.Host.Host;
        if (!IsLoopbackName(host))
            return $"this request names host '{host}', which is not this machine's loopback: refused";

        if (string.IsNullOrWhiteSpace(context.Request.Headers[Header].FirstOrDefault()))
            return $"this request lacks the {Header} header Stoat's own page sends: refused, since any web page in a browser can post to this port";

        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (origin is not null)
        {
            var own = $"{context.Request.Scheme}://{context.Request.Host.Value}";
            if (!string.Equals(origin.TrimEnd('/'), own, StringComparison.OrdinalIgnoreCase))
                return $"this request comes from {origin}, not from Stoat's own page at {own}: refused";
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
