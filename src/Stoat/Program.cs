using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.Events.EventModeling;
using Stoat;
using Stoat.Console;
using Stoat.Console.EventModel;
using Stoat.Console.Hosting;
using Stoat.Coordination.Runs;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Live;
using Stoat.Coordination.Memories;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;
using Stoat.Hosting;
using Stoat.Persistence;
using Stoat.Security;
using Wolverine;
using Wolverine.Http;
using Wolverine.SignalR;

// `stoat gate exec` (stoat#98) wraps every gate command an agent runs, so it is answered before any
// host is built: a process and two HTTP posts, not two bound ports and a daemon.
if (Stoat.Coordination.Gates.GateExec.Matches(args)) return await Stoat.Coordination.Gates.GateExec.RunAsync(args);

// `stoat gate run` (stoat#155) runs a gate's declared steps through that same wrapper, so it is answered here too.
if (Stoat.Coordination.Gates.GateRunCommand.Matches(args)) return await Stoat.Coordination.Gates.GateRunCommand.RunAsync(args);

// `stoat warnings push` (stoat#91) hands Stoat a scaffold's or an import's --json from a pipe: one HTTP put, no host.
if (Stoat.Hosting.WarningsPush.Matches(args)) return await Stoat.Hosting.WarningsPush.RunAsync(args);
if (Stoat.Hosting.LimitCommand.Matches(args)) return await Stoat.Hosting.LimitCommand.RunAsync(args);

// `stoat setup` (stoat#174) writes two JSON files and asks two HTTP questions, so it needs no host either; answered
// here, a person's first command prints what setup did rather than a screen of host start-up lines. It is still a
// JasperFx command, so `stoat help` lists it.
if (args is ["setup", ..]) return await JasperFx.CommandLine.CommandExecutor.ExecuteCommandAsync<Stoat.Hosting.Setup.SetupCommand>(args);

var builder = WebApplication.CreateBuilder(args);

// ONE host, TWO ports, and both are server-side defaults rather than launchSettings.json entries.
//
// 5526 is coordination's address and 5527 is Stoat's run receiver (stoat#128). 5525 is NOT Stoat's:
// it belongs to `bobcat ui`, which serves the run board and the Event Model canvas, and is where
// every Bobcat publisher looks by default. Stoat still receives runs, because a test-run gate
// resolves from them and the run MCP tools read them, so it listens on a port of its own and a run
// reaches both: BOBCAT_MONITOR_URL is a list (bobcat#530), and run-plan, `gate exec` and `runner`
// add this receiver to the list they hand what they launch (MonitorTargets). Gates and the run tools
// therefore keep working whether or not anyone started `bobcat ui`.
//
// The receiver is Stoat:RunReceiverUrl, else STOAT_RUN_RECEIVER_URL, else 5527 (RunReceiver). Every
// route is served on both ports, as before; the second port exists so publishers have an address
// that is Stoat's alone.
//
// Stoat's 5526 previously lived ONLY in launchSettings.json, which is a `dotnet run` file no
// packaged tool ever sees — the same defect issue #200 found on the console's side, where the host
// fell to Kestrel's bare :5000 and was invisible to every publisher. Stating both here makes the
// packaged host reachable at the addresses its clients actually use.
//
// Defaults, not overrides: ASPNETCORE_URLS still wins, and must, because the command line cannot
// reach this — RunJasperFxCommands wraps an already-built WebApplication in a PreBuiltHostBuilder
// and NetCoreInput.ApplyHostBuilderInput returns early for one, so `--config:urls=` is inert.
//
// Both defaults are loopback (ListenAddresses): neither port has authentication, so with nothing
// configured no other machine can reach them. A wider address is a person's choice, and even then
// LocalRequestGuard below refuses other machines until Stoat:AllowRemoteRequests says to serve them.
if (string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.ServerUrlsKey]))
{
    builder.WebHost.UseUrls(ListenAddresses.Defaults(builder.Configuration, Environment.GetEnvironmentVariable));
}

