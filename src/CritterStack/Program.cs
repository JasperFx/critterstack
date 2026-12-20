using JasperFx;
using JasperFx.CodeGeneration;
using JasperFx.Events.EventModeling;
using CritterStack;
using Bobcat.Ui;
using CritterStack.Coordination.Runs;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using CritterStack.Hosting;
using CritterStack.Persistence;
using CritterStack.Security;
using Wolverine;
using Wolverine.Http;
using Wolverine.SignalR;

// `critterstack help`, `--help` and `<command> --help` list critterstack's own commands, before any host (CliHelp): JasperFx's
// `help` listed the host's commands instead, and a leading `--help` started the server. `help host` is still JasperFx's list.
if (CritterStack.Hosting.CliHelp.Matches(args)) return await CritterStack.Hosting.CliHelp.RunAsync(args);
if (CritterStack.Hosting.CliHelp.ListsHostCommands(args))
{
    Console.WriteLine(CritterStack.Hosting.CliHelp.HostCommandsNote);
    Console.WriteLine();
    args = ["help"];
}

// `critterstack gate exec` wraps every gate command an agent runs, so it is answered before any
// host is built: a process and two HTTP posts, not two bound ports and a daemon.
if (CritterStack.Coordination.Gates.GateExec.Matches(args)) return await CritterStack.Coordination.Gates.GateExec.RunAsync(args);

// `critterstack gate run` runs a gate's declared steps through that same wrapper, so it is answered here too.
if (CritterStack.Coordination.Gates.GateRunCommand.Matches(args)) return await CritterStack.Coordination.Gates.GateRunCommand.RunAsync(args);

// `critterstack warnings push` hands critterstack a scaffold's or an import's --json from a pipe: one HTTP put, no host.
if (CritterStack.Hosting.WarningsPush.Matches(args)) return await CritterStack.Hosting.WarningsPush.RunAsync(args);

// `critterstack mcp list|call` and `critterstack events` (critterstack#32): the MCP tools and the supervisor stream from a script,
// one HTTP call (or a long-poll loop) to the running server each, so no host.
if (CritterStack.Hosting.McpCommand.Matches(args)) return await CritterStack.Hosting.McpCommand.RunAsync(args);
if (CritterStack.Hosting.EventsCommand.Matches(args)) return await CritterStack.Hosting.EventsCommand.RunAsync(args);

// `critterstack plan <verb>` (critterstack#43): a plan is edited only through MCP or this command, over the running server's REST
// routes. There is no plans folder.
if (CritterStack.Hosting.PlanCommand.Matches(args)) return await CritterStack.Hosting.PlanCommand.RunAsync(args);
// critterstack#94: the machine lock from a script, over the REST routes; `lock acquire -- <command>` holds it while the command runs.
if (CritterStack.Hosting.LockCommand.Matches(args)) return await CritterStack.Hosting.LockCommand.RunAsync(args);
// critterstack#51: a script reports its steps, one HTTP call, and never fails because of it.
if (CritterStack.Hosting.ProgressCommand.Matches(args)) return await CritterStack.Hosting.ProgressCommand.RunAsync(args);

// `critterstack import-event-model` turns a board export into C# (critterstack#6, from `bobcat import-event-model`): files
// into files, so no host. It is why the command moved here: the application it writes into need not compile.
if (args is ["import-event-model", ..]) return await JasperFx.CommandLine.CommandExecutor.ExecuteCommandAsync<CritterStack.ModelImport.ImportEventModelCommand>(args);

// `critterstack model import` runs that import, then the application's own write-specs and scaffold as child processes.
// No host either; its exit code is the failing step's.
if (args is ["model", ..]) return await CritterStack.ModelImport.ModelCommand.RunAsync(args);

// `critterstack setup` writes two JSON files and asks two HTTP questions, so it needs no host either; answered
// here, a person's first command prints what setup did rather than a screen of host start-up lines. It is still a
// JasperFx command, so `critterstack help host` lists it with the host's commands (`critterstack help` is CliHelp's list).
// `critterstack voice on|off|mute|status` (critterstack#53): a person switches the machine's voice, one HTTP call, no host.
if (CritterStack.Hosting.VoiceCommand.Matches(args)) return await CritterStack.Hosting.VoiceCommand.RunAsync(args);

