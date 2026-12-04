using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bobcat.Ui.Hosting;

namespace CritterStack.Hosting;

/// <summary>What already listens on an address critterstack was about to bind, in words a person can act on.</summary>
/// <param name="Url">The address.</param>
/// <param name="What">Who answers there: another critterstack, <c>bobcat ui</c>, or something else.</param>
/// <param name="ProcessId">The listening process, when this machine could say (critterstack#31); null otherwise.</param>
/// <param name="BobcatUi">It is a <c>bobcat ui</c>, whose every page and route critterstack serves too.</param>
public sealed record AddressHolder(string Url, string What, int? ProcessId = null, bool BobcatUi = false);

/// <summary>
/// critterstack's default address, 5525, is also <c>bobcat ui</c>'s, and every Bobcat publisher sends to it. A server
/// start that finds it taken says what holds it and stops, rather than fail on the bind with a socket error or, worse,
/// start somewhere publishers never look. It never stops what it found.
/// </summary>
/// <remarks>
/// Asked only when the server binds its default (no <c>ASPNETCORE_URLS</c>) and only for a start that serves
/// (<see cref="StartServes"/>): <c>codegen</c>, <c>describe</c> and <c>db-compact</c> bind nothing. A <c>bobcat ui</c> started
/// AFTER critterstack stands aside on its own (Bobcat.Ui's <see cref="ConsoleProbe"/>: critterstack answers its
/// <c>/api/ping</c> as a console).
/// </remarks>
public static class DefaultAddress
{
    /// <summary>How long one loopback connection attempt may take before the port counts as free.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>Whether this start runs the server and binds an address: no arguments, <c>run</c>, or a leading option.</summary>
    public static bool StartServes(string[] args)
        => args is [] or ["run", ..] || (args.Length > 0 && args[0].StartsWith('-'));

    /// <summary>
    /// Whether the built host serves with Kestrel, so binding its address is real. An in-process test server (Alba's
    /// TestServer) binds nothing and must never be stopped by, or probe, whatever this machine runs on 5525.
    /// </summary>
    public static bool BindsSockets(IServiceProvider services)
        => services.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>()?.GetType().Namespace?
            .StartsWith("Microsoft.AspNetCore.Server.Kestrel", StringComparison.Ordinal) == true;

    /// <summary>What holds <paramref name="url"/>, or null when nothing listens there. Never throws.</summary>
    public static async Task<AddressHolder?> HolderAsync(string url, CancellationToken cancellation = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address)) return null;
        if (!await anythingListens(address, cancellation)) return null;

        var critterstack = await critterstackVersion(address, cancellation);
        var console = critterstack is null ? await ConsoleProbe.Find(url, cancellation) : null;
        var pid = await ListeningProcess.FindAsync(address.Port, cancellation);
        return new AddressHolder(url, Describe(critterstack, console, pid), pid, BobcatUi: console is not null);
    }

    /// <summary>
    /// Who answers: <paramref name="critterstack"/> is the version another critterstack's <c>/api/about</c> gave, and
    /// <paramref name="console"/> what a <c>/api/ping</c> said when no critterstack answered.
    /// </summary>
    public static string Describe(string? critterstack, ListeningConsole? console, int? pid = null)
    {
        var process = pid is { } id ? $" (process {id})" : "";
        if (critterstack is not null) return $"another critterstack server ({critterstack}){process}";
        if (console is not null)
            return (console.Version.Length > 0 ? $"`{console.Tool} ui` {console.Version}" : $"`{console.Tool} ui`") + process;
        return $"a process that is neither critterstack nor `bobcat ui`{process}";
    }

    /// <summary>What the start says before it stops.</summary>
    public static string Refusal(AddressHolder holder) => Refusal(holder, OperatingSystem.IsWindows());

    /// <summary>What the start says before it stops, with the stop command for Windows or for everything else.</summary>
    public static string Refusal(AddressHolder holder, bool windows)
    {
        var refusal = $"{holder.Url} is taken: {holder.What} is listening there. critterstack serves its pages, its API and the run console " +
                      $"on {holder.Url}, the address every Bobcat publisher sends to, so it did not start. Nothing was stopped.";

        // critterstack#31: a `bobcat ui` left up for weeks took lsof to find, and nothing said stopping it was safe.
        if (holder.BobcatUi)
        {
            refusal += " critterstack serves everything `bobcat ui` does (the run board, the Event Model canvas and the ingest route runs " +
                       "post to), so stopping it loses nothing: " +
                       (holder.ProcessId is { } pid ? $"{StopCommand(pid, windows)}, or " : "") +
                       "Ctrl+C in the terminal it runs in. Then start critterstack again.";
        }
        else
        {
            refusal += " Stop what holds the address" + (holder.ProcessId is { } pid ? $" ({StopCommand(pid, windows)})" : "") +
                       " and start critterstack again.";
        }

        return refusal + " Or start critterstack elsewhere with ASPNETCORE_URLS (runs then reach it only where BOBCAT_MONITOR_URL names it).";
    }

    /// <summary>The command that stops a process by its id.</summary>
    public static string StopCommand(int pid, bool windows) => windows ? $"`Stop-Process -Id {pid}`" : $"`kill {pid}`";

    private static async Task<string?> critterstackVersion(Uri address, CancellationToken cancellation)
    {
        try
        {
            using var client = new HttpClient { BaseAddress = address, Timeout = ConsoleProbe.PingTimeout };
            using var response = await client.GetAsync("/api/about", cancellation);
            if (!response.IsSuccessStatusCode) return null;

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                ? version.GetString()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<bool> anythingListens(Uri address, CancellationToken cancellation)
    {
        IPAddress[] candidates;
        try
        {
            candidates = IPAddress.TryParse(address.Host.Trim('[', ']'), out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(address.Host, cancellation);
        }
        catch (SocketException)
        {
            return false;
        }

        var attempts = candidates.Select(candidate => connects(candidate, address.Port, cancellation)).ToArray();
        return (await Task.WhenAll(attempts)).Any(connected => connected);
    }

    private static async Task<bool> connects(IPAddress candidate, int port, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(ConnectTimeout);

        try
        {
            using var socket = new Socket(candidate.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(candidate, port), deadline.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