builder.Host.UseWolverine(opts =>
{
    // Also the Event Model's name — descriptors merge BY MODEL NAME upstream, so the Wolverine
    // service name, the overlay below, and Stoat.ProjectedSpecs' [assembly: EventModelName] must all
    // agree or the sources float apart instead of folding (the bobcat#172 lesson).
    opts.ServiceName = "Stoat";

    // Static (stoat#202): handler and endpoint code is generated ahead of time into Internal/Generated, so nothing compiles
    // at run time, and `./build.sh Codegen` rewrites it. Named outright because the entry assembly is the test host under a
    // spec suite, and that is where Static would look for the generated types.
    opts.ApplicationAssembly = typeof(Program).Assembly;
    opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static;

    // The coordination store (issue #2): Fisher on a SQLite file as the host's main store,
    // integrated with Wolverine. This is the only store-naming line in the host; every handler,
    // projection document, endpoint and tool is written to the JasperFx.Events seam and
    // Wolverine's store-agnostic persistence surface — see Persistence/StoatStorage.cs.
    opts.AddStoatStore(
        StoatStorage.ResolveConnectionString(builder.Configuration),
        liveUpdates: builder.Configuration.GetValue("Stoat:LiveUpdates", true));

    // THE FOLD's discovery requirement. Wolverine scans the ENTRY assembly, which is Stoat —
    // so the console's HTTP endpoints (/api/runs, /api/ingest, /api/event-model, the exports) live
    // in an assembly nothing was looking at, and MapWolverineEndpoints simply did not find them.
    //
    // It fails as 404s on a host that started cleanly, with no warning anywhere: the standalone
    // console needs no such line because there Stoat.Console IS the entry assembly.
    opts.Discovery.IncludeAssembly(typeof(ConsoleComposition).Assembly);

    opts.UseSignalR();

    // Everything queued into the SignalRBatchAccumulator flushes as a single
    // BatchedWebSocketPayload envelope every 100ms; this one rule relays it to the browser.
    opts.Publish(x =>
    {
        x.MessagesImplementing<WebSocketMessage>();
        x.ToSignalR();
    });
});

builder.Services.AddWolverineHttp();

// The Event Model OVERLAY (jasperfx#687, SDD decision D5): naming, domain grouping and trigger
// labels only — never a factual role. Roles are DERIVED from the Wolverine chains and DECLARED
// by the specs in Stoat.ProjectedSpecs; this contributes exactly what code cannot express. Trigger labels appear only
// on message-handled slices — an HTTP slice's label is claimed by the chains until
// wolverine#4181 ships, so a label here would lose the merge and mint a noise hotspot.
builder.Services.AddEventModel("Stoat", model =>
{
    model.InDomain("Plans");
    model.Slice("CreatePlan").TriggeredBy("A coordinator starts a plan");
    model.Slice("ChangePlanHeader");
    model.Slice("AddPlanNode");
    model.Slice("ChangePlanNode");
    model.Slice("RemovePlanNode");
    model.Slice("LinkPlanNodes");
    model.Slice("UnlinkPlanNodes");
    model.Slice("BindPlanNode");
    model.Slice("ArchivePlan");
    model.Slice("ImportPlan").TriggeredBy("A YAML plan document arrives");

    model.InDomain("Claims");
    model.Slice("ClaimNode").TriggeredBy("An agent claims ready work");
    model.Slice("ReportNode").TriggeredBy("An agent reports progress");
    model.Slice("ReleaseNode").TriggeredBy("An agent finishes or gives up");

    model.InDomain("Observations");
    model.Slice("RecordGitHubObservation").TriggeredBy("The GitHub sweep");
    // A feed sweep reads nuget.org, npmjs.org and any configured feed (stoat#12); pins are read by
    // the GITHUB poller, from the consuming repository's committed files — never by a feed sweep.
    model.Slice("RecordPackageFeedObservation").TriggeredBy("The package feed sweep");
    model.Slice("RecordPackagePinObservation").TriggeredBy("The GitHub pin sweep");
    model.Slice("RecordBobcatRunsObservation").TriggeredBy("The Bobcat runs sweep");
    model.Slice("RecordSpecEvidenceObservation").TriggeredBy("The Bobcat runs sweep");
    model.Slice("RecordAgentSessionObservation").TriggeredBy("The Claude session sweep");

    model.InDomain("Memories");
    model.Slice("RecordMemory").TriggeredBy("An agent records what it learned");
    model.Slice("ReviseMemory");
    model.Slice("RefileMemory");
    model.Slice("LinkMemories");
    model.Slice("ArchiveMemory");
    model.Slice("RestoreMemory");
});