// `critterstack service install|uninstall|status` (critterstack#30): keep the server running at login. Files and the platform's own
// launchctl, systemctl or schtasks, so no host.
if (CritterStack.Hosting.Service.ServiceCommand.Matches(args)) return await CritterStack.Hosting.Service.ServiceCommand.RunAsync(args);

if (args is ["setup", ..]) return await JasperFx.CommandLine.CommandExecutor.ExecuteCommandAsync<CritterStack.Hosting.Setup.SetupCommand>(args);

var builder = WebApplication.CreateBuilder(args);

// ONE host, ONE port, and a server-side default rather than a launchSettings.json entry: http://localhost:5525
// (critterstack#5). It is the address every Bobcat publisher sends to and `bobcat ui`'s, on purpose: this host composes
// the run console (Bobcat.Ui), so its pages, API and MCP and every `bobcat ui` route share it, and a run reaches
// critterstack with no configuration. 5526 and 5527 are retired. A `bobcat ui` started after critterstack stands aside
// (critterstack answers its /api/ping as a console); one already there makes this start say so and stop, below.
//
// The port lived only in launchSettings.json once, a `dotnet run` file no packaged tool ever sees (the defect issue
// #200 found: the host fell to Kestrel's bare :5000, invisible to every publisher). Stating it here makes the packaged
// host reachable where its clients look.
//
// A default, not an override: ASPNETCORE_URLS still wins, and must, because the command line cannot reach this --
// RunJasperFxCommands wraps an already-built WebApplication in a PreBuiltHostBuilder and
// NetCoreInput.ApplyHostBuilderInput returns early for one, so `--config:urls=` is inert.
//
// Loopback (ListenAddresses): the port has no authentication, so with nothing configured no other machine can reach
// it. A wider address is a person's choice, and even then LocalRequestGuard below refuses other machines until
// CritterStack:AllowRemoteRequests says to serve them.
var bindsTheDefault = string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.ServerUrlsKey]);
if (bindsTheDefault) builder.WebHost.UseUrls(ListenAddresses.Defaults);

builder.Host.UseWolverine(opts =>
{
    // Also the Event Model's name — descriptors merge BY MODEL NAME upstream, so the Wolverine
    // service name, the overlay below, and CritterStack.ProjectedSpecs' [assembly: EventModelName] must all
    // agree or the sources float apart instead of folding (the bobcat#172 lesson).
    opts.ServiceName = "critterstack";

    // Static: handler and endpoint code is generated ahead of time into Internal/Generated, so nothing compiles
    // at run time, and `./build.sh Codegen` rewrites it. Named outright because the entry assembly is the test host under a
    // spec suite, and that is where Static would look for the generated types.
    opts.ApplicationAssembly = typeof(Program).Assembly;
    opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static;

    // The coordination store (issue #2): Fisher on a SQLite file as the host's main store,
    // integrated with Wolverine. This is the only store-naming line in the host; every handler,
    // projection document, endpoint and tool is written to the JasperFx.Events seam and
    // Wolverine's store-agnostic persistence surface — see Persistence/CritterStackStorage.cs.
    opts.AddCritterStackStore(
        CritterStackStorage.ResolveConnectionString(builder.Configuration),
        liveUpdates: builder.Configuration.GetValue("CritterStack:LiveUpdates", true));

    // The run console is Bobcat's (bobcat#871, critterstack#5). IncludeBobcatUi puts Bobcat.Ui's endpoints and handlers in
    // discovery (Wolverine scans the entry assembly, critterstack's, and a console route nothing looked for would be a
    // 404 on a host that started cleanly), turns SignalR on and publishes everything implementing WebSocketMessage to it.
    // critterstack's own pushes (CritterStack.BatchedWebSocketPayload, ModelWarningsChanged) ride that one rule: never repeat it.
    opts.IncludeBobcatUi();
});

builder.Services.AddWolverineHttp();

// One error body for every refusal (critterstack#90): ProblemDetails, its reasons in `errors`. critterstack's own refusals are built
// with them (Coordination/HttpOutcomes.cs); this gives Wolverine's own problems (a body or query value it cannot read, a missing
// resource) the same member, since they are written through IProblemDetailsService.
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = CritterStack.Coordination.Refusals.AddErrors);

