using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Stoat.Console.Hosting;
using Stoat.Hosting;

namespace Stoat.Security;

/// <summary>
/// Where the host listens. With nothing configured that is loopback only, so no other machine can reach a server
/// that has no authentication. A wider address is always something a person configured.
/// </summary>
public static class ListenAddresses
{
    /// <summary>
    /// What the host binds when <c>ASPNETCORE_URLS</c> is not set: coordination and the run receiver, both on
    /// <c>localhost</c>. The receiver moves with <c>Stoat:RunReceiverUrl</c> or <c>STOAT_RUN_RECEIVER_URL</c>.
    /// </summary>
    public static string[] Defaults(IConfiguration configuration, Func<string, string?> environment)
        => [StoatHostUrls.Coordination, RunReceiver.Resolve(configuration, environment)];

    /// <summary>Does this address accept connections from this machine only? <c>localhost</c>, a <c>*.localhost</c> name or a
    /// loopback address does; a wildcard (<c>*</c>, <c>+</c>, <c>0.0.0.0</c>, <c>[::]</c>), another address or a host name does not.</summary>
    public static bool IsLoopback(string address)
    {
        try
        {
            var parsed = BindingAddress.Parse(address);
            return !parsed.IsUnixPipe && !parsed.IsNamedPipe && LocalPersonRequest.IsLoopbackName(parsed.Host);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// What to say at startup about who can reach this server, or null for the default: loopback only, serving this
    /// machine only.
    /// </summary>
    public static string? Notice(IReadOnlyCollection<string> addresses, bool allowRemote)
    {
        var reachable = addresses.Where(x => !IsLoopback(x)).ToList();

        if (reachable.Count > 0 && !allowRemote)
            return $"Listening on {string.Join(", ", reachable)}, which other machines can reach, but their requests are refused: this server has no authentication and serves its own machine only. Set {LocalRequestGuard.AllowRemoteKey} to true to serve them.";

        if (reachable.Count > 0)
            return $"Serving other machines on {string.Join(", ", reachable)} with NO authentication ({LocalRequestGuard.AllowRemoteKey} is on): anyone who can reach that address can read and change every plan, claim and memory. Starting a runner stays this machine's own.";

        return allowRemote
            ? $"{LocalRequestGuard.AllowRemoteKey} is on: requests a proxy on this machine forwards for other machines are served, with NO authentication."
            : null;
    }

    /// <summary>Say <see cref="Notice"/> once the server knows what it bound.</summary>
    public static WebApplication SayWhoCanReachIt(this WebApplication app)
    {
        var allowRemote = LocalRequestGuard.AllowsRemote(app.Configuration);

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var bound = app.Services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
            if (Notice([.. bound], allowRemote) is { } notice) app.Logger.LogWarning("{Notice}", notice);
        });

        return app;
    }
}