// Plans are event-sourced in the store (Coordination/Plans) and read through IPlanReader,
// registered with the store above. The directory feeder imports any *.yaml under
// Stoat:PlansPath at startup (and on POST /api/plans/rescan) — a way to author in bulk, never
// the record; an unchanged file imports nothing.
builder.Services.AddSingleton<PlanImporter>();
builder.Services.AddHostedService<PlanFileImportService>();

// A one-time repair, not a feature (stoat#52): embeddings written before MemoryEmbedding carried
// its scope and archived flag never get them any other way — the vector projection is Async and the
// daemon resumes rather than replays, so only an event touching a memory rewrites its embedding.
// Makes no model call; finds nothing to do on every boot after the first.
builder.Services.AddHostedService<MemoryNarrowingBackfill>();

// Observed streams are history nothing derives from (stoat#95), so they are compacted to their
// snapshots once a day; `stoat db-compact` is the offline twin that also gives the space back.
builder.Services.AddSingleton<ObservationCompactor>();
builder.Services.AddHostedService<ObservationRetentionService>();

// Opt-in notifications for the callouts that need a person (stoat#116): idle, and nothing leaves the box, unless
// Stoat:Notifications names a channel.
builder.Services.AddHttpClient("stoat-notifications", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<Stoat.Coordination.Notifications.CalloutNotificationService>();

// Every poller hands what it saw to the recorder, which sends it through Wolverine to the
// store-agnostic recording handlers — they decide whether it is news and append the event.
// Observed provenance is structural: this is the only path that writes observation events.
builder.Services.AddSingleton<IObservationRecorder, WolverineObservationRecorder>();

// Stoat:Pollers=false turns every observation sweep off — for the spec suite (a deterministic
// host must not have background sweeps writing observation events between scenario resets, or
// observing the very agents running the specs) and for any future analysis-only/embedded mode.
// The recording HANDLERS stay registered either way: specs exercise them by sending the same
// commands the pollers would.
var pollersEnabled = builder.Configuration.GetValue("Stoat:Pollers", true);

// GitHub observation: one GraphQL sweep per referenced repo per interval, recording what GitHub
// says about plan-referenced issues/PRs. Registered only when a token exists —
// GitHubPollingService logs the warning and idles otherwise, and node statuses render as
// unknown rather than wrong.
// Every open PR's CI counts, left by the GitHub sweep and read into each status snapshot. Memory
// only: the store keeps the settled verdict, never the count (stoat#93).
builder.Services.AddSingleton<CheckCountsCache>();
// Why the sweep cannot see GitHub (no token, a spent rate limit), for a never-observed node's detail (stoat#168).
builder.Services.AddSingleton<GitHubSweepHealth>();

if (GitHubQueryClient.ResolveToken(builder.Configuration) is { } gitHubToken)
{
    builder.Services.AddHttpClient<IGitHubQueryClient, GitHubQueryClient>(
        (http, _) => new GitHubQueryClient(http, gitHubToken));
    builder.Services.AddSingleton<GitHubPoller>();
}

if (pollersEnabled)
{
    builder.Services.AddHostedService<GitHubPollingService>();
}

// A repository's own favicon, as a cue beside its name in the UI: found through the sweep's token, kept on disk.
builder.Services.AddSingleton<Stoat.Coordination.Repositories.RepositoryIconStore>();
if (pollersEnabled) builder.Services.AddHostedService<Stoat.Coordination.Repositories.RepositoryIconService>();

// NuGet observation: publish nodes flip on versions actually appearing on their feed, never on
// anything claiming a publish happened.
builder.Services.AddHttpClient("nuget");
// An npm publish node reads the registry through the same feed seam (stoat#12).
builder.Services.AddHttpClient("npm");
builder.Services.AddSingleton<NuGetFeeds>();
builder.Services.AddSingleton<NuGetPoller>();
if (pollersEnabled) builder.Services.AddHostedService<NuGetPollingService>();

// Run observation. The evidence behind a test-run-gate and a slice node's done-ness: runs
// Bobcat published, folded to the latest verdict per spec identity. Still OBSERVED provenance —
// an agent saying "built it" moves no status; green specs do.
//
// THE POLLER IS RETIRED HERE (2026-09-18). It existed because the console was a separate MIT
// application and HTTP was the only honest way to see inside it. The console is now composed into
// this process, so the default path reads the registry directly and sweeps when INGESTION says
// something changed — a 15-second loopback request to ourselves was latency plus 5,760 wasted
// folds a day on a box running no suite.
//
// The HTTP client and its timed sweep remain for the one case that still needs them: a Stoat
// pointed at a REMOTE console. `Stoat:BobcatUrl` is the switch, and it is an explicit opt-in
// rather than an inference — BOBCAT_MONITOR_URL is set on plenty of boxes to tell PUBLISHERS
// where to publish, and reading it here would silently send a folded host over the wire to
// itself.
var remoteConsole = builder.Configuration["Stoat:BobcatUrl"];
if (remoteConsole is { Length: > 0 })
{
    builder.Services.AddHttpClient<IBobcatRunsClient, BobcatRunsClient>(
        (http, _) => new BobcatRunsClient(http, remoteConsole));
    if (pollersEnabled) builder.Services.AddHostedService<BobcatPollingService>();
}
else
{
    builder.Services.AddSingleton<IBobcatRunsClient, LocalRunsClient>();
    if (pollersEnabled) builder.Services.AddHostedService<RunObservationService>();
}

builder.Services.AddSingleton<BobcatPoller>();

// Claude Code session observation (issue #10): the fourth observed source, and the only one that
// is a filesystem rather than a wire. ~/.claude tells us which agents are alive, which died and
// how — the two supervision failures a GitHub, NuGet or Bobcat poll can never see. It needs no
// cooperation from the agent, which is the point: a crashed agent cannot report its own death.
builder.Services.AddSingleton<IProcessProbe, ProcessProbe>();
builder.Services.AddSingleton<IHookSidecarSource>(sp => new HookSidecarDirectory(
    ClaudeFileSessionSource.ResolveRoot(sp.GetRequiredService<IConfiguration>()),
    sp.GetRequiredService<ILogger<HookSidecarDirectory>>()));

// The hook-fed half wraps the file half rather than sitting beside it: what a hook knows is a
// REFINEMENT of a session, not a second view of one. Files cannot see a permission prompt because
// nothing writes one down, so awaiting-input was in the vocabulary with nothing to emit it. With no
// hooks installed the directory is absent, the decorator is a pass-through, and the roster is
// exactly what it was.
builder.Services.AddSingleton<IClaudeSessionSource>(sp => new HookAwareSessionSource(
    new ClaudeFileSessionSource(
        ClaudeFileSessionSource.ResolveRoot(sp.GetRequiredService<IConfiguration>()),
        sp.GetRequiredService<IProcessProbe>(),
        ClaudeFileSessionSource.ResolveActivityWindow(sp.GetRequiredService<IConfiguration>()),
        sp.GetRequiredService<ILogger<ClaudeFileSessionSource>>(),
        sp.GetRequiredService<Stoat.Console.Repositories.IRepositoryIdentity>()),
    sp.GetRequiredService<IHookSidecarSource>()));
builder.Services.AddSingleton<SessionActivityCache>();
builder.Services.AddSingleton<SessionPoller>();
if (pollersEnabled) builder.Services.AddHostedService<SessionPollingService>();

// Leased agent claims — the asserted side — are event streams in the coordination store now,
// decided by Coordination/Claims/ClaimHandler.cs; the MCP tools send the commands. The read
// side the status derivation consumes is IObservationReader, registered with the store.

// Qualified, because Stoat.Console declares a SignalRBatchAccumulator too and both namespaces
// are in scope here — unqualified this is CS0104, and the two are NOT interchangeable: this one
// batches StoatEvent, the console's batches MonitorEvent.
builder.Services.AddSingleton<Stoat.SignalRBatchAccumulator>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Stoat.SignalRBatchAccumulator>());