// The Event Model OVERLAY (jasperfx#687, SDD decision D5): naming, domain grouping and trigger
// labels only — never a factual role. Roles are DERIVED from the Wolverine chains and DECLARED
// by the specs in CritterStack.ProjectedSpecs; this contributes exactly what code cannot express. Trigger labels appear only
// on message-handled slices — an HTTP slice's label is claimed by the chains until
// wolverine#4181 ships, so a label here would lose the merge and mint a noise hotspot.
builder.Services.AddEventModel("critterstack", model =>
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
    // A feed sweep reads nuget.org, npmjs.org and any configured feed; pins are read by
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

// Plans are event-sourced in the store (Coordination/Plans) and read through IPlanReader, registered with the store above. A
// plan is edited only through the MCP tools and the REST routes, which `critterstack plan` calls (critterstack#43): there is
// no plans folder.

// A one-time repair, not a feature: embeddings written before MemoryEmbedding carried
// its scope and archived flag never get them any other way — the vector projection is Async and the
// daemon resumes rather than replays, so only an event touching a memory rewrites its embedding.
// Makes no model call; finds nothing to do on every boot after the first.
builder.Services.AddHostedService<MemoryNarrowingBackfill>();

// Observed streams are history nothing derives from, so they are compacted to their
// snapshots once a day; `critterstack db-compact` is the offline twin that also gives the space back.
builder.Services.AddSingleton<ObservationCompactor>();
builder.Services.AddHostedService<ObservationRetentionService>();
// A progress finished, or silent, past CritterStack:ProgressRetentionDays (7) is removed, hourly (critterstack#51).
builder.Services.AddHostedService<CritterStack.Coordination.Progress.ProgressRetentionService>();

// Every poller hands what it saw to the recorder, which sends it through Wolverine to the
// store-agnostic recording handlers — they decide whether it is news and append the event.
// Observed provenance is structural: this is the only path that writes observation events.
// When each subject was last read, news or not: the clock an asserted observation is judged by (critterstack#8).
builder.Services.AddSingleton<CritterStack.Coordination.Supervisor.ObservationReads>();
builder.Services.AddSingleton<IObservationRecorder, WolverineObservationRecorder>();

// CritterStack:Pollers=false turns every observation sweep off — for the spec suite (a deterministic
// host must not have background sweeps writing observation events between scenario resets, or
// observing the very agents running the specs) and for any future analysis-only/embedded mode.
// The recording HANDLERS stay registered either way: specs exercise them by sending the same
// commands the pollers would.
var pollersEnabled = builder.Configuration.GetValue("CritterStack:Pollers", true);

// GitHub observation: one GraphQL sweep per referenced repo per interval, recording what GitHub
// says about plan-referenced issues/PRs. Registered only when a token exists —
// GitHubPollingService logs the warning and idles otherwise, and node statuses render as
// unknown rather than wrong.
// Every open PR's CI counts, left by the GitHub sweep and read into each status snapshot. Memory
// only: the store keeps the settled verdict, never the count.
builder.Services.AddSingleton<CheckCountsCache>();
// Why the sweep cannot see GitHub (no token, a spent rate limit), for a never-observed node's detail.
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
builder.Services.AddSingleton<CritterStack.Coordination.Repositories.RepositoryIconStore>();
if (pollersEnabled) builder.Services.AddHostedService<CritterStack.Coordination.Repositories.RepositoryIconService>();

// NuGet observation: publish nodes flip on versions actually appearing on their feed, never on
// anything claiming a publish happened.
builder.Services.AddHttpClient("nuget");
// An npm publish node reads the registry through the same feed seam.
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
// The HTTP client and its timed sweep remain for the one case that still needs them: a critterstack
// pointed at a REMOTE console. `CritterStack:BobcatUrl` is the switch, and it is an explicit opt-in
// rather than an inference — BOBCAT_MONITOR_URL is set on plenty of boxes to tell PUBLISHERS
// where to publish, and reading it here would silently send a folded host over the wire to
// itself.
var remoteConsole = builder.Configuration["CritterStack:BobcatUrl"];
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

    // A run starting, progressing or finishing for a plan node goes out as activity on that node (critterstack#16): pushed to the
    // page, and as ephemeral run events on the supervisor event stream (critterstack#8).
    builder.Services.AddSingleton<CritterStack.Coordination.Plans.INodeActivitySink, CritterStack.Coordination.Plans.PushedNodeActivity>();
    builder.Services.AddSingleton<CritterStack.Coordination.Plans.INodeActivitySink, CritterStack.Coordination.Supervisor.SupervisorRunSink>();
    if (pollersEnabled) builder.Services.AddHostedService<CritterStack.Coordination.Plans.NodeRunActivityService>();
}

