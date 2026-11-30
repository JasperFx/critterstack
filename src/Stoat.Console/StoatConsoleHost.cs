using Stoat.Console;
using Stoat.Console.Hosting;
using JasperFx;
using Wolverine;
using Wolverine.Http;
using Wolverine.SignalR;

/// <summary>
/// Entry point for the standalone console. A NAMED class with an explicit Main, deliberately not
/// top-level statements.
/// </summary>
/// <remarks>
/// Top-level statements plus the <c>public partial class Program</c> that Alba needs put a public
/// <c>Program</c> in this assembly's root namespace. Since the fold, Stoat references this project
/// — and Stoat's own top-level statements synthesize a <c>Program</c> too, so every project seeing
/// both assemblies got CS0433 on the name (Stoat.Specs did, in three files). Bobcat met the same
/// collision as a native PAL crash and fixed it the same way.
/// <para>
/// Alba's <c>AlbaHost.For&lt;T&gt;</c> only needs a type in the entry assembly to find the entry
/// point, so <c>Stoat.Console.Specs</c> names this class instead.
/// </para>
/// </remarks>
/// <remarks>
/// Not <c>static</c>: Alba's <c>AlbaHost.For&lt;T&gt;</c> takes it as a type argument, and a static
/// class cannot be one (CS0718). A private constructor says the same thing to a reader without
/// saying it to the generic.
/// </remarks>
public sealed class StoatConsoleHost
{
    private StoatConsoleHost() { }

    public static async Task<int> Main(string[] args)
    {
        // The STANDALONE console: one process serving only the run board. Since the fold it is no longer
        // the normal way to run this — the Stoat host composes the same console through
        // ConsoleComposition.AddStoatConsole and serves it on its run receiver (:5527) beside coordination on :5526.
        //
        // It is kept, for now, for exactly one reason: Stoat.Console.Specs boots this Program over Alba's
        // TestServer, and moving that harness onto Stoat's Program brings the coordination store and four
        // pollers into the viewer's 33 scenarios. That is its own change. Every line below delegates to
        // the shared composition, so the two entry points cannot drift.

        var builder = WebApplication.CreateBuilder(args);

        // Stoat's run receiver (stoat#128), never 5525: that port is `bobcat ui`'s now, and the address
        // every publisher probes by default. A run reaches this host because BOBCAT_MONITOR_URL lists it.
        //
        // A default, not an override: ASPNETCORE_URLS still wins. It has to, because the command line
        // cannot reach this — RunJasperFxCommands wraps an already-built WebApplication in a
        // PreBuiltHostBuilder, and NetCoreInput.ApplyHostBuilderInput returns early for one, so
        // `--config:urls=...` is silently inert. Issue #200 is why it is stated here at all: a port
        // only in launchSettings.json is one the packaged tool never binds.
        if (string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.ServerUrlsKey]))
        {
            builder.WebHost.UseUrls(RunReceiver.Resolve(builder.Configuration));
        }

        builder.Host.UseWolverine(opts =>
        {
            opts.UseSignalR();

            // Everything a publisher POSTs to /api/ingest is queued into the SignalRBatchAccumulator,
            // whose 100ms flush publishes a single BatchedWebSocketPayload envelope; this one rule
            // relays it to the browser. (BatchedWebSocketPayload is the only WebSocketMessage that
            // reaches the bus — individual MonitorEvents travel inside it.)
            opts.Publish(x =>
            {
                x.MessagesImplementing<WebSocketMessage>();
                x.ToSignalR();
            });
        });

        builder.Services.AddWolverineHttp();

        // The idle ceiling is armed HERE and disarmed in the Stoat host — see AddStoatConsole's remarks.
        // This is the process the ceiling was written for: a detached console nobody owns.
        builder.Services.AddStoatConsole(builder.Configuration, idleShutdown: true);

        // NO MCP SERVER HERE, deliberately. The run tools live in the Stoat host
        // (Coordination/Runs/MonitorTools), served on /api/mcp beside the coordination tools: one
        // endpoint for every tool an agent needs.
        //
        // What remains here is the wire publishers use: /api/ingest, /api/runs, the exports and
        // the event-model documents.

        var app = builder.Build();

        app.UseStoatConsoleActivity();

        // No SPA: this host serves the wire only. The console's UI merged into src/Stoat.FrontEnd
        // and is served by the Stoat host at /runs.
        app.MapWolverineEndpoints(opts => opts.RejectUnparseableQueryValues = true);
        app.MapWolverineSignalRHub("/api/messages");

        return await app.RunJasperFxCommands(args);
    }
}