// THE FOLD (2026-09-17). The run console's registry, Event Model store, batch accumulator and
// archive retention, composed into this host instead of a second Wolverine process on a second
// port. Its whole API surface — /api/ingest, /api/runs, /api/event-model, the exports — is served
// here, which is why the SignalR hub and the MCP endpoint below carry both halves.
//
// idleShutdown: false is load-bearing, not tidiness. See ConsoleComposition.AddStoatConsole: the
// ceiling stops a console nobody owns, and this process is a coordination server that agents park
// on. Arming it here would take the coordinator down because no test run published for two hours.
//
// Note there are deliberately TWO SignalRBatchAccumulator types — Stoat's above, over StoatEvent,
// and the console's, over MonitorEvent. Both flush a BatchedWebSocketPayload through the one
// publish rule at the top of this file, because MonitorEvent and both payload records implement
// Wolverine's WebSocketMessage.
builder.Services.AddStoatConsole(builder.Configuration, idleShutdown: false);

// Live updates (issue #3): the store's event subscription pulses the change signal (see
// Coordination/Live); the await_* tools park on it, and the broadcaster re-derives plan status
// and pushes plan_status_updated through the accumulator above.
builder.Services.AddSingleton<CoordinationChangeSignal>();
// How long one ask_person call parks before it answers pending (stoat#264): under a client's tool timeout.
builder.Services.AddSingleton(Stoat.Coordination.Claims.AskPersonWait.From(builder.Configuration));