builder.Services.AddSingleton<BobcatPoller>();

// The plans' leads heard from lately: whether a lead is there to answer, from its own calls. Memory only. The session probe
// below answers first when it sees the lead's session; this covers a lead it cannot see (critterstack#17).
builder.Services.AddSingleton<CritterStack.Coordination.Leads.LeadPresence>();

// Claude Code session observation (critterstack#17, restored read-only): the fourth observed source, and the only one that
// is a filesystem rather than a wire. ~/.claude tells us which agents are alive, which died and how — the two supervision
// failures a GitHub, NuGet or Bobcat poll can never see. It needs no cooperation from the agent, which is the point: a
// crashed agent cannot report its own death. It only reads: nothing here starts, stops or steers a session.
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
        sp.GetRequiredService<Bobcat.Ui.Repositories.IRepositoryIdentity>()),
    sp.GetRequiredService<IHookSidecarSource>()));
builder.Services.AddSingleton<SessionActivityCache>();
builder.Services.AddSingleton<SessionPoller>();
if (pollersEnabled) builder.Services.AddHostedService<SessionPollingService>();

// Leased agent claims — the asserted side — are event streams in the coordination store now,
// decided by Coordination/Claims/ClaimHandler.cs; the MCP tools send the commands. The read
// side the status derivation consumes is IObservationReader, registered with the store.

// Qualified, because Bobcat.Ui declares a SignalRBatchAccumulator too. They are NOT interchangeable: this one batches
// critterstack's CritterStackEvent in order, Bobcat.Ui's batches MonitorEvent and keeps only the latest notice of each type.
builder.Services.AddSingleton<CritterStack.SignalRBatchAccumulator>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CritterStack.SignalRBatchAccumulator>());

// The run console, composed (critterstack#5): Bobcat.Ui's run registry, Event Model store, runner registry, build
// status, batch accumulator, archive retention and orphan sweep. Every `bobcat ui` route is served here, and critterstack
// layers its gates, the run MCP tools, the Event Model's halves and the tools' warnings on those public stores.
//
// idleShutdown: false is load-bearing, not tidiness: the ceiling stops a console nobody owns, and this process is a
// coordination server that agents park on. Arming it would take the coordinator down because no run published for hours.
//
// Who ran a run (bobcat#906): the console names a run's agent session as the Agents page does and links to its page.
//
// Run settling is ON (critterstack#60): from Bobcat.Ui 1.3 (bobcat#911) AddBobcatUi settles a finished run quiet for 30 seconds, as
// `bobcat ui` does, and keeps only its RunProjection.Outcomes in memory. Monitor:SettleSeconds or BOBCAT_MONITOR_SETTLE_SECONDS, which
// Bobcat reads itself, still wins; zero turns it off. Every critterstack reader of a finished run reads Outcomes or
// MonitorRunRegistry.ReadDetailAsync, and ResidentScenarios only on a run in flight (RunSettlingTests).
builder.Services.AddBobcatUi(builder.Configuration, idleShutdown: false,
    options => options.DescribeSession = CritterStack.Coordination.Sessions.RunSessionLinks.DescribeAsync);

// The Event Model tools' warnings (critterstack's own, beside Bobcat.Ui's model files in the run data folder).
builder.Services.AddSingleton(sp => new CritterStack.Coordination.EventModel.ModelWarningStore(
    sp.GetRequiredService<Bobcat.Ui.Runs.MonitorRunRegistry>().DataPath));

// Live updates (issue #3): the store's event subscription pulses the change signal (see
// Coordination/Live); the await_* tools park on it, the shared derivation re-derives plan status
// once per change (critterstack#22), and the broadcaster pushes plan_status_updated from it
// through the accumulator above.
builder.Services.AddSingleton<CoordinationChangeSignal>();
// How long one ask_person call parks before it answers pending: under a client's tool timeout.
builder.Services.AddSingleton(CritterStack.Coordination.Claims.AskPersonWait.From(builder.Configuration));

builder.Services.AddSingleton<MemoryChangeSignal>();
builder.Services.AddSingleton<PlanStatusDerivations>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PlanStatusDerivations>());
builder.Services.AddHostedService<PlanStatusBroadcaster>();

// The supervisor event stream (critterstack#8): one log with a cursor, stored and ephemeral, fed by the same derivation the plan page
// is pushed from (critterstack#22) and the monitors' observations. SSE at /api/events/stream, await_events over MCP. It reports; it starts nothing.
builder.Services.AddSingleton(CritterStack.Coordination.Supervisor.SupervisorRetention.From(builder.Configuration));
builder.Services.AddSingleton(CritterStack.Coordination.Supervisor.SupervisorWait.From(builder.Configuration));
builder.Services.AddSingleton(CritterStack.Coordination.EventModel.EventModelStaleness.From(builder.Configuration));
builder.Services.AddSingleton<CritterStack.Coordination.Supervisor.SupervisorLog>();
// A progress step's count moving, as the ephemeral progress-tick (critterstack#51).
builder.Services.AddSingleton<CritterStack.Coordination.Progress.ProgressTicks>();
builder.Services.AddSingleton<CritterStack.Coordination.Supervisor.SupervisorFeed>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CritterStack.Coordination.Supervisor.SupervisorFeed>());
// A supervisor's asserted observations, judged against what the sweeps read after them.
// The voice queue (critterstack#53): progress reports with speak: true, read out one at a time while a person has the voice on (off by
// default). Only a start that serves speaks, and the service stands down unless Kestrel binds, so no test host ever makes a sound.
var voiceSettings = CritterStack.Coordination.Voice.VoiceSettings.From(builder.Configuration);
builder.Services.AddSingleton(voiceSettings);
builder.Services.AddSingleton<CritterStack.Coordination.Voice.VoiceQueue>();
builder.Services.AddSingleton<CritterStack.Coordination.Voice.VoiceSwitch>();
builder.Services.AddSingleton(CritterStack.Coordination.Voice.SpeechSinks.For(voiceSettings));
// A page that speaks in the browser (critterstack#54), and the supervisor stream's events said aloud with no agent asking.
builder.Services.AddSingleton<CritterStack.Coordination.Voice.BrowserVoice>();
if (DefaultAddress.StartServes(args))
{
    builder.Services.AddHostedService<CritterStack.Coordination.Voice.VoiceService>();
    builder.Services.AddHostedService<CritterStack.Coordination.Voice.VoiceEventFeed>();
}

// Merge-when-green (critterstack#39): an agent asks critterstack to merge a merge-on-green node's PR once green; `gh pr merge` with this
// machine's user does it. Only a start that serves runs it: codegen, describe and the tests never merge anything.
builder.Services.AddSingleton<CritterStack.Coordination.Merging.IPullRequestMerger, CritterStack.Coordination.Merging.GhPullRequestMerger>();
if (DefaultAddress.StartServes(args) && pollersEnabled) builder.Services.AddHostedService<CritterStack.Coordination.Merging.MergeWhenGreenService>();
// The machine lock's lease sweep and LOCK file mirror (critterstack#94): it stands down unless Kestrel binds, so a test host drives it itself.
if (DefaultAddress.StartServes(args)) builder.Services.AddHostedService<CritterStack.Coordination.MachineLocks.MachineLockSweep>();
builder.Services.AddSingleton(CritterStack.Coordination.Supervisor.AssertionGrace.From(builder.Configuration));
builder.Services.AddSingleton<CritterStack.Coordination.Supervisor.AssertedObservationJudge>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<CritterStack.Coordination.Supervisor.AssertedObservationJudge>());

// MCP server (CritterWatch *.Mcp shape): streamable HTTP, stateless so every tool call is a
// self-contained request. One endpoint for every tool an agent needs, coordination and run
// evidence alike — finding ready work and reading the evidence that closes it were two servers
// before the fold.
builder.Services.AddMcpServer(o => o.ServerInfo = new ModelContextProtocol.Protocol.Implementation
    {
        // What an agent's client shows for this server. The server's name in .mcp.json is setup's (ClaudeSetup.ServerName).
        Name = CritterStack.Hosting.Setup.ClaudeSetup.ServerName,
        Version = CritterStack.Hosting.Setup.SetupCommand.ToolVersion(),
    })
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<PlanTools>()
    .WithTools<RepositoryTools>()
    .WithTools<MemoryTools>()
    .WithTools<AgentTools>()
    .WithTools<CritterStack.Coordination.Leads.LeadTools>()
    // The lead's relays of a person's decisions.
    .WithTools<CritterStack.Coordination.Leads.LeadRelayTools>()
    .WithTools<MonitorTools>()
    // The supervisor event stream and the one thing a supervisor tells it (critterstack#8).
    .WithTools<CritterStack.Coordination.Supervisor.SupervisorTools>()
    // Named, nested progress (critterstack#51). Every [McpServerToolType] class must be on this list:
    // McpStatelessHttpSpecs.A_tool_class_is_never_left_off_the_mcp_server finds them by reflection and fails for one left off.
    .WithTools<CritterStack.Coordination.Progress.ProgressTools>()
    // Merge-when-green, at an agent's request (critterstack#39).
    .WithTools<CritterStack.Coordination.Merging.MergeTools>()
    // The machine lock (critterstack#94).
    .WithTools<CritterStack.Coordination.MachineLocks.MachineLockTools>()
    // A call with a missing or misnamed argument is told which, and what the tool takes, instead of the SDK's
    // "An error occurred invoking …" (McpArguments).
    .WithRequestFilters(filters => filters.AddCallToolFilter(CritterStack.Coordination.McpArguments.Filter));