// The resident runners and their command queues (stoat#77), in memory: a runner re-registers on
// every start, so a Stoat restart loses nothing a runner will not say again within seconds.
builder.Services.AddSingleton<Stoat.Coordination.Runners.RunnerRegistry>();
builder.Services.AddSingleton<MemoryChangeSignal>();
builder.Services.AddHostedService<PlanStatusBroadcaster>();

// MCP server (CritterWatch *.Mcp shape): streamable HTTP, stateless so every tool call is a
// self-contained request. One endpoint for every tool an agent needs, coordination and run
// evidence alike — finding ready work and reading the evidence that closes it were two servers
// before the fold.
//
// Profiles (stoat#178): `/api/mcp?profile=worker` narrows a request's tools to what a run-plan worker uses (McpProfiles).
// Stateless, so the callback runs on every request; no profile is the full surface, an unknown one a 400.
builder.Services.AddMcpServer()
    .WithHttpTransport(o =>
    {
        o.Stateless = true;
        o.ConfigureSessionOptions = Stoat.Coordination.McpProfiles.Configure;
    })
    .WithTools<PlanTools>()
    .WithTools<RepositoryTools>()
    .WithTools<MemoryTools>()
    .WithTools<AgentTools>()
    .WithTools<Stoat.Coordination.Leads.LeadTools>()
    // The lead's relays of a person's decisions (stoat#244). McpProfileHttpSpecs fails for any tool class left off this list.
    .WithTools<Stoat.Coordination.Leads.LeadRelayTools>()
    .WithTools<MonitorTools>()
    // A call with a missing or misnamed argument is told which, and what the tool takes, instead of the SDK's
    // "An error occurred invoking …" (McpArguments).
    .WithRequestFilters(filters => filters.AddCallToolFilter(Stoat.Coordination.McpArguments.Filter));

var app = builder.Build();

// First in the pipeline: a request that is not from this machine is refused on every route, the page, the
// hub and the MCP endpoint included, unless this server was told to serve other machines.
app.UseLocalRequestGuard();
app.SayWhoCanReachIt();

app.UseStoatConsoleActivity();

// No-op in a dev build (Vite serves the SPA); in an EmbedFrontend build this serves the
// embedded SPA at the root with an index.html fallback for the Vue Router's routes.
//
// ONE SPA, and that is why this is a single mount. The console's separate SPA was merged into
// src/Stoat.FrontEnd on 2026-09-18 — the run board and the Event Model canvas are routes in this
// application now (/runs, /runs/:runId, /event-model). Two SPAs could not have coexisted: both
// claimed the root with a 404-to-index.html fallback, and a sub-path was no shortcut either,
// since each was built with base `/` and its asset URLs would 404.
app.UseStoatSpa();

// An MCP profile Stoat does not have is refused, never served as the full surface (stoat#178).
app.Use(Stoat.Coordination.McpProfiles.RefuseUnknown);

// An unparseable query value is a 400, as MVC and minimal APIs answer it and Wolverine 7 will by default. Left false, a
// '?limit=abc' ran with 0, and Wolverine said so in a warning that was the first line a new operator saw at startup.
app.MapWolverineEndpoints(opts => opts.RejectUnparseableQueryValues = true);
app.MapWolverineSignalRHub("/api/messages");
app.MapMcp("/api/mcp");

return await app.RunJasperFxCommands(args);