// critterstack's own Event Model half (critterstack#71), published once the host has started: only for a start that serves, and the
// publisher stands down unless the server binds with Kestrel, so a test host, `codegen` and `describe` never write to this machine's store.
if (DefaultAddress.StartServes(args)) builder.Services.AddHostedService<CritterStack.Coordination.EventModel.OwnEventModelPublisher>();

var app = builder.Build();

// Something already on 5525 (a `bobcat ui`, another critterstack, anything): say what, stop, and leave it running. Only
// for a start that will bind it with Kestrel: an in-process test server binds nothing, and `codegen` or `describe` serve
// nothing (DefaultAddress.StartServes).
if (bindsTheDefault && DefaultAddress.StartServes(args) && DefaultAddress.BindsSockets(app.Services)
    && await DefaultAddress.HolderAsync(CritterStackHostUrls.Coordination) is { } holder)
{
    Console.Error.WriteLine(DefaultAddress.Refusal(holder));
    return 1;
}

// A store an earlier version wrote under its earlier names becomes this version's, once, before anything opens it: a copy
// under the new names beside the earlier file, which is left exactly as it was (EarlierStoreMigration). Only for a start
// that uses the data (the server, db-compact), and after the check above, so it never copies a store a running server
// is still writing. A failure leaves the earlier file untouched and stops here rather than start an empty store beside it.
if (CritterStackHome.StartUsesData(args))
{
    var migration = EarlierStoreMigration.Run(CritterStackStorage.ResolveConnectionString(builder.Configuration));
    if (migration.Message is { } said) (migration.Failed ? Console.Error : Console.Out).WriteLine(said);
    if (migration.Failed) return 1;
}

// First in the pipeline: a request that is not from this machine is refused on every route, the page, the
// hub and the MCP endpoint included, unless this server was told to serve other machines.
app.UseLocalRequestGuard();
app.SayWhoCanReachIt();

app.UseBobcatUiActivity();

// Two pages, one origin (critterstack#5). The run console's pages (/runs, a run, a specification, /runners) are Bobcat.Ui's
// own embedded page, reshaped under critterstack's bar and colours (ConsoleShell); everything else at the root is
// critterstack's SPA, with an index.html fallback for its routes (a no-op in a dev build, where Vite serves it). Both
// pages are built for the root, so the console's pages are routed by path and its asset files served where
// critterstack's build has none; Bobcat.Ui's own UseBobcatUiSpa claims the whole root and is only ever used in a branch.
app.UseConsolePages();
app.UseCritterStackSpa();

// Query values are bound as typed endpoint parameters (critterstack#89), so one that does not parse is Wolverine's 400 (the 7.0
// default), never a silent default. A missing resource is a 404 with a ProblemDetails body, the one error shape (critterstack#90).
// A body that is not JSON stays a 400 too: Wolverine 7.2 answers it 422 by default (wolverine GH-6619), and critterstack keeps one
// status for every request it cannot read, whether the query or the body is what it cannot read.
app.MapWolverineEndpoints(opts =>
{
    opts.MissingResourceBody = MissingResourceBody.ProblemDetails;
    opts.InvalidRequestBodyStatusCode = StatusCodes.Status400BadRequest;
});
app.MapWolverineSignalRHub(BobcatUiHost.HubRoute);
app.MapMcp("/api/mcp");

return await app.RunJasperFxCommands(args);
