# CLAUDE.md

Guidance for Claude Code (claude.ai/code) working in this repository.

## What is critterstack?

critterstack is a free, MIT-licensed CLI for the Critter Stack (`dotnet tool install -g critterstack`, command
`critterstack`, public repository JasperFx/critterstack). It coordinates AI agents across repositories: a cross-repo
dependency DAG over GitHub issues, PRs, NuGet publish/consume steps and test-run gates, a web page that shows where the
work stands, and the MCP surface agents use to find ready work, claim it, and block on upstream instead of polling.

**The rule of thumb (JasperFx/critterstack#1): critterstack never drives or initiates work.** It visualizes progress.
Agents use it to watch GitHub CI, and possibly to have a pull request merged once its CI is green, at the agent's
request. When a feature is in doubt, this rule decides it. The phases that get critterstack from what it started as
to 1.0 are listed on #1; it is built as part of the .NET 11 release train.

It started on 2026-11-30 as a snapshot of an earlier, private tool, whose design decisions of record are not carried here.

## One name: critterstack (critterstack#4, critterstack#72)

The product, the code and the store all say critterstack (decided 2026-12-04, #72: no earlier name remains). The
namespaces, projects and assemblies are `CritterStack.*` (`CritterStack.dll`), the solution `critterstack.slnx`, the folders
`src/CritterStack*`. Everything that names the product goes through a few places:

- **Package and command**: `PackageId` and `ToolCommandName` `critterstack` in `src/CritterStack/CritterStack.csproj`.
- **The data folder**, `Hosting/CritterStackHome.cs`: `~/.critterstack` (`CritterStack:Home` moves it), and every
  default path inside it (store, icons, purged) is built there. `StartUsesData` says which starts use the data (the server
  and `db-compact`, never `codegen` or `describe`). `./build.sh Codegen` and both spec hosts set `CritterStack__Home` to a temp
  folder, and `CritterStackHomeTests` run against temporary home folders only.
- **Settings**, `Hosting/ProductSettings.cs`: the `CritterStack:` section (`CritterStack__X`) and the `CRITTERSTACK_*` variables
  (`ProductSettings.Variable`). Nothing else is read.
- **Setup**: the `.mcp.json` server is `critterstack` (`ClaudeSetup.ServerName`); setup's records live in `{claude}/critterstack`.
  By record, an entry setup wrote under another name (`RepositoryRecord.Name`) is replaced; an edited or hand-written one is
  left and said. The MCP `serverInfo` name is `critterstack` (`McpServerInfoHttpSpecs`). **MCP tool names do not change**
  (an agent-facing contract; the skills that name them are renamed in JasperFx/ai-skills#506).
- **The page's person header** is `X-CritterStack-Person` (`LocalPersonRequest.Header`). The SPA sends it on every person-only
  route (`PERSON_HEADER` in `lib/voice.ts`; the voice switch, critterstack#53, then may-cancel, #79, then every person's control, #91).
- **The docs** are published inside the JasperFx website at `https://jasperfx.net/critterstack`
  (`AboutEndpoints.Docs`, and the SPA's `lib/docs.ts` `DOCS_URL`). `docs/` here is the SOURCE, and two tests read it
  (`McpToolReferenceTests`, `DocsExampleTests`); `~/code/jasperfx-net`'s `sync-critterstack-docs.mjs` copies
  `docs/index.md`, `docs/guide` and `docs/reference` into its `critterstack/` folder with the links rebased, and the
  website is built and deployed from there. Change a page here, then run the sync there. `docs/.vitepress` only previews
  the source locally (`npm run docs`); there is no separate docs deploy. The guide's screenshots (`docs/guide/images`) come from a throwaway server seeded
  with a demo over public repositories: `build/screenshots/shoot.sh` retakes them (`build/screenshots/README.md`,
  `docs/BRAND.md`); never take one from a real server.
- **The web UI's look**: CritterWatch's light theme (Element Plus light, JasperFx orange `#da6109`), set in
  `src/CritterStack.FrontEnd/src/styles/variables.css` on the `--cs-*` tokens every component reads (each ramp runs from most
  contrast with the ground to least), and a dark theme (critterstack#73) on the same tokens under `html.dark`, with Element Plus's dark
  variables (`main.ts`). Light / Dark / System is `lib/theme.ts` (`critterstack.theme` in localStorage, `components/ThemeToggle.vue` in the
  top bar, `lib/consoleTheme.ts` on the console bar), applied before first paint by `THEME_PREPAINT`, which `index.html` and
  `ConsoleShell.ThemeScript` carry verbatim (`theme.test.ts` and `ConsoleShellTests` pin all three together). The console's pages keep
  Bobcat's `dark` class when the choice is dark, and `console-shell.css`'s `html.dark` maps Bobcat's tokens onto the dark palette. ⚠️ No
  colour literal anywhere in `src/` but `variables.css` (`theme.test.ts` fails on one): add a token, in both blocks. Nor a `var(--x)` the front end never
  defines (`theme.test.ts` again; `--el-*` and a short list of fallback-only fonts excepted): the earlier name's `--stoat-*` reads outlived #72 that way. `theme.test.ts` also
  measures the dark states for WCAG AA. The Event Model canvas (`@jasperfx/event-model-vue`, 0.23.0 on) follows `html.dark` with its own dark
  palette, so it needs no plate; marks sit on `--cs-mark-plate`. Everywhere a mark goes (the top bar, the favicons, the console bar, the docs preview,
  the README, the NuGet icon) is the JasperFx company avatar (`public/jasperfx-avatar.png`) until critterstack has a mark.
- **Versions**: the package is 1.0.0, the first stable release (1.0.0-alpha.1 was the first published, 2026-12-10; 0.5.0 never
  shipped), so an install needs no `--prerelease`; `<AssemblyVersion>` (and so the file version) is pinned at 0.6.0.0 (Jeremy, 2026-11-30) and must never drop below it,
  because a store records `Compacted<T>`'s type argument with its assembly version (`EarlierStoreTests`).

⚠️ **The names the store keys on**: every event type's namespace and assembly (Fisher resolves a row's type from its
`dotnet_type`, `{namespace}.{Type}, {assembly}`, and SKIPS a row whose name no longer loads, silently), `Compacted<T>`'s type
argument inside its own name, documents' and Wolverine envelopes' type names, the schema and `critterstack_fi_` /
`critterstack_wolverine_` table prefix (`CritterStackStorage.SchemaName`), `StoreName`, `EventModelName` and Wolverine's
`ServiceName` (`"critterstack"`, also the Event Model's name, which `[assembly: EventModelName("critterstack")]` must match), the
`critterstack-live` subscription (`CritterStackStorage.LiveSubscription`, whose progress is stored under its name), the database
file `critterstack.db` (`DatabaseFileName`), the base-fix marker `critterstack-base-red:` in briefs (`BaseBreaks.MarkerPrefix`),
the anonymous actor `critterstack-ui` in `by` fields, and the SPA's localStorage keys (`critterstack.by`,
`critterstack.planLens.stalledDefault`, `critterstack.theme`, `critterstack.voice.browser`). Moving a namespace or renaming one of these breaks every existing store unless a
migration moves it, proven by a test that loads a store written by the code before the change.

**`Persistence/EarlierStoreMigration.cs` is that migration for #72**, the one file (with its tests, the fixtures and the SPA's
`lib/earlierStorage.ts`) that still spells the earlier name, because a migration names what it migrates from. Before the host
starts, after the 5525 check, a start that uses the data finds the earlier tool's database file beside `critterstack.db` (or a
file named outright by `CritterStack:ConnectionString` still under the earlier names) and builds a NEW file: the old schema's
own DDL with the prefix replaced, every row copied (the AUTOINCREMENT high-water mark too: compaction deletes events), indexes
and triggers recreated, the FTS5 index rebuilt, then `dotnet_type` / `message_type` (`RenameType`), the subscription's
progression and the two JSON strings rewritten, all in one transaction, checked (no earlier name left, every row copied, every
type of ours resolves) and only then put in place. The earlier file is never written to and stays as the backup; a named file
is kept beside itself as `{name}.before-rename`. Any failure deletes the half-built file, says why, and the server exits 1.
`EarlierStoreMigrationTests` names each refused answer. ⚠️ Nothing may ever run the migration against a real home folder.
The SPA moves its two earlier localStorage keys once (`lib/earlierStorage.ts`), and `OwnEventModelPublisher` takes the
Event Model halves stored under the earlier model name out of Bobcat.Ui's store at start-up (`ForgetEarlierModel`; Kestrel starts only).

`EarlierStoreTests` opens a COPY of each fixture under `src/CritterStack.Tests/Fixtures/` with today's code, after migrating it
as a start-up would: `earlier-store/` was written by the stack critterstack started from (JasperFx 2.96, Fisher 1.24.1,
WolverineFx 6.55.1), `before-rename/` by the code just before #72 (JasperFx 3.20.1, Fisher 2.0.0-rc.4, WolverineFx 7.0.0-rc.5),
each with `manifest.json` naming its 64 events. It checks every event reads back as its type, every snapshot is still its
stream's fold, and the plan, recall and repository reads come out as written. ⚠️ Never regenerate a fixture to make it pass:
its writer (`writes_a_store_fixture`) is an explicit test that writes to a temp folder it prints, run on the stack a new
fixture stands for; a person copies it in and adds it to `EarlierStoreTests.Fixtures`.

**One port, 5525, since phase 2b (#5)**: critterstack's pages, API, MCP and the composed run console. 5526 and 5527 are
retired; see "One port, 5525, and the run console is Bobcat's" below.

## Build & Test Commands

```bash
dotnet build critterstack.slnx
```

```bash
dotnet test --project src/CritterStack.Tests/
```

The host-backed tests (`ClaimHandlerTests`, `ObservationRecordingTests`, `ClaimToolsTests`) stand
up a real Wolverine + Fisher host on a throwaway SQLite file each via `CritterStackHost` — no docker, no
services, a host per test. ⚠️ `CritterStackHost` turns off `hostBuilder:reloadConfigOnChange`: the config file watchers rooted
every disposed host and used up inotify instances. The other root was JasperFx.Events: a stopped daemon's subscription
agents kept their heartbeat timer queued, so CritterStack.Tests held every host it ever booted (13 GB, OOM-killed in a 13 GB
sandbox). JasperFx 2.90.2 fixed that upstream (jasperfx#1022; every pin since, 2.91.0 now, carries it), which is why
`CritterStackHost` no longer disposes the agents by reflection. With both and Static codegen below, the suite peaks under 1 GB of
physical footprint. The app itself keeps its store at `~/.critterstack/coordination/critterstack.db`
(`CritterStack:DataPath` / `CritterStack:ConnectionString` override).

**critterstack runs on Static codegen** (decided 2026-11-01), in `Program.cs` and `CritterStackHost`. Handler and endpoint code
is committed in `src/CritterStack/Internal/Generated` and nothing compiles at run time. After changing a handler, an endpoint or
anything that shapes a chain, run:

```bash
./build.sh Codegen
```

`CodegenCheck` (in `CommitGate` and `tests.yml`) rewrites the folder and fails if that changed anything, leaving the new code
for you to commit. Both run `codegen write` on every target framework in `build/Build.cs`'s `Frameworks` (only `net11.0` since
critterstack#77) and fail if two disagree: one folder compiles into every build. Wolverine 7 makes Static (with `AssertAllPreGeneratedTypesExist`) the Production default; this
repository set it explicitly long before, so nothing changed but the regenerated code. It stops stale code and it is what refuses an invalid chain, because `codegen write` assembles every chain
where Dynamic only assembled the ones a test reached. The output is the same with pollers, a token, Development or
`CritterStack:LiveUpdates` off. ⚠️ The composed run console's endpoints and handlers (Bobcat.Ui's, pulled in by
`IncludeBobcatUi`) are generated into the same folder: a Bobcat.Ui bump can change generated code, so run `Codegen`.

⚠️ Why it is not Dynamic, for anyone tempted back: every compile builds a new `AssemblyGenerator`, which reads the whole
reference closure (277 DLLs, 117 MB) through `MetadataReference.CreateFromFile` into native memory (`AllocHGlobal`) and never
disposes it, so only a finalizer frees it, after a gen2 the GC has no reason to run: it cannot see native memory, and on a
128 GB box its high-memory threshold is 121.6 GB. A host per test made about 1,100 compiles, so about 130 GB. It was garbage,
not a leak: after a forced gen2 the managed heap was under 450 MB. `DOTNET_GCHeapHardLimit` takes effect and does not help,
since it caps only the managed heap. The fix belongs in JasperFx.RuntimeCompiler (jasperfx#1110): one shared reference per DLL
path took the same run to a 1.8 GB peak.

⚠️ **On macOS measure physical footprint (`top -stats mem,cmprs`), never RSS.** The system compresses and swaps a runaway, so
RSS FALLS as it grows: one run read 18 GB of RSS at 100 GB of footprint, with swap going from 15 GB to 46 GB in 20 seconds.

**The server's memory and CPU are measured with `build/measure/measure.sh`** (#15; `build/measure/README.md`): a seeded
synthetic store at a busy box's scale (`src/CritterStack.Tests/Measurement/`, explicit tests), a Release server on an ephemeral port
with every data path in a temp folder, and start-up, steady-state and burst-of-runs phases sampled by physical footprint,
`dotnet-counters`, `dotnet-gcdump` and `dotnet-trace`. The profile and the fixes it found are on #15 (#18-#22,
JasperFx/bobcat#885-#887). Re-measure after any of them.

**Every spec is an xUnit test now** (Bobcat 0.41.0, bobcat#471). Bobcat 0.50.0 deletes the Gherkin
lane, so this repository went first: the nine `.feature` files are projected specs, `CritterStack.Specs` (the Bobcat
Gherkin runner with its own `Main`, which `dotnet test` silently skipped and CI had to run as its
own step) is gone, and `dotnet test --solution critterstack.slnx` runs everything. One spec project, `CritterStack.ProjectedSpecs`:
the host, Node Claims and the composed Event Model assertions (both Gherkin until 0.41.0), the specs that were always
C# (nested payloads, HTTP wire shapes, pure merges), and `RunConsoleHttpSpecs` (the composed run console's routes and
pages). The console fork's own spec project (`CritterStack.Console.Specs`) went with the fork in #5: the console's behaviour is
Bobcat's, specified in Bobcat. It states the MTP properties itself (the name does not end in `.Tests`), so `dotnet test`
runs it:

```bash
dotnet test --project src/CritterStack.ProjectedSpecs/
```

How a projected spec reads: a method name IS the scenario title, `[BobcatFeature]` names the
feature, and `[BobcatSpec(typeof(TheCommand))]` (or `[Fact]` + `[BobcatSlice]`) binds the slice.
The spec identity is `{Feature}/{method name with spaces}`, so punctuation a method name cannot
spell is gone from it, unless `[BobcatSpec(Name = "...")]` (Bobcat 0.50.0) states the scenario name
verbatim. The three Node Claims titles with an apostrophe or a dash in them do that, so their
identities are the ones the Gherkin feature had, and `EventModelSpecs` asserts the original. BOBCAT036
fails the build when two specs end up with one identity.

- **`CoordinationSpec`** is Bobcat core's `CritterStackSpec` (the store-only Given/When/Then vocabulary)
  over the shared host, plus `WhenReceived(command)`: the Wolverine act Bobcat core cannot have.
  It restates `[EventModelRole(SliceRole.Command, ...)]` because the generator reads the roles off
  the method a test calls, never what that method calls. That is what puts the command, aggregate,
  emitted events and read model on the Event Model, where the Gherkin type captures used to, and
  `CritterStackScenario` records the touched types for each run's evidence. `NodeClaimSpecs` rides
  it. Since Bobcat 1.0.0-rc.2 `CritterStackSpec` / `CritterStackScenario` ship in **WolverineFx.Bobcat** (bobcat#744,
  wolverine#5082, same namespaces), so `CritterStack.ProjectedSpecs` references it; no other project does. The critterstack app
  references Bobcat.Ui (the composed console) and Bobcat.EventModel (the board import, #6). Its WolverineFx floor moves every WolverineFx pin with it (7.0.0-rc.1
  with Bobcat 1.2.6, JasperFx 3.20.0, Fisher 2.0.0-rc.3). `BoardImport.CommandName` names critterstack in the import's headers
  (bobcat#894).
- **`StoreSpec`** is the older home-grown vocabulary (`GivenEvents` / `WhenReceived` /
  `ThenEventIsEmitted` / `ThenNoEvents` / `ThenCommandRefused`) as `[BobcatStep]` helpers, from
  before Bobcat shipped a projected store vocabulary. It diffs one named stream where `CoordinationSpec`
  reads the store's high-water mark, and its helpers stamp no roles. Prefer `CoordinationSpec` for new
  specs. Keep `StoreSpec`'s helpers non-generic: an interceptor cannot be generated for a generic
  helper, so the aggregate is a `Type` argument.
- One booted host for the assembly (`SpecHost`), an xUnit assembly fixture booted with Alba directly (Bobcat.Alba is
  deleted in 0.50.0), its event store reset before every test, so the assembly runs **serially**. The run registry and
  the Event Model store are NOT reset: a spec that ingests a run or pushes a half uses a fresh run id or source.
- `EventModelSpecs` assembles the "critterstack" model from the host's sources plus this assembly's own
  generated `BobcatEventModelSource`. A projected run attached to a console PUTs its spec half to
  `/api/event-model/{source}` once per run bracket (Bobcat 0.50.0, bobcat#488/#491; the producer
  was the Gherkin runner's before that). That publishing is Bobcat's behaviour now, tested there (the console fork's
  `SpecEventModelPublishingTests` went with it in #5).
- ⚠️ The spec host points `BOBCAT_MONITOR_DATA` at a temp folder: unset, every run a spec ingests lands in
  `~/.bobcat/monitor/runs` and the box's own critterstack replays it on its next start. (There is no plans folder any
  more, critterstack#43, so nothing seeds the box's real plans into the throwaway store.)

```bash
dotnet run --project src/CritterStack
```

```bash
cd src/CritterStack.FrontEnd && npm install && npm run dev
```

The frontend's checks, exactly as CI runs them:

```bash
cd src/CritterStack.FrontEnd && npx vue-tsc -b && npx vitest run
```

⚠️ **`vue-tsc -b`, never `vue-tsc --noEmit`.** The root `tsconfig.json` is `"files": []` with
references to the app, node and vitest configs, so `--noEmit` against it type-checks NOTHING and
passes. That is how main went red for five pushes (2026-10-02, from the run buttons on): the check
run by hand was vacuous, and CI's `-b` was not. The vitest config has `lib: []`, so a test reaches
the DOM through `@vue/test-utils` (stub `teleport` for a dialog), never through `document`.

**One target framework, `net11.0`** (`Directory.Build.props`, critterstack#77). critterstack#12 had both of the .NET 11 train's,
`net10.0;net11.0`; #77 dropped net10.0 because the HTTP endpoints return C# 15 unions, which need .NET 11 (Wolverine's union
handling is off on net10.0). So the global tool needs the .NET 11 runtime. `global.json` is still the train's: `10.0.100` rolling
forward to the latest major, and CI still installs `10.0.x` beside `11.0.x`, for the Nuke build project (`build/Build.csproj`,
net10.0). ⚠️ Under the 11 SDK
a Debug build of a Web SDK project registers a Blazor hot-reload module and dies in StaticWebAssets ("scoped css bundles do
not have matching endpoints: _framework/Microsoft.NET.Sdk.BlazorWeb.HotReload…"); `src/CritterStack` sets
`EnableHotReloadInRuntimeConfigDevFile=false`, as Wolverine's TracingTests do. There is no Blazor here.

**The front end's TypeScript is the TypeScript 6 alias**: `"typescript": "npm:@typescript/typescript6@~6.0.2"`. TypeScript 7
is the native compiler, and `vue-tsc` needs the JavaScript API that only the 6.x line has; the alias package is Microsoft's
own for exactly that.

Tests run on **Microsoft.Testing.Platform**, not VSTest — `Directory.Build.props` sets
`OutputType=Exe` + `UseMicrosoftTestingPlatformRunner` for any `*.Tests` project, so a new test
project cannot silently fall back. `global.json` puts `dotnet test` in the platform's own mode
(`"test": {"runner": "Microsoft.Testing.Platform"}`), which collects every project whose
`IsTestingPlatformApplication` is true (the xunit.v3 package sets it on every project that
references it). So the project or solution is named with an option and test-host options follow
directly, with no `--` separator. The old positional form fails with "Specifying a solution for
'dotnet test' should be via '--solution'", and `--filter "FullyQualifiedName~X"` is long gone:

```bash
dotnet test --solution critterstack.slnx
dotnet test --project src/CritterStack.Tests/ --filter-class "*PlanStatusTests"
```

**Versions that move together:** `xunit.v3` 4.0.2 on `Microsoft.Testing.Platform` 2.5.1, the pair
Bobcat.Xunit 0.60.0 builds against (bobcat#470). A 3.x `xunit.v3` beside a 2.x platform dies at run
time with a `TypeLoadException` on `IDataConsumer` from xUnit's auto-registered MSBuild extension,
which is why both sat at 3.2.2 / 1.9.1 until Bobcat moved. xUnit 4 also turned
`CollectionBehavior(DisableTestParallelization = true)` into a compile error; the two spec
assemblies say `[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]`. A
helper project that references the platform or xunit core without being a test host needs
`IsTestingPlatformApplication=false`, or `dotnet test` collects it (critterstack has none today).

## HTTP endpoints return C# unions (critterstack#77), and every refusal is one ProblemDetails (critterstack#90)

An endpoint that only turned a result into 200 / 400 / 403 / 404 / 409 returns a C# 15 union of its 200 record and ONE
`ProblemDetails` case, and Wolverine (7.0.0-rc.9+, wolverine#6266) writes each case as its own response: an unmarked case is a
200 written as JSON, a `ProblemDetails` case writes itself as `application/problem+json` with its own status, an `IResult` case
(`Created<T>`, `NoContent`) executes itself, and `default(TUnion)` is a 404. Since WolverineFx 7.1 several JSON cases may share a
status code (GH-6406), but nothing here needs it any more: every refusal is the one ProblemDetails.

**One error body** (Jeremy, critterstack#90): every refusal is built by `Refusals` (`Coordination/HttpOutcomes.cs`): `BadRequest`,
`NotFound`, `Conflict`, `Forbidden` (or `Of(status, errors)`), a ProblemDetails whose `errors` extension lists the reasons, `detail`
the reasons joined. A refusal that says more adds members with `.With(name, value)`: a claim's 409s (`ClaimRefusals.ClaimHeld` /
`SlotsHeld` / `PlanInvalid`, the old `ClaimConflict` split three ways, keeping `claimed`, `heldBy`, `heldUntil`, `held`, `reason`), the
progress routes' `v` (`ProgressRefusals`), a declaration's holder, plan-from-model's `slug` / `model` / `notes`. `Program.cs` registers
`AddProblemDetails(o => o.CustomizeProblemDetails = Refusals.AddErrors)`, so Wolverine's own problems (a body that is not JSON, a
query value that does not parse, a missing resource under `MissingResourceBody.ProblemDetails`) carry `errors` too, and
`LocalPersonRequest.Refused` (the local-request guard's 403 and the person routes') is the same shape. Readers take one shape:
`lib/refusal.ts` in the SPA (`refusalOf`, `refusalReasons`), `Refusals.ReasonIn(body)` on the command line, `Refusals.ErrorsOf`
in a test that reads a union's case. ⚠️ MCP tool answers are not HTTP refusals and keep their `{ error, errors }` JSON.

**Query values, headers and bodies are bound, never read by hand** (critterstack#89): a query value is a typed endpoint parameter
(`int? wait`, `bool? archived`, `string[]? tag`), so one that does not parse is Wolverine's 400 (the 7.0 default) rather than a
silent `TryParse` default; a header is `[FromHeader(Name = "Last-Event-ID")]`; a raw body (a plan's YAML, a hook payload, a tool's
`--json`) is `[RawBody] string`; a person's word is `string? by, string? reason, PersonWordRequest? body`, the body optional, through
`PersonWord.Of` (query first, then body). Files and redirects stay `IResult` (`RepositoryEndpoints.Icon`). The SSE stream is
`[StreamResponse(KeepAliveSeconds = 15)] IAsyncEnumerable<SseItem<string>>` (`SupervisorStreamEndpoint`, Wolverine 7.2's keep-alive,
wolverine#6548), in a class of its own so its `Validate` (the 400 for a cursor that is not one) runs for that route alone. A test that
calls an endpoint directly reads the case from `.Value`. No `[NotBody]` is needed on a service parameter (Wolverine 7 infers no
body from an interface or a registered concrete type), and none is left.

## Security — no authentication, so this machine only

critterstack is MIT and free: there is no licence gate, and nothing checks a key. What it does have is a server with
**no authentication** on its port, and any web page open in a browser on the box can send requests to
`localhost`. Four controls, all in `src/CritterStack/Security/`, are what stand in for a sign-in:

- **Loopback by default** (`ListenAddresses`). With nothing configured the host binds `http://localhost:5525`, so no
  other machine can reach it. `ListenAddressesTests` pins that no default
  address is reachable from another machine, and `LocalRequestGuardHttpSpecs` that the booted host asked for loopback.
- **Local requests only** (`LocalRequestGuard`, first in the pipeline in `Program.cs`). A request is local when it
  comes from a loopback address (or none, in process) and carries no `X-Forwarded-For` / `Forwarded` header: a
  reverse proxy on the box forwards for someone else. Anything else is a 403 naming the setting, on every route:
  the API, `/api/mcp`, the SignalR hub and the page.
- **Not a page in a browser here** (critterstack#45, in `LocalRequestGuard` on every route, `/api/mcp` and the hub included): a
  request whose `Origin` is not the server's own (`{scheme}://{host}`) is a 403, whatever its content type (a "simple" POST needs no
  preflight), and while `AllowRemoteRequests` is off so is a `Host` that is not a loopback name (`LocalPersonRequest.IsLoopbackName`,
  DNS rebinding). No `Origin` (MCP clients, curl, the CLI, `gate exec`) passes. The Vite dev proxy rewrites its own page's `Origin`,
  the websocket upgrade's too. `LocalRequestGuardHttpSpecs` and `LocalRequestGuardTests` name each refusal.
- **A person on this machine, on critterstack's own page** (`LocalPersonRequest`), for a route that starts or shapes a
  process here: `LocalRequestGuard.IsLocal`, a loopback `Host` (DNS rebinding), the page's `X-CritterStack-Person` header (a cross-origin
  page cannot send it without a CORS preflight, and critterstack configures no CORS) and, when the browser sends `Origin`,
  the server's own. Every person-only route asks (critterstack#91) through `[Middleware(typeof(PersonAtThisMachine))]`, whose `Before`
  answers `LocalPersonRequest.Refused`'s 403 ahead of any binding, the body included: the voice's switches (#53), may-cancel (#79),
  may-fail (#88), and every REST twin of a control the lead relays (allow-asserted, merge policy, accept-partial, done, re-verify,
  accept-stale, CI off, stand-in, a review's accept/reject/sign-off, clear-lead). `LocalPersonRequestTests` pins the check, and
  `PersonOnlyRouteHttpSpecs` pins the list (read off the attributes) and the 403 before a 400 on every route in it.

**Serving other machines is an explicit opt-in, in two steps**: an address they can reach (`ASPNETCORE_URLS`, or
a reverse proxy on the box) AND `CritterStack:AllowRemoteRequests=true` (`CritterStack__AllowRemoteRequests`). A wider address
alone serves nobody new, and startup says so (`ListenAddresses.Notice`); with both, startup warns that the server
is open with no authentication. ⚠️ Opting in never reaches `LocalPersonRequest`: a request from another machine is
never a person here (`a_server_told_to_serve_other_machines_never_takes_one_for_a_person_here`).

A new route that starts a process, or does anything else only a person at this machine should, carries
`[Middleware(typeof(PersonAtThisMachine))]` and goes into `PersonOnlyRouteHttpSpecs.PersonOnly`, whose first spec fails until it does. Everything else is covered by
the guard with no per-route code.

`GET /api/about` (`Hosting/AboutEndpoints.cs`: version, docs, release notes) is what the SPA's About dialog
(`components/AboutDialog.vue`, the topbar's ⓘ, `lib/about.ts`) reads, and what `critterstack setup`, `critterstack db-compact`
and `PackSmoke` ask to see whether a server answers. Docs links go through `lib/docs.ts` (`docsLink`, and
`pageDocs` for the topbar's Docs link per page).

## Architecture

### The core stance: observe, never own

critterstack is a **read model**. It never owns issue, PR, package, or test state — it folds
observations into projections. Two provenances, kept distinct on every event:

- **Observed** — emitted by pollers (GitHub, NuGet, Bobcat). Idempotent by construction:
  change-detection against the last-observed state, so a re-poll never appends a duplicate.
- **Asserted** — emitted by agents via MCP (claims, notes). Append-once by nature.

The dashboard can always answer *"does the plan believe this because GitHub said so or because
an agent said so."* Anything a poll can observe comes from the poll — a crashed agent's issue
must not render "in progress" forever.

**A plan is a work queue, and critterstack starts no agent session.** A person, or an agent supervising for
them, works it through the MCP tools and their REST twins: `next_ready_nodes` (or `/api/plans/ready`)
says what is free to take, `claim_node` / `report_node` / `release_node` hold and hand back a node,
`critterstack gate exec` / `gate run` prove a gate, and the `await_*` tools park on upstream. critterstack records
what it is told and observes the rest; it launches and steers nothing, and merges only a PR an agent asked it to (#39, below).

### Four pollers, one shape

`GitHubPoller`, `NuGetPoller`, `BobcatPoller` and `SessionPoller` are the same pattern: a client seam, an
`IObservationRecorder` they hand every observation to, and a `BackgroundService` sweeping on an
interval. The recorder sends each observation through Wolverine as a command
(`RecordGitHubObservation` etc.); `ObservationHandler` loads the current snapshot with
`[Entity]`, appends an event (`GitHubIssueObserved`, `PackageFeedObserved`, `PackagePinObserved`,
`BobcatRunsChanged`, `SpecEvidenceChanged`, `AgentSessionObserved`, `PublishBaselineCaptured`) only when something
changed, and answers whether it was news. Change detection lives in the handler so idempotency is a property of the
store, not of poller discipline. `InMemoryObservationRecorder` folds into a snapshot directly for
poller unit tests.

⚠️ **The two Bobcat events carry what changed, never the whole window** (after the
store reached 31.8 GB on one box). A running suite's progress is not a change (`BobcatRun.Settled`
drops it), `BobcatRunsChanged` is the runs added or changed plus the ids removed, and
`SpecEvidenceChanged` is only the verdicts that move the fold. `ObservationDeltaTests` pins the one
property that makes it safe: folding the changes gives back exactly what folding the whole window
did. The old `BobcatRunsObserved` / `SpecEvidenceObserved` still fold, for streams written before. ⚠️ **Spec evidence is Bobcat specs only** (#18): `BobcatPoller.Evidence` leaves out a forwarded plain test
(`BobcatScenario.Forwarded`: Bobcat.Ui's public `State` is set and `Feature` empty, since `WorkerPublished` is internal), and the
fold (`SpecEvidenceObservation.MergedWith`) drops any identity not shaped `{Feature}/{Scenario}` (`SpecVerdict.IsSpecIdentity`), which
is how a store written before sheds them: at its next recorded change and in the daily `Compacted<SpecEvidenceState>`. The compactor's
rebuild check compares `SpecEvidenceState.Pruned()`, so that difference is not a mismatch (`SpecEvidenceCompactionTests`).
⚠️ **A status read never loads the spec evidence document** (#18): `CritterStackObservationReader` takes it from `SpecEvidenceMemory`
(singleton), which reads the document ONCE (the stream's version first, so a change landing between is folded twice, never missed)
and on every read after folds only the events `bobcat/specs` gained past that version (`FetchStreamAsync(fromVersion:)`, usually
none), through `SpecEvidenceState`'s own `Apply`; a `Compacted<SpecEvidenceState>` that overtook it replaces it. A read sees what
the store holds when it asks, so #22's one derivation and the supervisor stream say nothing the store does not. Persisted shapes
are unchanged (the sweep's handler and the inline snapshot still write the document). A document written with no event
(`ObservationCompactor.AdoptRebuiltAsync`) is invisible to the stream, so the compactor calls `SpecEvidenceMemory.Forget()` when it
adopts `bobcat/specs` (offline `db-compact` has no memory to tell). `SpecEvidenceMemoryTests` counts loads
through `DocumentLoads` / `EventsFolded`.

**When the sweep cannot see GitHub it says so** (`GitHub/GitHubSweepHealth.cs`). With no `CritterStack:GitHubToken`,
`GITHUB_TOKEN` or `GH_TOKEN` the token is `gh auth token` (`CritterStack:GitHubTokenFromGh` false turns it off; the spec hosts do).
A spent rate limit (`GitHubRateLimit.SpentUntil`: GraphQL `RATE_LIMITED`, or 403/429 with no points left) pauses every sweep
until the reset, logged once; before, one server asked every 60s and logged 15,671 stack traces. A never-observed issue, pr
or consume node carries the reason (`ObservationStores.GitHubProblem`) instead of a bare `unknown`; one observed before keeps
its last observation. The reason is on the plan too (`PlanStatusView.GitHubProblem`, only for a plan with
issue, pr or consume nodes; the plan page's banner), and it also covers GitHub's secondary limit (a 403 saying so, points
left or not) and a sweep failing for any other reason, by repository and since its FIRST failure, cleared when that
repository answers (`GitHubSweepHealth.Failed` / `Answered(repo)`). Manual interdiction is not built (on the .NET 11 train), and a REST fallback was dropped (decided 2026-10-30): the sweep's cost fell far enough.

⚠️ **The sweep's GraphQL cost is the box's budget**. GitHub charges for every connection call a query COULD
need, so `annotations` inside 10 closing PRs × 50 contexts made bobcat's query cost 594 points (27 without), once a minute,
against 5,000 an hour shared with every `gh` call on the box. The sweep reads no annotations: `GitHubGraph.FailingCheckRunIds`
→ `AnnotationsQuery` (`nodes(ids:)`, ~1 point per hundred) for FAILING runs only, each once (a completed run never changes),
merged back by `WithAnnotations` so the parsers read one shape. A settled reference (closed, merged, missing) is read every
`SettledEvery` (15 min), an open one every sweep. The query asks `rateLimit`, and one costing over 100 is logged. Measure
a query change with `rateLimit(dryRun: true)` before shipping it.

**A PR's facts are split by how fast they move**. One GraphQL query reads them
all, and `PullRequestView` (`NodeStatusView.Prs`) is the ONE shape the card's PR line, the strip and the MCP
payloads read. Settled facts ride the stored observation (`ClosingPr` /
`GitHubObservation`: `Mergeable`, `Review`, `HeadSha`, `MergedAt`, `Base`, `Draft`): each moves at the pace
of a person or agent acting. ⚠️ GitHub answers mergeability `UNKNOWN` while it recomputes after a base move;
it parses to null and `GitHubObservation.KeepingKnownFacts` keeps the last answer (in the handler and the
cache), or every merge to main would append two events per open PR. What moves with each check
(`PullRequestLive`: counts, the failing checks' names, `mergeStateStatus`) is the sweep's memory, below.

**A PR's CI counts are memory only, for the same reason.** The GitHub sweep reads GitHub's own
tallies (`checkRunCountsByState` / `statusContextCountsByState`) in the query it already makes,
and `GitHubGraph.ParseCheckCounts` leaves them in the `CheckCountsCache` singleton, never on the
observation: a count that moves with every finished check would make every sweep news.
`NodeStatusView.CheckCounts` carries them (an issue's are the open PR its `Checks` came from); the
card shows `CI 3✓ 1✕ 2⟳ /6`, and the plan page polls every 20s rather than 60s while some PR's CI
is still running, since nothing pushes a count. `counts_never_change_what_is_observed` pins it.

**Observed streams are compacted; asserted ones never are**. Nothing derives from an
observation stream's history (status reads the inline snapshots), so `ObservationCompactor`
replaces it with one `Compacted<T>` event plus the newest N: daily in the server
(`ObservationRetentionService`, `CritterStack:ObservationHistoryEvents`, default 100) and offline with
`critterstack db-compact`, which also checks every stream rebuilds to its snapshot and runs `VACUUM`.
⚠️ **In batches of 25, never in one call**: a compaction fetches every event it replaces, and
`bobcat/specs` once held 22 GB. `ObservationCompactionMark` records how far each stream got, so a
pass starts there rather than walking up from version 1. The check after compacting covers every
observed stream and is not decoration: on this box's first run (30.5 GB → 16 MB) it caught
`bobcat/specs`, whose document had dropped 89 verdicts before #33 made its `Apply` merge.
Compacting cannot cause that, only reveal it; `--adopt-rebuilt` stores the rebuilt snapshot.
⚠️ Fisher 2 refuses to compact events an async shard has not processed, the `critterstack-live` subscription included
(`InvalidOperationException`, nothing compacted; Fisher's guide, "Stream compaction waits for async projections and
subscriptions"). The retention pass compacts events far older than the newest 100, long since processed, and a refusal is
logged and tried again at the next interval; a test that compacts what it has just recorded calls
`CritterStackHost.WaitForProjectionsAsync()` first.

⚠️ **The run sweep is coalesced and incremental** (#21; `RunObservationService`, `RunSweepCadence`, `RunBoardFold`): Bobcat.Ui
raises `RunsChanged` after every ingested batch (bobcat#887), so while batches arrive it sweeps at most once per
`CritterStack:RunObservationWindowSeconds` (3s), at once after a quiet window or when a change finished or orphaned a run
(`RunChanges.Finished` / `Orphaned`), and the 5-minute backstop stays. The service gathers the runs each change names and hands
them to `BobcatPoller.SweepAsync(touched, ct)`, which reads ONLY those runs and any the board gained, in one `ReadAll` that
also lists the board's ids (`LocalRunsClient.FetchBoardDeltaAsync`; a run ejected by hand or by the archive's age sweep raises
no event, and the id list is what drops it), and re-folds just their (identity, tag) keys in the kept `RunBoardFold`. ⚠️ It
still RECORDS the whole board's runs and evidence, exactly what a full sweep would (`RunBoardFoldTests` pin a 400-step sequence
against `BobcatPoller.Evidence` after every sweep), so the store and its events cannot tell the two apart. A tie between equally
late verdicts goes to the greater run id (`RunBoardFold.Beats`), in both, since a kept fold cannot know the registry's
dictionary order. The first sweep, the backstop's and the one after a sweep that failed read the whole board, so nothing the
events missed can drift. `BobcatPoller.RunsRead` is the counting seam. Recording is still per sweep: the handler loads the
evidence document each time (#18's writer-side note).

`BobcatPoller` is the newest. A `test-run-gate` node correlates to a Bobcat run by `BOBCAT_RUN_TAG` and reads its
verdict through `IBobcatRunsClient`: `LocalRunsClient` over the composed console's registry by default, or the
documented `GET /api/runs` wire shape (`BobcatRun`) from a remote console with `CritterStack:BobcatUrl`. Since #5 the app
references two Bobcat packages, `Bobcat.Ui` (the run console it composes) and, since #6, `Bobcat.EventModel` (the board
import's library), and nothing else of Bobcat's. The direction is
one-way and must stay so: Bobcat is MIT and never depends on critterstack.

Consequence worth knowing: a gate whose evidence source is unreachable renders **unknown**,
never "waiting". "No run yet" and "we cannot see whether there was a run" are different facts,
and only the first means the gate is genuinely outstanding.

### One port, 5525, and the run console is Bobcat's (critterstack#5)

critterstack binds **`http://localhost:5525`** alone (`CritterStackHostUrls.Coordination`, `ListenAddresses.Defaults`): its
pages, API and MCP and the **composed run console**, `Bobcat.Ui` (bobcat#871), on the address every Bobcat publisher
sends to by default. Runs arrive with no configuration; `gate exec` leaves `BOBCAT_MONITOR_URL` as the command inherited
it. 5526, the 5527 run receiver (`RunReceiver`, `CritterStack:RunReceiverUrl`, `CRITTERSTACK_RUN_RECEIVER_URL`),
`MonitorTargets` (the list `gate exec` composed) and its single-URL fallback for Bobcat 0.60.4 and earlier are gone.

- **Composition** (`Program.cs`): `opts.IncludeBobcatUi()` inside `UseWolverine` (discovery of Bobcat.Ui's endpoints and
  handlers, SignalR, and the ONE `WebSocketMessage` publish rule critterstack's own pushes ride: never repeat it),
  `AddBobcatUi(configuration, idleShutdown: false)` (the idle ceiling would stop the coordinator),
  `UseBobcatUiActivity()`, and the hub at `BobcatUiHost.HubRoute`. critterstack's own `CritterStack.SignalRBatchAccumulator`
  stays beside Bobcat.Ui's (same simple name, so Program.cs qualifies it): Bobcat.Ui's keeps only the latest notice per
  type, critterstack's keeps its `CritterStackEvent`s in order. Never call `UseBobcatUiSpa()` at the root (below).
- **Its stores are public, and critterstack layers on them**: `MonitorRunRegistry` (gates, `LocalRunsClient`, the run MCP
  tools, live progress, failing tests), `EventModelStore` (`EventModelHalves`: `GET /api/event-model/halves`, judged
  over `Models()`; `GET /api/event-model/models`, the page's model picker, #58), `IRepositoryIdentity`. critterstack's own beside it: `SpecOutcomes`, the Event Model tools' warnings
  (`Coordination/EventModel/ModelWarnings.cs`), the halves. Do not reach into Bobcat.Ui's internals: a missing member
  is a Bobcat issue.
- **Who ran a run** (Bobcat.Ui 1.2.9, bobcat#906): `AddBobcatUi`'s options overload sets `DescribeSession` to
  `Coordination/Sessions/RunSessionLinks.DescribeAsync` (the Agents page's name for the session, linked to `/agents/{id}`; a session
  never seen is left to Bobcat). A run that ran no tests is `RunVerdicts.Empty` ("no tests ran", amber) wherever critterstack gives
  a run a verdict, by the console's own rule. ⚠️ It never passes a gate (critterstack#59, decided 2026-12-03): an exact-tag run,
  a step's run or a unit run that ran no tests is `GateEvidence.Empty`, and the gate stays `waiting` with "no tests ran"
  (`a_run_that_ran_no_tests_never_passes_a_gate`); a red exit still fails it, and a green exec run with no Bobcat run in its
  window is unchanged.
- ⚠️ **Run settling is ON** (critterstack#60, decided 2026-12-03): since Bobcat.Ui 1.3 (bobcat#911) `AddBobcatUi` settles a finished
  run quiet for 30 seconds by default (`Monitor:SettleSeconds` or `BOBCAT_MONITOR_SETTLE_SECONDS`, which Bobcat reads itself, still wins;
  0 turns it off). A settled run keeps only `RunProjection.Outcomes`, and `ResidentScenarios` is NULL on it. So board-wide reads take
  `Outcomes` (`LocalRunsClient`, `GateFailures.From`, `SpecOutcomes.AcceptanceFailingCount` / `GroupOutcomes`, `flaky_ledger`,
  `slice_coverage`, every run summary) and one run's detail goes through `MonitorRunRegistry.ReadDetailAsync` (`run_status`,
  `failing_tests`, `failing_spec`, `export_run`, async). `LiveRunProgress.From` reads `ResidentScenarios` only for the stall check, on a
  run in flight. `RunSettlingTests` settles a run and compares everything read off it before and after.
- **Theory rows and acceptance counts are the projection's** since Bobcat.Ui 1.2.4 (bobcat#878):
  `ScenarioProjection.ParentSpecId` / `Lifecycle`, `RunProjection.AcceptanceFailing` / `DroppedEvents`. `SpecOutcomes.Group`
  folds rows under `ParentSpecId`; `SpecOutcomes.AcceptanceFailingCount` is the publisher's count, else the scenarios
  seen. (At 1.2.3 a stopgap, `RunRows`, kept them from the ingest stream; it is gone.)
- **Not served any more**: `GET /api/ingest/skipped` and the tolerant ingest receipt (Bobcat.Ui's ingest is strict: an
  unknown event kind is a 400 for the batch), and on `/api/runs/{id}` the fork's `parents` (`run_status` still lists
  them). Removing a half is Bobcat.Ui's own `DELETE /api/event-model/{source}?name=` now.
- **The SPA's wire types** (`src/messages/monitor-events.ts`) are generated from Bobcat.Ui's records by
  `CritterStack.Tests/Contracts/TypeScriptContracts.cs`; `TypeScriptContractTests` fails on drift and
  `CRITTERSTACK_WRITE_CONTRACTS=1 dotnet test --project src/CritterStack.Tests/ --filter-class "*TypeScriptContractTests"`
  writes them. Run it after moving the Bobcat.Ui pin. There is no C# mirror of Bobcat's wire any more.
- **Two pages, one origin** (`Hosting/ConsoleShell.cs`). critterstack's SPA owns the root, the Event Model page included
  (it draws the canvas). The console's pages (`/runs`, a run, a spec, `/runners/:id`) are Bobcat.Ui's embedded page,
  through its public `UseBobcatUiSpa` in a `MapWhen` branch, reshaped on the way out: Bobcat's dark class removed,
  `public/console-shell.css` (Bobcat's `--bc-*`/`--bm-*` tokens mapped onto CritterWatch's palette, Bobcat's `.bm-topbar`
  hidden) linked last, and critterstack's bar (`ConsoleShell.Bar`, plain links) first in the body. The bar carries App.vue's tabs
  (`ConsoleShellTests` reads App.vue to pin them), ⚑, You and ⓘ (#56), filled in by `/console-bar.js`: a second Vite entry
  (`src/consoleBar.ts`, fixed name in `vite.config.ts`; the count is `lib/consoleAlert.ts`) calling the SPA's own `buildNeedsHuman` / `alertItems`, actor and about code;
  its ⚑ links to `/?waiting=open`, which opens `NeedsHumanAlert`'s list. Its asset files are
  served by `UseConsoleAssets` after critterstack's own static files (Vite hashes every name). The SPA keeps the run
  routes by name and leaves for the console's page with a full load (`lib/runConsole.ts`); the dev server proxies
  `/runs`, `/runners` and `/assets` to the host. ⚠️ Bobcat.Ui offers no path base, route subset, shell or theme hook, so
  the reshape leans on its markup and token names; if they move the pages fall back to Bobcat's own look, never break.
- **`bobcat ui` and critterstack never share 5525.** A later `bobcat ui` finds a console on 5525 (critterstack answers
  Bobcat.Ui's `/api/ping`) and stands aside. A server start that finds 5525 taken says what holds it (another
  critterstack by `/api/about`, `bobcat ui` by `/api/ping`, else "neither") and exits 1, stopping nothing
  (`DefaultAddress`). It asks only when Kestrel will bind the default (`DefaultAddress.BindsSockets`): an Alba test host
  binds nothing and must never probe this box's 5525; nor do `codegen`, `describe` or `db-compact`.
- **Tests never bind 5525, 5526 or 5527**, and never probe them: a live critterstack or `bobcat ui` may own them.
  Use in-process hosts or a throwaway port; assert the default as a value (`ListenAddressesTests`).

### The fourth source is a filesystem

**Restored read-only by #17 (2026-11-30)**, after the cuts (#9) had removed it: `Coordination/Sessions` observes the Claude
Code sessions on the box again, so a person sees what agents are doing even outside a plan, and each session's Bobcat runs beside
it. It only reads: nothing here starts, stops or steers a session (the rule of thumb on #1). What the cuts put in its place stays
beside it, each spot decided:

- **Lead liveness** (`QuestionRouting.IsLive`, the one rule routing, relays, `lead_plan` and `ask_person`'s default read): the
  session probe's word when it sees the lead's session (running, idle, awaiting-input alive; stopped gone, however lately it
  called), else `LeadPresence` (heard from within ten minutes: a lead on another machine or in the cloud).
  `LeadPresenceTests` pins all four cases; `PlanLeadView` carries `HeardAt` and the probe's `State`.
- **Claim health is back as description** (`NodeStatusView.ClaimHealth`/`Reason`, the card's badge, the zoom). A claim is someone
  at work (`ClaimHealth.IsWorking`, and `lib/cardMotion.ts`' `claimIsWorking`) unless the probe sees it `stalled` or `orphaned`;
  an `unlinked` or cloud claim counts by its lease. That decides a plan's and a pill's `Live`, the card's spinner and whether a
  failure reads "failing — agent still on it". ⚠️ It decides nothing else: a stalled or orphaned claim still HOLDS its node (no
  ready badge, `claim_node` refused) and every machine resource and exclusive reservation until its lease runs out (the
  cuts' lease rule, kept: releasing early on an observation risks two heavy jobs if the probe is wrong).
- **`ClaimSession`** is the roster's correlated session, else the one the claimant named, as said.
- **Not restored: what a starting session was told** (`SessionContext`, `POST /api/agents/session-context`, the sixth hook). It
  printed a repository's ready work into a starting session, which steers it. Setup takes that hook out by its record, and
  `SetupTests.a_hook_never_tells_a_session_anything` pins that every hook only reports.
- ⚠️ **The session events' payloads are the pre-cut shapes again** (`AgentSessionObserved` carries an
  `AgentSessionObservation`, not plain JSON), so a store written before the cuts folds as it did. A snapshot document written
  while they folded to nothing holds no observation: `CritterStackObservationReader` skips one (no `SessionId`), and the next
  observation fills it. `EarlierStoreTests` stays green on the fixture, whose `AgentSessionObserved` holds only an id and a state.
- **Hook sidecars** live in `{claude config}/critterstack/hooks` (`HookSidecarDirectory.DirectoryName`). Settings: `CritterStack:ClaudeConfigPath`,
  `CritterStack:SessionPollSeconds`, `CritterStack:SessionActivitySeconds`.

**Built 2026-08-28.** `Coordination/Sessions` observes the Claude Code sessions on the box by
reading `~/.claude` — the only source that is a directory rather than a wire, and the only one
that can see the two supervision failures of 2026-08-10: **stopped-while-claiming-to-wait** (the
wait-trap) and **silent user-stop casualties**. It needs no cooperation from the agent, which is
the whole point — a crashed agent cannot report its own death.

`IClaudeSessionSource` is the seam; `ClaudeFileSessionSource` reads three things per sweep
(default 5s, `CritterStack:SessionPollSeconds`; root from `CritterStack:ClaudeConfigPath` → `CLAUDE_CONFIG_DIR`
→ `~/.claude`):

- `sessions/{pid}.json` — session id, cwd, pid, `procStart`, version, entrypoint, name, and
  Claude Code's own `status` (busy, idle, waiting, with a `waitingFor`).
- `projects/{encoded-cwd}/{sessionId}.jsonl` — the transcript, **tail only** (64 KB, memoised on
  length+mtime): branch, last activity, and the shape of the last turn.
- `{sessionId}/subagents/agent-*.meta.json` — Task runs in flight.

State is `running` / `idle` / `stopped` / `awaiting-input` / `unknown`.

**`awaiting-input` comes from the session file**: `status: "waiting"` with a `waitingFor`, confirmed live on Claude Code 2.1.314 as `permission prompt`. It needs no hook.
`dialog open` is a person using a menu, not blocked on one, and reads as whatever the transcript says
(`a_dialog_the_person_opened_is_never_awaiting_input`). `waitingFor` rides `AgentSessionObservation` into the claim's reason. Hooks stay as a fallback for an older
Claude Code (`HookSidecars.cs`), and `SessionEnd` is still the only source of `user-exited`: `HookAwareSessionSource` is the second
implementation of `IClaudeSessionSource` and a **decorator**, not a peer: what a hook knows is a
refinement of a session, not a second view of one, so the poller, the recorder and the roster still
see one source returning whole observations.

`critterstack setup` wires it (below); by hand it is a one-liner with no parsing because the sidecar is Claude
Code's own hook payload written verbatim:

```json
// ~/.claude/settings.json
{
  "hooks": {
    "Notification": [
      { "hooks": [ { "type": "command",
          "command": "mkdir -p ~/.claude/critterstack/hooks && cat > ~/.claude/critterstack/hooks/$CLAUDE_CODE_SESSION_ID.json" } ] }
    ],
    "SessionEnd": [
      { "hooks": [ { "type": "command",
          "command": "mkdir -p ~/.claude/critterstack/hooks && cat > ~/.claude/critterstack/hooks/$CLAUDE_CODE_SESSION_ID.json" } ] }
    ]
  }
}
```

With no hooks installed the directory is absent, the decorator is a pass-through, and the roster is
exactly what it was.

⚠️ **Every merge rule refuses a specific wrong answer, and each has a test named for the answer it
refuses** — `HookSidecarTests` for `Notification`, `CritterStack.ProjectedSpecs/SessionEndSpecs.cs` for `SessionEnd`.

On `Notification`:

- **A sidecar can never revive a stopped session.** Liveness is the process probe's, and a killed
  agent fires no closing hook, so its last `Notification` sidecar outlives it by days. Overlaying it
  would render a dead agent as alive and waiting — the exact failure this source exists to prevent,
  reached from the other direction, and indistinguishable on the roster from an agent that really is
  waiting.
- **Activity after the prompt means it was answered.** Without that check the state latches and every
  session ever prompted reads as awaiting input for the rest of its life. A permanently amber roster
  is one nobody reads, which is worse than never emitting the state.

On `SessionEnd`, where the trap is bigger than it looks:

⚠️ **`SessionEnd` does not mean the process ended.** Two of its five documented reasons —
`clear` and `resume` — fire in the middle of a session that carries straight on. Reading the event
name as "ended" would strike a working agent off the roster and free the node it is holding, so the
merge asks `SessionEndReasons.MeansTheProcessIsGone` rather than trusting the event.

- **A stop cause is never written onto a live session.** Only a session the probe has already found
  gone gets one — `unknown` does not either, because a cause for a session we cannot see is an
  invention. This is the liveness rule again, running the other way.
- **Activity after the hook means the hook is stale.** Nothing prunes the sidecar directory, so a
  file outlives the moment it describes, and a session that went on working past a `SessionEnd` is
  exactly what `clear` and `resume` look like from here.
- **Only `logout` and `prompt_input_exit` upgrade the cause.** `other` is Claude Code's catch-all
  and says nothing about how the process went; acting on a reason whose meaning has not been decided
  is how a vocabulary drifts.

Stop causes, and where each comes from:

| Cause | Source | Means |
|---|---|---|
| `user-interrupted` | transcript tail | it literally contains `[Request interrupted by user]` — the "silent" stop is not silent, just unread |
| `killed-mid-turn` | transcript tail | died with a tool call outstanding |
| `ended-idle` | transcript tail | gone, and not in the middle of anything. Note what it does NOT say: a tidy quit and a terminal closed between turns are the same sentence to the tail |
| `exited` | transcript's last record | it ran its exit path between turns: `cost-state` is written only by a graceful exit (checked: a SIGKILL, SIGTERM or SIGHUP leaves none, idle or mid-turn). Says the process ended itself, not who asked |
| `user-exited` | `SessionEnd` hook | a human closed it down. **The one cause no file can name** — files record what a session did, never that somebody chose to stop it, which is exactly why `ended-idle` above stays ambiguous without hooks |
| `unknown` | — | gone, with no readable transcript |

Four things that cost real time to get right, in `ClaudeSessionSource.cs` and `SessionPoller.cs`:

- **`procStart` is UTC; `Process.StartTime` is local.** Reading one as the other declares every
  live session on the box stopped — a systematic failure the tool cannot detect in itself, so
  `ProcessProbe.Matches` accepts either reading rather than being strict and wrong. The start-time
  check is not decoration: a killed session's file outlives its process and pids wrap, so a stale
  file on a recycled pid would render a long-dead agent as running.
- **A session's file goes at a graceful exit**. It stays after a kill, until something cleans it up. So the poller gives a gone session one sweep's grace (the
  exit's last records land around that moment, and a file being rewritten skips a sweep), then closes it with `IClaudeSessionSource.StopCauseOf`: the transcript,
  sharpened by a `SessionEnd` sidecar, since a closed session is no longer in `ReadAsync` for the decorator to refine. A cause already derived stands
  (`a_vanished_session_never_loses_a_cause_already_derived`): the vanish used to overwrite `killed-mid-turn` with `unknown`. Sessions closed before this keep their `unknown`.
- **What ended while critterstack was down is closed on the first sweep** (`SessionPoller.closeGhostsAsync`). `_lastSeen` is process memory, so a session gone across a
  restart stayed live in the store for good: 54 alive and 7 contested trees on a box with 11 and 2, and one holding a claim would never read orphaned. A declaration is left to its lease.
- **Change detection ignores `LastActivityAt` and `ObservedAt`** (`AgentSessionObservation.SameAs`).
  A running agent's transcript ticks on every tool call; if that were news the store would grow a
  row every few seconds for every open terminal. Transitions are the news. The cost is that
  `LastActivityAt` on the snapshot is as old as the last transition — it is informational, and
  nothing derives from it. The fresh reading is kept in MEMORY: `SessionPoller` hands it to the
  `SessionActivityCache` singleton (like `CheckCountsCache`), `ObservationStores.SessionActivity` carries it and
  `AgentSessionView.ActiveAt` is the newer of it and `LastActivityAt`, and the agent's last line of text (critterstack#66,
  `TranscriptTail.LastSaid`, first line cut to 160) rides the same cache as `AgentSessionView.LastSaid`: the poller records the observation
  WITHOUT it (`a_last_line_of_text_never_appends_an_agent_session_event`), and nothing decides on it;
  (`live_activity_is_never_older_than_the_last_transition`), so empty after a restart until the first sweep; the roster
  sorts on it. Nothing is appended (`a_tool_call_never_appends_an_agent_session_event`).

### The roster: what the fourth source is FOR

`AgentRoster.For(registry, stores)` is a pure derivation like `PlanStatus`, and everything
interesting in it is **cross-source** — a claim alone cannot be stalled, a session alone cannot be
orphaning anything. It answers "is anyone actually working this node right now", which the lease
never could.

- **Claim health** (`ClaimHealth`): `held` (session running) / `stalled` (session alive but idle —
  the wait-trap) / `orphaned` (session gone, carrying its stop cause as the reason) / `unknown` /
  `unlinked` (no session correlated — exactly today's behaviour, and it says so). It rides on
  `NodeStatusView.ClaimHealth` too, so the DAG shows it without a second page.
- **It never releases anything.** A stalled claim is still a claim: the lease is the mechanism,
  and quietly freeing a node because a session looked idle would be critterstack deciding something it
  observed. Marking is the whole intervention.
- **Tree ownership**: sessions grouped by the git root above their cwd. A worktree is its own
  root, so two agents in two worktrees of one repo are correctly not sharing — the distinction
  resource locking needed and never had. `Contested` = more than one live session in a tree;
  `NeedsCleanup` = a `.claude/worktrees` tree whose sessions are all gone and which is still on
  disk.

**Correlation has two strengths and says which it used.** `claim_node` / `report_node` take an
optional `session` (agents pass `$CLAUDE_CODE_SESSION_ID`), recorded on `NodeClaimed` /
`ClaimRenewed`; that is the strong link. Without it, a claim is matched to the single live session
whose repository matches the node's — reported as inferred. "Repository" there is the session's
canonical `owner/name` from its checkout's git remote; the folder-name `Project` is only
the fallback for a session whose remote could not be read. **Ambiguity refuses to guess**: two
live sessions on one repository leaves the claim `unlinked`, and that ambiguity is itself a
contested tree the roster surfaces.

**Per plan**: `PlanStatusView.Live` is true only when one of the plan's claims is
`held` — a stalled or orphaned claim never spins — and `LastActivityAt` is the latest of the
plan's edit, its nodes' own `ObservedAt` (each is about that node alone: a gate's is its
correlated run, so someone else's suite moves nothing), and its claims' `NodeClaim.ActivityAt()`,
releases included. The plans list sorts on it and `lib/planActivity.ts` groups each plan's claims
into agents by session, worst health first; `PlanAgents.vue` renders them on the list and the
plan page.

Read surface: `GET /api/agents`, `GET /api/agents/{sessionId}` (session id is a first-class key —
the deep-link target issue #11 builds the UI route over), and the `agent_roster` MCP tool.

**Declarations are the only way off the box.** Every observed input above is local by
construction (files in `~/.claude`, a pid on this machine), so an agent on another machine, or a
non-Claude agent, can only be seen if it pushes. `declare_agent` / `report_activity` /
`depart_agent` (and REST twins under `/api/agents/{sessionId}/`) append ASSERTED
events to `declaration/{sessionId}`, folded into an inline `AgentDeclaration`: leased (default 10
minutes, liveness `ExpiresAt > now` at read time), with a heartbeat inside the lease's first half
appending nothing. `AgentDeclarations.Merge` joins them into the session cache once, in
`CritterStackObservationReader`, so the roster, claim health and correlation all see one list:

- ⚠️ **A declaration never overrules the probe — either way.** Where both exist the observation is
  kept whole; the declaration contributes intent and activity only (`AgentSessionView.Declaration`).
  `AgentDeclarationMergeTests.a_declaration_never_revives_a_session_the_probe_found_stopped` is the
  test named for the refused answer, and its mirror pins that a lapsed declaration cannot stop a
  running session.
- **A declaration nothing observes is its own roster entry**, `Provenance = declared`, running while
  its lease holds and then stopped as `departed` or `lapsed`, so it ages out by construction.
- **A path is only an identity on its own machine**: a remote declaration's tree is
  `{host}:{cwd}`, so two agents in `/code/wolverine` on two boxes are not a contested tree; one
  declared from THIS box keeps its plain path, so a real contest is still seen.

### Plan model

**Plans are event streams in the store** (decided 2026-08-21, issue #5) — one per plan
(`plan/{slug}`), fine-grained events with `By`/`At` on each (`Coordination/Plans/PlanEvents.cs`),
folded into a `PlanRecord` snapshot whose `ToDocument()` is the `PlanDocument` everything
downstream always consumed. **Every planning step is a command** (`Coordination/Plans/PlanHandler.cs`:
create/change-header/add-node/change-node/remove-node/link/unlink/bind/archive/import), sent
identically by the MCP tools and the REST endpoints (`PlanEndpoints`), decided under
`[WriteModel]`, validated with the parser's own rules (`PlanParser.BuildNode` /
`ValidateEdges` / `SortByDependencies`) before anything is appended. ⚠️ **An authoring MCP tool answers with a short ack**
(critterstack#75, `PlanTools.relay`): `changed`, `eventsRecorded`, `warnings`, `PlanViews.Header` under `plan` (slug, version,
node count), the `nodes` it touched (`PlanCommandResult.Touched`, from the appended events, plus the node the call named) and
the ids it `removed`; `includePlan: true` is the whole `PlanDetail`. A 70-node plan's answer was 125 KB
(`adding_a_node_to_a_seventy_node_plan_answers_in_a_few_kilobytes`). The REST twins still answer `PlanDetail`. **Nobody edits YAML by
hand**: it is an import/export format only — `import_plan` / `PUT /api/plans/{slug}` diff a
document into the existing plan, and `export_plan` / `GET /api/plans/{slug}/export` (`PlanParser.Export`, the plan page's YAML view) write one back out. ⚠️ The export's contract is
that importing it into the plan it came from appends NOTHING (`PlanExportTests`): it writes the
stored colour, leaves out what `BuildNode` would only default back in, and writes nothing
time-dependent, so a field added to `PlanNode` must reach `ToSpec` or that test goes red. ⚠️ **There is no plans folder**
(critterstack#43, decided 2026-12-03): a plan is edited only through the MCP tools or `critterstack plan`
(`Hosting/PlanCommand.cs`, answered before any host, over the REST routes; each write answers `eventsRecorded` and
`warnings`), and a file reaches the store only through `plan import` / `import_plan` / `PUT`. `PlanFileImportService`,
`PlanImporter`, `CritterStack:PlansPath` and `POST /api/plans/rescan` are gone, and `ImportPlan.SeedOnly` with them (decided
2026-12-03): an import always changes the plan it names. A document that leaves a node's `merge` out keeps the
policy the node has (critterstack#35, `PlanDocument.MergeUnstated`, a warning per node kept). `NuGetFeeds` never caches
a miss: a feed configured after startup resolves on the next sweep. A declared `color:` in a document is the
author's word and is honored, never remapped (issue #20). The agent work loop has REST twins
beside the MCP tools (issue #19, `ClaimEndpoints`): `GET /api/plans/ready` and `POST
/api/plans/{slug}/nodes/{id}/claim|report|release`. `IPlanReader` loads
the active plans as a `PlanRegistry` snapshot per request; `PlanHistory` reads a plan's stream, and
`PlanTimeline` (`GET /api/plans/{slug}/timeline`, the plan page's Activity, 2026-10-15) joins it with each
node's claim, gate and GitHub streams into one newest-first list, a line per change naming its node, who
(with the session for a claim) and whether it was asserted or observed. Only news: a renewal is a line when
its note changed, a GitHub sweep only for what moved. Pure in `PlanTimeline.Build`; the page falls back to
`/history` on a server without it. Since #16 it also carries a claim's declared steps and each step report (asserted), and a
Bobcat run tagged for a node (`source: run`, observed, with `Run`): a start and a finish line read off the `bobcat/runs`
observation stream (`BobcatRunsChanged`, a `Compacted<BobcatRunsState>` being a baseline that says nothing), so the lines
outlive the console's window. Progress is never a line: the page lays the runs store's live count beside a run's line.
Archiving removes a plan from the active set and keeps its stream. **Purging** (`PlanPurger`, `POST /api/plans/{slug}/purge`, the plans page's archived list) deletes an ARCHIVED
plan's stream, claim streams and baselines with their documents, after exporting its YAML to
`CritterStack:PurgedPath`. People only, no MCP tool; refused while an active plan depends on it. The seam has
no stream delete, so `IStreamPurger` is a critterstack seam with Fisher's `TombstoneStream` in `Persistence/`.
The purge still stores a `PurgedPlan` document (slug, title, by, when, export path), so stores written before load as they did;
since `SeedOnly` went nothing refuses on it, and an import of the slug makes the plan anew.

**Dependencies cross plans** (decided 2026-08-21): `depends_on` is a bare id or a qualified
`plan/node` reference to a node another plan owns (`PlanRefs`). `PlanStatus.ForAll` derives every
active plan in one global order; `For` is its single-plan projection. Each `NodeStatusView` carries
`Plan`/`Color` (its home plan) and `Unblocks`/`UnblocksPlans` (leverage — transitive dependents
across plans); a `PlanStatusView` carries `Borrowed` (other plans' nodes it depends on, drawn as
ghost cards). `PlanHandler` validates qualified refs against the other active plans — existence,
cross-plan cycles, and a borrowed node cannot be removed from under its dependents. Every plan has
a server-assigned colour (`PlanColors`, stored on `PlanCreated`/`PlanHeaderChanged`); the
cross-plan ready board (`ReadyBoardView`, `/`) is the landing page, derived client-side from the
pushed statuses (`lib/readyBoard.ts`). Its **"needs a human" strip** (`lib/needsHuman.ts`) lists what waits on a person: agents
blocked on a permission prompt (the roster, polled), questions for a person, stalled claims, partial work, a person's
nodes, and open PRs under `manual-review` (an issue's open closing PR
links to the PR itself; `merge-on-green` is left out, since no person is asked to review it).
`NodeStatusView.Merge` carries the policy. ⚠️ **A PR is a person's merge only once it is ready for review** (critterstack#61, decided
2026-12-03): `PullRequestView.ReadyForReview` (open, not a draft, no conflicts, CI not failing; running is fine) gates `NodeNeeds.Merge`
(`PlanNeeds.toMerge`), so the cards, the panel, ⚑, the strip (which reads `node.needs`) and the supervisor stream agree; before it the
stance is `broken` or `moving`. ⚠️ An issue or pr node with an open PR is never `Ready` (`PlanStatus.ForAll`): it waits on the PR, so
`next_ready_nodes`, the Table, the cards and the board's **Ready now** leave it out, and the board lists it under **Merging**
(`lib/readyBoard.ts` `mergingRows`, one row per PR). Ready now also leaves out a person's step: it is listed once, under Needs a human,
and a stalled plan's box on the board points there. A merge line leads with the PR's own title (`PullRequestView.Title`, sweep memory
from `PullRequestLive.Title`, never stored). `MergeOrder` walks through an upstream whose open PR is the node's own (#63,
`a_merge_is_never_ordered_after_its_own_pr`). The link/unlink endpoints take the dependency in the
body/query — a slash in a path segment does not survive routing.

Node kinds: `issue`, `pr`, `publish`, `consume`, `test-run-gate`, `slice`, `review`, `person`. Publish/consume are
not NuGet-only: `feed: npmjs.org` makes a publish node read the npm registry through
the same `INuGetFeed` seam (`NpmRegistryFeed`, which unions what it has seen so a stale CDN read
never retracts a version), and a consume node's `manifest:` names the pin file — a `package.json`
pins the floor of its range, anything else is read as MSBuild XML.

**A gate's own evidence** (`Coordination/Gates/`). A suite that reports to no Bobcat
monitor is run through `critterstack gate exec [<plan>/<node>] [--step] -- <command>`, answered in
`Program.cs` BEFORE any host is built (it wraps every gate command, so it is a process and two HTTP
posts, ~0.1s). It appends OBSERVED `GateRunStarted` / `GateRunFinished` to `gate/{plan}/{node}`,
reads the gate from `BOBCAT_RUN_TAG` by default, records its OWN pid and start time on `GateRunStarted`
(the wrapper waits on the command, so it dies with the agent that ran it), and ⚠️ never fails the command: an unreachable or
refusing critterstack is said on stderr and the exit code stands. `report_gate_result` (MCP) and its REST
twin append an ASSERTED `GateResultAsserted`, which decides the gate only where a person allowed it
(`GateAssertionsAllowed` on the plan stream, `POST /api/plans/{slug}/nodes/{id}/allow-asserted`, the
card's button). That grant is a person's, over MCP only as the lead's relay (an agent could otherwise
allow itself), cleared when the node changes, never exported. A started run with no finish whose exec process is gone on THIS machine (`GateRunLiveness`, probed once per
load by `CritterStackObservationReader` and folded on as the unstored `GateRun.Gone`) is abandoned at once, not after
`RunStaleAfter` (6h): a killed agent used to leave its gate "running", and a running gate is never ready. A run
on another host, or recorded before pids were, is never called gone. Precedence in `PlanStatus.gateNode`, for a
gate with no steps: a Bobcat run under the tag, then exec, then an allowed assertion; `NodeStatusView.Evidence` says
which. `GateEvidenceTests.an_asserted_result_never_turns_a_gate_done_unless_a_person_allowed_it` and
`a_green_gate_exec_run_never_outvotes_a_red_bobcat_run` are named for the refused answers. ⚠️ With steps declared
the steps ARE the verdict: a run under the bare `{plan}/{node}` tag names no step, so it is said on the
detail ("names no step and decides nothing") and never decides the gate, and within a step the NEWER of its Bobcat
run and its exec run decides (`GateEvidence.resolve`, by start time; a tie is the Bobcat run's, which is the
`gate exec --step` wrapper's own case, since the suite it launches starts after its record).
`GateStepsTests.a_bobcat_run_under_the_bare_gate_tag_never_decides_a_gate_that_declares_steps` and
`a_newer_gate_exec_pass_outranks_an_older_failed_bobcat_run_on_the_same_step` pin both. ⚠️ A Bobcat run that started
INSIDE an exec run's window is that attempt's, never newer (`./build.sh LocalGate` exited 255 after the sample
suites it ran published green under the step's tag, and only the newest is kept): the exec run's exit code decides, red fails
the step and an unfinished one keeps it running (`a_red_exec_run_never_passes_its_step_on_a_green_bobcat_run_it_launched`).
It says what it recorded: `critterstack: step http for {plan}/{node} is running (run 7f3a…) — it has no result until this
prints its exit code` on stderr at the start and `… finished: failed (exit 1) after 7s, exit code 1 — recorded` at the end, or `NOT
recorded` after the reason. ⚠️ Never a start line that reads like a pass (a worker read "recorded step CommitGate" as one,
reported and exited 534 tests into 3054): a `report_node` or `release_node` while a gate run of the node is still going answers
`gateRunning` (`GateEvidence.StillRunning`): wait for the exit code in the foreground.
The finish carries the wrapper's duration and the last 1 KB of the command's output, BOTH streams
(`GateOutput`; MSBuild writes its errors to stdout, so a build that died before any test ran leaves
stderr empty), which `GateRun.DescribeExit` turns into `exited 1 after 7s: …error NETSDK1005…` on the
detail, the step chip and the Activity. Description, never evidence:
`GateEvidenceTests.the_output_tail_never_decides_a_gate`. A failed card whose claim is `held` reads
`failing` ("agent still on it") with no ready badge (`lib/cardMotion.ts`): presentation only.

**What a plan needs from a person** (`Plans/PlanNeeds.cs`): every action a person owes a plan, grouped, on `PlanStatusView.Needs` and pure over the status, so it cannot disagree with the
cards and a lead agent reads the same answer. `Stalled` is work waiting and nothing running, a banner on the plan page and the ready board: a plan of calm `waiting` cards hid exactly that on
`critterwatch-1-2`. Its headline says which: `StalledHeadline` when a person owes something, `UnclaimedHeadline` when ready work waits only for an agent to claim it. A consume whose publish shipped carries `NodeStatusView.BumpDue` and says "has shipped: bump this pin" rather than "waiting for", which read as a healthy wait.

**Every card is in one of five classes, and a waiting card names its root blocker** (`Plans/NodeStances.cs`, pure, stamped LAST in
`PlanStatus.ForAll` over every per-plan rewrite): `NodeStatusView.Stance` is `you` / `broken` / `held` / `moving` / `waiting` with `StanceWhy` in a few
words, in that precedence after one exception: an agent on it with a healthy claim reads `moving` even with red CI (`lib/cardMotion.ts`'s "agent still on
it"). ⚠️ `you` is exactly `Needs` non-empty, on a done node too (a diamond on a done pin), so a card cannot disagree with the panel
(`a_cards_stance_never_disagrees_with_the_needs_panel`); review findings are a need (`NodeNeeds.Findings`) for that reason. A stalled or orphaned claim is
`broken`, as is an `unknown` issue, pr or consume while the GitHub sweep fails.
A waiting card that is not ready walks upstream, across plans, to the frontier (a node that is `you`, `broken` or `held`, or whose own dependencies are
done) and carries it as `BlockedBy` (at most five, `BlockedByTotal`), spelled as its plan would reference it; the card leads its detail with
`waits on p0-sdk (✋ an issue to bind)` (`lib/stances.ts`). `Holds` is how many not-done nodes wait on a `you` / `broken` / `held` node, and `PlanNeeds`
ranks each group's items by it before `MaxItems` cuts the list (`PlanNeedItem.Holds`, "unblocks N"). Refused answer:
`a_waiting_card_never_hides_what_it_is_ultimately_waiting_on`. The lens over it is #234.

**A consume is measured against the newest release, and a diamond is said** (nov-5: Polecat took JasperFx 2.100.1 while Wolverine's card, linked to the
2.100.0 publish, read done). Its target is the newest REAL release any publish of its package shipped in its plan or a plan it borrows from (read before the walk, so
an unlinked publish counts), within the linked release's major, and never for a node a rehearsal feeds (the replay moves it). `NuGet/VersionSkew.cs` is pure: repository R
takes Q, Q's repository pins P at b, R pins P below b → a sentence on R's pin of P (`NodeStatusView.VersionSkew`, need `align`, "Align a version"), from the plan's own
consume pins only, never a status change (`a_repository_pinning_a_package_below_what_one_of_its_upstream_releases_needs_is_never_silent`).

**A node says its repository and what it needs**: `NodeStatusView.Repository` is `RepositoryAttribution.ForPlan`, spelled as its pill (`For` hands back the node's own spelling, and case never splits a repository), and `pills()` counts from it, so a card and a pill cannot disagree. `NodeStatusView.Needs` is `PlanNeeds.Of`: `For`'s own predicates, one node at a time, on borrowed nodes too. ⚠️ Filter on it, never on `PlanNeedsView`, whose `Items` stop at `MaxItems` (`a_node_keeps_its_need_past_the_panels_max_items`), and never on `merge:`, which is the default: the need is an open PR under it (`an_issue_with_no_open_pr_never_owes_a_merge_under_manual_review`).

**A ready node says whether it is free to take** (`Plans/NodeLaunch.cs`). `NodeStatusView.Launch` is `NodeLaunches.For`, pure,
on a ready node of a kind an agent works (issue, slice, test-run-gate, review) with nobody on it, not kept for a person:
`next` (nothing holds it). An issue that is not bound yet gets none: its `bind` need explains it. `PlanStatus.ForAll` then says what else holds it:
`machine-resource` and `exclusive`. `plan_status`, `next_ready_nodes`, `/api/plans/ready`, the zoom's readiness
sentence and the card's badge all read it. `NodeLaunchTests` pins the rule. A `next` node's stance is `waiting`, "ready for an agent to
claim": nothing in the server starts work, so a plan is worked by whoever reads this and claims.

**There is no go-ahead** (critterstack#41, decided 2026-12-03): it was a person's permission for an agent to take an issue node, launch
control, and critterstack neither launches nor steers agents. `NodeApprovedForAgents` / `NodeApprovalWithdrawn` still fold, and still
`touch` the plan (version, last change) so a stored snapshot is still its stream's fold (`EarlierStoreTests`), and record nothing; no
route, tool, field, launch, need or stance says go-ahead (`PersonControlsTests.no_tool_route_launch_or_need_offers_a_go_ahead`). An unbound
ready issue owes a `bind` need. A `NodeBound` with `Realized` (from earlier versions, which let agents create a plan's issues) still folds;
nothing writes one now.

**A PR attaches to its node however its body is worded** (design #248 case 1.6): the sweep finds a node's PRs only through
GitHub's closing keywords, so wolverine#5475 ("Part of #n") sat green for two hours with nothing tying it to its node. `report_node`'s
`pr` (MCP and REST, holder only, after the claim check) and `POST .../nodes/{id}/linked-pr` (REST, for a PR its holder did not report) send `LinkNodePr`, appending
`NodePrLinked` to the plan stream (`PlanRecord.LinkedPrs`, issue nodes only, the node's own repository, cleared by a rebind, never exported).
`GitHubPoller.CollectReferences` observes it like a pr node's and `PlanStatus.withLinkedPrs` adds it to `Prs` / `OpenPrs` (an open one makes an
open issue `pr-open`), so the card and the merge policy read it like a closing PR. ⚠️ It never closes the node
(`a_linked_pr_never_closes_its_node`): the issue closing does, or `leftOut` holds it as partial.

**A partial is held** (`Claims/NodeClaim.cs` `ScopeReport`): `Fixes #n` closes an issue whatever a PR delivered, and three green PRs in one night closed issues they only partly did.
`report_node`'s `leftOut` (`ClaimScopeReported` on the claim stream, outliving the claim; `[]` clears) makes an issue node `partial` with no live claim, even with its issue closed: not ready, not done, so
its dependents wait. ⚠️ A worker's word can only hold a node back, never finish one. A person accepts
(`POST .../nodes/{id}/accept-partial`, `NodePartialAccepted`, MCP only as the lead's relay, never exported): the node counts as done with the gap still said, and a report newer than the accept holds it
again. A person sends an acceptance back (`DELETE .../accept-partial`, `NodePartialAcceptWithdrawn`, the card's "send back" on
`NodeStatusView.PartialAccepted`): the node reads `partial` again (`a_withdrawn_acceptance_never_leaves_the_node_counting_as_done`). The PR body is not parsed.

**Landing** (design #248 case 1.5, `Plans/Landing.cs`, pure): an issue node that reads done (issue closed some other way, or a partial accepted) while
a closing PR is still open carries `NodeStatusView.Landing = { Pr }`. Its own `Status` stays `done` (the card says `done · landing #790`); what its DEPENDENTS read
does not: `Landing.Done` is what `doneKeys` (readiness, `Unmet`), `NodeStances`' blocker walk and holds, `await_dependencies` and the zoom's readiness sentence take as
done, so a landing node is a frontier with a stance (`you` under manual review, else `moving` "landing #790") until the PR merges or a person closes it
(`a_node_with_an_open_pr_never_counts_as_done_for_its_dependents`, `an_accepted_partial_with_its_pr_open_never_releases_its_dependents`).
`pills()` still counts it done.

**Merge order** (design #248 case 1.5, `Plans/MergeOrder.cs`, pure, stamped in `PlanStatus.ForAll` after the stances): under manual review nothing stops a
person merging out of order on GitHub (weasel#792 merged ahead of weasel#790 and made the TFM move conflict), so critterstack says the order. Every node owing a `merge`
need carries `NodeStatusView.MergeOrder` (`Rank` in its plan, `After`, `Words`): `After` is the nearest upstream nodes, in any plan, with an open PR (`MergeOrder.OpenPr`:
not `Landing.Done`, so a landing node or a not-done one), walking through a not-done node with none and stopping at a done one. The rank is the depth under open PRs
(never graph depth: a merge with nothing open above it can go now), then `RepositoryOrder.For`, then `Holds`, then document order. `PlanNeeds` sorts the merge
group by it before `MaxItems` and carries `Words` as `PlanNeedItem.After` (`after #790 (weasel-tfm): this depends on it`; another repository's PR is named
`JasperFx/jasperfx#1157`). The SPA only renders it (`lib/mergeOrder.ts`): the panel's line, the card's line beneath its open PR's line (`PrLines`' `after`, amber, one more PR line in
`cardHeight`; critterstack#64 made the card say a PR once, so the card has no PR action badge), the table's needs cell and
the strip (`needsHuman.ts` sorts a plan's reviews by the rank). Refused answers: `a_dependents_merge_is_never_offered_ahead_of_its_upstreams_open_pr`,
`a_merge_naming_no_open_upstream_carries_no_after_line`. The table keeps the board's reading order, which is upstream first by band and column.

**A node a person does** (`Plans/PersonControls.cs` `PersonNode`): `assignee: person` on a node of a kind an agent works, or `kind: person` with no repository.
`next_ready_nodes` and `/api/plans/ready` leave it out, and `claim_node` refuses it; `NodeStatusView.ForPerson` carries the answer. Ready, it is a `person`
item in the needs-a-human strip. ⚠️ Only a person's node can be marked done (`POST|DELETE .../nodes/{id}/done`, `NodeMarkedDone`, MCP only as the lead's relay, never exported):
`only_a_persons_node_can_be_marked_done`, because every other node is done by evidence. An agent's replace can't take `assignee: person` off (`PlanHandler.AgentTakesPersonNode`).

**A plan says nothing about starting a session** (critterstack#42, decided 2026-12-03). `skills:` and `model:` (plan and node) and a
node's `agent: cloud` told whoever started a session how to; critterstack starts none, so they are gone from `PlanNode`, `PlanDocument`,
the status, the tools and `critterstack setup` (no `GET /api/plans/skills`). A document that still says them imports: `NodeSpec` /
`PlanDto` keep the keys, `PlanParser.IgnoredKeys` warns per key, and the export writes none, so `PlanExportTests` holds.
`PlanWorkersDeclared` still folds and touches the plan, recording nothing. The node view's start command and the Agents page's resume
command are gone too. A claim `where: cloud` with its session `link` stays: it only says where its holder runs.

pushed statuses (`lib/readyBoard.ts`). Its **"needs a human" strip** (`lib/needsHuman.ts`) lists what waits on a person: questions for a person, partial work, a person's
nodes, and open PRs under `manual-review` (an issue's open closing PR
links to the PR itself; `merge-on-green` is left out, since no person is asked to review it).
every plan is refused as `Held`, a ready node's `Launch` says `exclusive`, and `PlanStatusView.Reservation` carries it. ⚠️ A node that is merely ready reserves nothing, so a forgotten
exclusive node can never freeze the box. While any exclusive node exists every fresh claim appends to `slots/machine` (`Claims/MachineSlots.cs`), so an exclusive claim and a rival cannot
both read an empty machine (`ExclusiveNodeRaceTests`). ⚠️ Running work is never stopped, and `gate exec` is never refused: its start answer carries `reserved`, which it says on stderr.

**CI off on purpose, per repository** (`RepositoryCiModeSet`, `Repositories/RepositoryEvents.cs` `CiOffView`): a person turns a repository's CI off (the band header's CI toggle,
`POST|DELETE /api/repositories/{owner}/{name}/ci-off?reason=`; MCP only as the lead's relay, `CiModeTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_ci_off`), so the Actions queue gates only a release.
`NodeStatusView.CiOff` (issue and pr nodes) carries it with the repository's commit gate and its `scope` hint (`declare_repository_gate`'s markdown for running only what a change needs): whoever
works the node proves the change locally, scoped, instead of waiting for checks. The card's PR line says `CI off` where it would say nothing.
⚠️ **A conflict resolution is said**: a head observed while the PR's last stored `Mergeable` was `conflicting` is `ClosingPr.ResolvedAt` / `GitHubObservation.ResolvedAt`,
worked out by `KeepingKnownFacts` from the previous observation and STORED, never memory: it is a transition no single sweep sees, a restart must not forget it, and it moves only with a new
head, which is news anyway. `PullRequestView.ResolvedUntested` is stamped in `PlanStatus` only under CI off, until `LocalGates.PassedOn` (the commit gate's latest run, exit 0, clean, on the
head, ANY command, so a scoped run counts), and the PR line says `resolved at 1a2b3c4, not tested`. CI on changes nothing (`ConflictResolutionStatusTests`).

**Checks that may be cancelled** (critterstack#44, `GitHub/PullRequestView.cs` `MayCancelChecks`, `CheckMayCancelSet` on the repository stream,
`RepositoryRecord.MayCancelChecks`): a person's word (`POST|DELETE /api/repositories/{owner}/{name}/may-cancel?check=`, the Repositories page; MCP only as
the lead's relay `set_check_may_cancel`) that a check may end `cancelled` / `timed_out` without blocking a merge, `*` a wildcard. `PlanStatus` stamps
`PullRequestView.WithMayCancel` before anything reads CI: every failed check tolerated makes `Checks` `success` (`pending` while a check runs),
GitHub's word kept in `ObservedChecks`, the tolerated ones in `MayCancel`, and the node's `Checks` re-ranked. `SupervisorFacts.checksOf` reads the
same rule, so `checks-passed` means it too. ⚠️ A check that FAILED never passes (`a_check_that_failed_never_passes_because_it_may_be_cancelled`),
and failed checks are the sweep's memory: until the first sweep after a restart, GitHub's word stands (a second `checks-passed` can follow).
**Checks that may fail** (critterstack#88, `MayFailChecks`, `CheckMayFailSet`, `RepositoryRecord.MayFailChecks`, `POST|DELETE .../may-fail?check=`,
the lead's `set_check_may_fail`): the same, for a check that may end any way at all (a `continue-on-error` job, Marten's runtime-async watch).
`PullRequestView.WithTolerated` reads both lists (`MayFail` beside `MayCancel`; a check on both counts as may-fail), and `GitHubPoller` sets the
may-fail checks aside (`MayFailChecks.Read`) BEFORE `RecordBase`, so the default branch is not red on one, and no merge is named for breaking it.
**Local gates stand in for CI** (`Gates/LocalGates.cs`): a repository gate declared with a `role` (`commit` / `push`), optionally `checkout: primary` and a `timeout`, is run on a node's work
through `critterstack gate run <plan>/<node>` (`--step` for one step), landing on the node's `gate/{plan}/{node}` stream as an exec run under the gate's name. `NodeStatusView.LocalGates` is pure over that evidence and the open PR's
head. ⚠️ A pass proves a commit, never a node: it is `passed` only on the head it ran on, on a clean tree, under the declared command, else `stale` or `mismatch`, so nobody's word moves it.
⚠️ **Only a person says a gate stands in for CI** (`RepositoryGateStandIn`, `POST|DELETE /api/repositories/{owner}/{name}/gates/{gate}/stand-in`, the Repositories page; MCP only as the lead's relay): it tells whoever decides a
merge to read that gate in place of the PR's checks, and an agent able to set it could have work merged on a gate that proves nothing. A new command or checkout clears it
(`an_agent_changing_a_gates_command_takes_the_stand_in_back`). The gate-exec rules still apply, and critterstack runs no gate itself: a session or a person does.

**Local packs and rehearsals** (`NuGet/LocalPacks.cs`): a publish on a folder feed (`CritterStack:Feeds:{name}:Path`) is a local pack, `{release}-local.N` with N one past the
feed's highest (`LocalPacks.Next`). `NodeStatusView.Pack` carries the next version, the folder, the repository that packs it (the node's `repo:`, else the one registered repository that
publishes the package) and its recipe: `RepositoryPackDeclared` (`declare_repository_pack`; a command with `{version}` and `{feed}`), a repository fact whoever packs first records. ⚠️ Done
is the `.nupkg` on the feed, never anybody's word (`a_pack_command_that_wrote_nothing_never_makes_the_node_done`). critterstack packs nothing and edits no pin: a session does, and the sweep observes.
- **Rehearsals** (#220): a local publish `rehearses:` the real publish (same package, another feed, same plan; validated in `PlanParser.validateRehearsals`, exported). The rehearsal is done by
  any local pack of the real release (`classifyRehearsal`: its own baseline means nothing on a folder feed). A real publish that a rehearsal rehearses is a person's (`NodeNeeds.Publish`,
  `NodeStatusView.RehearsedBy`). `ConsumePinView.Replay` is `local` / `due` / `replayed`: once the real release ships, a pin that took the rehearsal is due to move to it, and owes a `bump`.
- **The feed must be visible to NuGet** (`NuGetSources.WhyNot`: a `packageSourceMapping` is exhaustive and the nearest wins whole; a `<clear/>` hides the machine's sources), and `critterstack setup`
  registers each folder feed machine-wide with a `*` mapping (`Hosting/Setup/NuGetSetup.cs`, by record in `{claude}/critterstack/nuget-setup.json`, `GET /api/plans/feeds`), never a committed `nuget.config`.
- **A pin-bump PR** (#226): whoever opens a PR that moves a consume node's pin records it (`POST .../nodes/{id}/bump-pr`, REST only, `NodeBumpPrRecorded` on the plan stream, never
  exported; the same PR appends nothing). The sweep observes it like a pr node's (`GitHubPoller.CollectReferences`), and the node carries it as `Prs` (the card's PR line) under its own
  `merge:` (manual review by default). Open, it is a `Merge` need and never a `Bump` (`a_pin_with_its_bump_pr_open_is_never_asked_of_a_person_as_a_bump`); closed unmerged, the `Bump` is back.
  `bumped_by: <node>` on a consume (YAML, MCP `bumpedBy`, exported) says another node moves the pin, e.g. the release PR: the card names that node and no person is asked to bump it.
- Every pin is read from GitHub, at the node's branch (`PinBranchFor`): a pin committed on a branch nobody pushed is not seen until it is pushed.

**The plan page does not author nodes.** A plan is authored over MCP (`add_plan_node`, `change_plan_node`, `link_plan_nodes`,
`bind_plan_node`, `import_plan`) or their REST twins; the page shows each change as it is pushed. ⚠️ A change to a node's own fields is a
full replace (`NodeChanged`), which CLEARS its asserted grant; a rewire (link/unlink) and a new number (bind) clear nothing.
A node's **brief** (`PlanNode.Brief`, YAML `brief:`, `add_plan_node` / `change_plan_node`) is the author's markdown
instructions on any kind, which `get_node` hands to whoever works the node; it never changes status. `PlanParser.NormalizeBrief`
stores `\n` endings with no trailing whitespace, so a `|` block's final newline or a CRLF save is no change; the export writes it as a
literal block. A new brief is a `NodeChanged` and clears the asserted grant, on purpose. Element Plus's `ElSelect` recurses forever when
rendered open in jsdom, so the page tests stub it.

**A person's note**: `POST /api/plans/{slug}/notes` and `/nodes/{id}/notes` (a person's, MCP
only as the lead's relay — `a_note_over_mcp_is_only_ever_a_persons_word_relayed_by_the_live_lead`; an agent's notes ride its claim) append an ASSERTED `PlanNoteAdded` to the plan stream,
kept on `PlanRecord.Notes`, never exported. The latest note on a node rides `NodeStatusView.PersonNote` (the card's ✍,
its tooltip marked as a person's word); every note is an Activity line of source `note`. Nothing derives from it:
`a_note_never_changes_a_nodes_status_or_readiness`. "+ note" sits on the plan's strip and in the node editor.

**A node zoomed in** (`Plans/NodeDetails.cs`, `GitHub/GitHubProse.cs`, `components/NodeDetailDialog.vue`): clicking a
card on the plan page or a ready-board row opens a modal, deep-linked as `/plans/{slug}/nodes/{id}` (route `plan-node`, the
same `PlanView`). `GET /api/plans/{slug}/nodes/{id}` and the `get_node` MCP tool serve one `NodeDetailView`: the card's own
`NodeStatusView` from `PlanStatus.ForAll` (so the zoom never disagrees with the card), a `readiness` sentence, the latest
claim, its questions, notes, gate runs, this node's
`PlanTimeline` lines, direct neighbours across plans, a recall of repository notes and plan/repository memories, and
(#16) `Runs`: `NodeRuns.For`, pure, every run the console's window holds whose tag is the node's, a declared gate step's, a unit
under either, or a run tag the holder declared on a claim step (`NodeRunTags.Attribute`, the longest step tag first), newest
first, at most 25, with `LiveRunProgress` for one in flight and `/runs/{id}` as its link. ⚠️ A node's runs describe; they decide
nothing (a gate's verdict stays `GateEvidence`'s). **Run activity per node** (`Plans/NodeRunActivity.cs`): `NodeRunActivityService`
watches `MonitorRunRegistry.Changed` (debounced 1s, a 1-minute backstop for an orphan), sights runs on the active plans' nodes
with the same tags and sends what moved (`NodeRunActivities.Between`, pure: started, progressed when the finished count moved,
finished) to every `INodeActivitySink`: `PushedNodeActivity` (`node_run_activity` over SignalR, which the zoom and
the Activity fetch again on, progress aside) and `SupervisorRunSink`, the supervisor event stream's ephemeral `run-*` events (#8);
nothing is stored.
`GET .../github` is separate on purpose so the modal opens fast: `NodeGitHubReader` reads the issue (body, labels, milestone,
last 10 comments) and its closing PRs (description, diff stat, checks with summaries and annotations, and a failing GitHub
Actions job's log tail via `IGitHubQueryClient.GetTextAsync`, a default member) through the sweep's token, cached a minute in
memory, never stored; a failure or no token is `unavailable`, never a throw. The modal renders Markdown only through
`MarkdownView` (no HTML injection), prefers the plans store's pushed card and refetches the detail when it changes. ⚠️ Its
dialog class is `bm-node-zoom`: `bm-node-detail` is already the card's detail line, and a test found the collision.
Not built: an agent's transcript tail, and a PR's conflicting files (GraphQL does not serve them).

**The plan page's views and what stands at the top of it**. `lib/planViews.ts` is the one switcher (`?view=`, Graph the default, left out of the URL); `.bm-plan-views`
replaced `el-tabs` because `.el-tabs__content` clips its panes, so nothing in one could stick. The graph stays mounted behind `v-show`, so the board keeps its scroll, and a jump from
another view waits for it to show. `PlanNeedsBar` is the panel's one-line stand-in once `useScrolledPast` says the panel has gone: it sits in a zero-height sticky element, so its coming
and going moves nothing. ⚠️ What stands at the top is CSS variables on `.bm-plan-page` (`--bm-plan-bar-h`, `--bm-plan-views-h`, `--bm-dag-columns-h`), read by the board's `max-height` and a
card's `scroll-margin-top`, which is what lands a `bringIntoView` clear of them. Anything joining the sticky row must add to those, and the bar's room is kept whenever the plan
has needs, shown or not, so the page never resizes as it comes and goes. `.bm-dag-scroll` has no top padding on purpose: a sticky child stops at the padding's edge.

**The lens** (pure in `lib/planLens.ts`): All · ✋ You · Stuck (broken and held, together for now) · Moving, in the sticky views row, read from the server's
`Stance` (#233), never re-derived. A lens mutes every other card and edge; a click on a muted WAITING card traces its path to its `BlockedBy` (`traceOf`) instead of
zooming; the ‹ › counter steps the highlighted cards. `?lens=` in the URL (All left out). A stalled plan opens in ✋ once per visit (`openingLens`), unless this browser
turned that off (`critterstack.planLens.stalledDefault`) or no card is `you`, since a lens that mutes everything hides the plan; a person who picks All is never put back.

**Bands per repository** (pure in `lib/planBands.ts`, `components/PlanBandHeader.vue`): the dependency columns and edges stay `layoutDag`'s, and each repository's cards
stack in a band (`PlanStatusView.RepositoryOrder`, then other repositories, the plan-level band last). ⚠️ That order is upstream first (`Plans/RepositoryOrder.cs`, pure): edges are cards depending across repositories, weighted by count, plus repository facts (declared
dependencies, published/consumed packages); each pair is netted to its stronger direction, since a real release plan runs both ways (a JasperFx card waiting on a
Wolverine verification put ten of `critter-stack-net11`'s twelve repositories in one cycle), then Kahn's algorithm with more repositories downstream first, then
alphabetical, and a cycle that survives is broken at the one most upstream by weight (`a_downstream_verification_never_lifts_wolverine_above_jasperfx`). The band header is its
repository's name and icon, its done and ready counts (counted from the band's own cards), and CI on/off (one toggle, read from the band's issue
and pr cards' `ciOff`; a band with neither shows none), and it is sticky on both edges inside its band, which is what `--bm-dag-columns-h` clears.
**Compact bands**: a band lays out only the columns its own cards use (`BandCard.slot`, `Band.cols`), in the plan's column order, so a card's x is its band's
slot and the board is as wide as its widest band (`boardCols`; `critter-stack-net11` went from about 11,000 px to 4,608). An edge across bands can run right to left, so
`edgeCurve` draws an S. Under a lens, a band with no lit card (highlighted or traced) folds to its header (`collapsedBands`, "▸ N cards, none in this lens"; a person opens one
for the visit), never under All; `bringIntoView` opens a folded band first. A person folds or opens any band
under any lens too: a ▼ / ▶ at the start of its line, and Expand all / Collapse all in the sticky views row (`collapsedBands`' `folded`
set), for the visit only, cleared with the lens. Opening a page in a lens (the stalled default or `?lens=`)
lands on its first card once (`landsOnFirstCard`), in reading order (band, then slot, then row), and `bringIntoView` never scrolls the window sideways, only the board.

pushed statuses (`lib/readyBoard.ts`). Its **"needs a human" strip** (`lib/needsHuman.ts`) lists what waits on a person: questions for a person, partial work, a person's
nodes, and open PRs under `manual-review` (an issue's open closing PR
links to the PR itself; `merge-on-green` is left out, since no person is asked to review it).
(helpers in `lib/cardProgress.ts`; the live count, launch hold and model warnings come in as props). The board keeps the card element (position,
`data-*`, click) and passes its controls in the `head` and `controls` slots; `cardHeight` stays in `PlanView.vue`. ⚠️ Its scoped styles target the
body's own elements, so a rule for them belongs there; `PlanViewCards.test.ts` pins the board's card whole.

**The Agents page** (pure in `lib/agentBoard.ts`, `views/AgentsView.vue`, `components/AgentCard.vue`, guide `people.md#watching-the-agents-work`):
`agentBoard(roster, plans.statuses, now)` places every session ONCE, in the first group that claims it: a plan's lead (read off `PlanStatusView.Lead`, so the page loads every valid
plan's status), a session holding claims (an ended one too, as "gone, still holding" while its lease holds: claims on the roster are live ones), a live one holding
nothing, an ended one. Within a group, attention (a `you` / `broken` stance, a stalled or orphaned claim) first, then `activeAt`. An `idle` session holding nothing
and quiet past `QUIET_FOLD_MS` (a day) folds into the `quiet` group (#50; never one awaiting input); the rows are striped, the folder, pid
and id are the name's `IndicatorTip`, and a run carries `LaneRunView.Framework` (`RepositoryLanes.FrameworkOf`, from its unit tag, else
its command's `-f`). A tree is `Contested` only by sessions running or active within `AgentRoster.ContestedWindow` (30 minutes). ⚠️ A card IS the plans store's own `NodeStatus`
("a card on the Agents page is the plan store's own node status"), through `NodeCardBody`; the page fetches any claimed plan the store lacks, and shows the
roster's one line until it lands. The strip: `active Ns ago`, `quiet 47m` past ten minutes (not on an idle session holding nothing; a label,
never a health), a running gate step timed from `GateStepView.At` (an exec-only step says "exit code only", never an empty bar). Read-mostly:
`? answer` and eject; nothing else (no resume command since critterstack#42). A 10s poll of `/api/agents`. `AgentView.vue` draws its claims with the same cards (`cardsOf`). Since #17 a session's latest runs ride the roster (`AgentRosterView.Runs`, `AgentRuns.ForBoard`, three a session) and both pages draw
them with `components/SessionRuns.vue` (live bar from the runs store, else the server's `LiveRunProgress`). A run's console page
links back to its session: `ConsoleShell.UseConsolePages` reads `RunProjection.Session` for `/runs/{id}` (`RunIdOf`) and the bar
adds `↩ session …` (`Bar(path, session)`); the bar has the Agents tab again.

**The focus, the search and the table**. The plan page has ONE cursor (a card's page id, `PlanView`'s
`cursor`), set by the lens's ‹ › counter, the search, `?focus={id}` (focuses a card without opening it) and `bringIntoView`. The search is
`lib/nodeSearch.ts` behind **⌕ find** (`NodePicker.vue`: id, title, `#n`, `repo#n`, a PR's number). **The table** (`lib/planTable.ts`,
`components/PlanTable.vue`, `?view=table`): attention, then worked, then the rest, each in the board's reading order, lens-filtered. It has no row selection:
that was for bulk go-aheads (critterstack#41). There are no keyboard shortcuts.

**Done folded, the board in the window, the table's columns (critterstack#13)**. **✓ Done** (OFF by default, remembered per browser
in localStorage `critterstack.planDone.shown`; a link's `?done=on|off` wins for its page) folds every finished card that no
unfinished card depends on out of the graph AND the table (`lib/doneFold.ts`, pure: finished is
done, not landing, no needs, not `you`/`broken`/`held`; direct dependents only), keeps the ones that feed open work, says the
count over the board and on each band header (`folded`), keeps an empty band for a repository whose every card folded
(`bandLayout`'s `empty`), leaves a card that just turned done in view while it flashes, and still finds a folded card from ⌕ find (bringing it into view
sets `?done=on` for that page, never the remembered choice). The board's
scroller is measured (`lib/boardRoom.ts`): it ends at the window's bottom when what stands above it leaves room, else it takes the
window under the sticky bars; the CSS `max-height` is the fallback until it measures. The table's columns are status, node, kind,
repository, needs, PR and CI, last activity (`NodeStatusView.ActivityAt`: the newer of `ObservedAt` and the latest claim's
`ActivityAt()`, released included), agent, steps; within its first group what needs a person (`needsPerson`) comes before
what is only stuck. Every control on the page carries the global `.bm-press` (styles/variables.css: square, a white face, a shadow,
pushed in when `aria-pressed`); a round pill is a status.

**Indicators say what they mean** (critterstack#48): `components/IndicatorTip.vue` is the one tooltip for an indicator (Element Plus
`ElTooltip`, on hover and on focus, `tabindex="0"`, the text also on `data-tip` for tests, since a native `title` shows late and never on
touch). Since critterstack#68 every page does: the tip texts are `lib/indicatorTips.ts` (status, stance, claim health, session state,
verdict, provenance, ready, need), and each page's test lists its indicator classes and fails on one with no tip
(`views/__tests__/indicators.ts` `untipped`). The run console's bar (server HTML) uses `data-tip`, shown by `console-shell.css`. **Controls read as controls**. Below 1280px the top bar's
tabs and gaps tighten and the connection is a dot. A person's step carries `PersonIcon` (👤, `lib/cardIcons.ts`) on the card, "Ready for you" and the
⚑ menu and queue. A card shows ⛰ heavy (#191) and 🔒 exclusive (#221) as marks, not controls (`NodeStatusView.Heavy` /
`Exclusive`): they are set where the plan is authored (`uses`, `exclusive`). A `NodeMachineUseChanged` from earlier versions' card toggle still
folds into the node's `uses` and `exclusive`; nothing appends one now.
The title's ✎ renames a plan (`lib/planRename.ts`, the existing `PATCH /api/plans/{slug}`, `PlanHeaderChanged` with by and at): the TITLE only, since the slug is the key of
the plan's stream, every claim, gate and cross-plan reference; an unchanged title sends nothing.

**A review node** (`Coordination/Reviews/`): kind `review`: a review of the plan's work as a whole,
which changes nothing. Its agent (the claim holder) records findings with
`submit_review` (MCP) or `POST .../nodes/{id}/review` on `review/{plan}/{node}`; a resubmission replaces only undecided
findings. A PERSON accepts (`.../findings/{fid}/accept`: the fix node — a test-run gate by default, titled and briefed
by the finding, starting from the review's own dependencies — is added, and the review is linked to depend on it, so
the PR beyond waits), rejects (`.../reject`, with a reason) or signs off a review that found nothing
(`.../review/sign-off`). Status: `waiting` (no submission, free to claim) → `findings` (a person decides; not ready) →
`fixing` (accepted fix nodes not done) → `done`. ⚠️ No MCP tool but the lead's relay (`decide_review`) decides a finding
(`a_reviewers_finding_never_becomes_plan_work_without_a_person_accepting_it`) and an empty review is not done until signed
off (`a_review_never_decides_its_own_completion`). The card's findings button opens `ReviewFindings.vue`.
**A red gate's findings** (#248 case 2.3-2.4, decisions 6 and 7) ride the same stream and tools: `submit_review` takes a
test-run gate's holder too (`refusalFor`; sign-off is refused, a gate's runs decide it). A gate finding needs a `cause`
(`FindingCauses`: product, test, environment, tooling, flaky, lane-clash; product names its `repository`), and may carry `fixKind`
and `evidence` (`FindingEvidence`: failing tests, step, framework, re-run). With an open finding a gate not done or running reads
`findings` (a need; not ready). Accepting (`ProposedFix` → `gateFix`) adds an unbound `issue` in
the suggested repository (else the gate's), depending on nothing, its brief carrying the evidence (`GateFixBrief`), or a `person` node; the
gate is linked to depend on it, so it waits on its fixes. Whoever works a red gate stops re-running the whole gate, re-runs
failing classes alone with no tag, compares frameworks, reads `failing_tests` / `failing_spec` / `flaky_ledger`, and
submits one finding per cause. Refused answer: `a_gate_finding_never_becomes_plan_work_without_a_person_accepting_it`.

**Shared resources**. A plan declares `resources: { postgres: { capacity: 1 } }`
(YAML, `declare_plan_resources`, `PUT /api/plans/{slug}/resources`; `PlanResourcesDeclared` replaces the map) and a node
`uses: [postgres]`, validated against it in the parser and in every planning command (a resource still used cannot go).
⚠️ A plan-scoped resource is a declaration: `get_plan` carries it, and the sessions working the plan honour its capacity among
themselves. The server enforces only what is scoped to the machine (below).

**Machine resources** (`Claims/MachineResources.cs`, pure): `scope: machine` on a declared resource (`docker-fleet: { capacity: 1, scope:
machine }`, `PlanResourcesDeclared.Machine`, `declare_plan_resources`' `machine`, exported) makes it the whole machine's, and `heavy` is built in: a node with
`uses: [heavy]` needs no declaration and runs one at a time across every plan and repository, while light work carries on (nov-5: the Polecat and
Wolverine local gates overloaded the box; `exclusive` would have stopped everything). Enforced by the SERVER: a node HOLDS while it has a live
claim or a `gate exec` of it is still running on this host, released claim or not (`a_released_claim_never_releases_a_resource_its_running_gate_still_holds`). A claim is refused as `Held` ("waiting on heavy, held by polecat/pc-gate for 41
minutes"), a ready node's `Launch` says `machine-resource`, and `PlanStatusView.MachineResources` lists holders.
Two plans declaring different capacities share the smaller. ⚠️ A `gate exec` start asks to wait (`GateRunStartRequest.Wait`): while another node holds the
resource it records nothing, says who holds it every 5 minutes, and asks again every 15s; `--no-wait` (and an older exec) records at once, since gate exec never
fails the command. Every claim and start on a machine resource appends to `slots/machine`, the #197/#221 race guard
(`MachineResourceRaceTests.two_heavy_gates_never_run_at_once_across_plans_and_repositories`).

**The machine lock** (critterstack#94, `Coordination/MachineLocks/`): one lock per instance for heavy work on the box, gate or not,
replacing the `~/.critter-gate/LOCK` convention. ASSERTED events on `machine/lock` (`MachineLockAcquired` / `Renewed` / `Released` /
`Expired`, `MachineLockWaiterQueued` / `WaiterLeft`), folded into the inline `MachineLock`; the rules are pure in `MachineLockRules`
(`MachineLockRulesTests`), the handler appends what they decide. A holder is an agent or session id; a lease (default 30 minutes,
max 4h), live while `ExpiresAt > now` at read time, and the next command or `MachineLockSweep` (15s, Kestrel only) records
`MachineLockExpired`. Waiters are a FIFO queue whose places are leased too (5 minutes, renewed by asking again), so only the first
live waiter takes a free lock. `reservedFor` (repositories and tags) lets matching work run heavy while it is held
(`MachineLockRules.Blocks`); it never lets them take the lock. Everything goes through `MachineLockService` (MCP
`MachineLockTools`, REST `MachineLockEndpoints`, `critterstack lock` in `Hosting/LockCommand.cs`, the holder's `report_activity`):
it reads the hand-written LOCK before an acquire, retries a lost race around the whole send (`StreamConflicts`' cooldowns, not a
handler policy, so each attempt reads the LOCK again), mirrors the result and pulses the change
signal. `MachineLockMirror` writes ONE line `critterstack machine lock {id:N}: …` while held and deletes it on release or expiry;
⚠️ it deletes only a line naming an acquisition this store knows (`MachineLock.LockId` or `Ended`), so a hand-written LOCK, or another
critterstack's, is never touched and holds the machine as `external`. ⚠️ The mirror is on only for a server that binds with Kestrel
(`MachineLockMirror.From`) or one told `CritterStack:MachineLockPath`; a test host names a temp folder or touches no file, never
this box's `~/.critter-gate`. A heavy gate start (`RecordGateRunStarted` with `Wait`) honours critterstack's lock, not a hand-written
one (its writer would wait on itself): it waits unless the start is the holder's session (`CLAUDE_CODE_SESSION_ID`, sent by
`gate exec`), runs under the acquisition (`CRITTERSTACK_MACHINE_LOCK`, set by `lock acquire -- <command>`), or the reservation names
its repository, plan or `plan/node`. The roster (`GET /api/agents`, `agent_roster`) carries it as `machineLock`.

**Verifying a gate again**. The card's **⟲ re-verify** on a done gate (a person's, MCP only as the lead's relay, `POST .../nodes/{id}/reverify`,
`GateReverifyRequested` on the plan stream, never exported) makes a pass from before the request stop counting: the gate reads `stale`, ready again, and its dependents wait.
On a gate with steps every step reads `pending` until a run that STARTED after the request decides it (`GateEvidence.Since`; the gate keeps its
old `ProvenAt`/`Proof`, the zoom and Activity keep the older runs): `a_reverified_gates_steps_never_read_passed_from_before_the_request`.
`reverify: on-branch-change` on a test-run gate (YAML, MCP, the editor's checkbox) is the author's word that the gate verifies the whole branch, so its pass stands only for the
tree it ran on. It is stored and exported, and `get_node` carries it; the server watches no branch, so whoever works the plan runs the gate again, or a person asks with ⟲.

**A gate says what it proved** (`GateProofView` on `NodeStatusView.Proof`): the commit its runs passed on and
whether the tree was dirty, from the evidence (a dirty pass keeps it, though it has no `ProvenAt`). The card leads with `proven at 96b9202 · dirty`, amber when dirty.
⚠️ **A dirty proof is `stale`, not done** (`PlanStatus.rearmed`, `NodeStatusView.StalePass` `dirty`;
its passed steps read `stale` so whoever runs it next reruns them): ready again, its dependents wait
(`a_gate_pass_on_a_dirty_tree_never_reads_done`). A
person accepts the pass as it stands (`POST|DELETE .../nodes/{id}/accept-stale`, `GateStalePassAccepted` / `...AcceptWithdrawn` on the plan
stream, `NodeStatusView.StalePassAccepted`, never exported; the lead relays it as `accept_stale_gate_pass`); it counts for a pass whose
`ObservedAt` is not after it, so a newer run replaces it (`a_person_accepted_stale_pass_reads_done_until_a_newer_run`). `StalePasses.ForAsync`
refuses one with nothing stale. A Bobcat-decided step or exact-tag run carries the commit (and `ProvenAt`) of the GREEN exec run that
launched it (`a_run_backed_pass_still_carries_the_commit_its_exec_run_recorded`); none launched, no commit.

**`critterstack gate run <plan>/<node> [--parallel N] [--step id]...`** (`GateRunCommand`, answered in `Program.cs` before
any host like `gate exec`). Reads the gate's declared steps from the plan's export (`PlanParser.Parse`, so every step field is what an
import reads) and runs each through `GateExec.RunAsync` itself, at most N at once (default 1), starting in declaration order; every
selected step runs, the exit code is the worst, a summary line per step closes it, and parallel output is `[step]`-prefixed a whole
line at a time. Steps run from the checkout ROOT (`GitRemotes.FindRoot`), and a gate naming a `repo:` other than this checkout's remote
is refused (`GateRunCommand.NotThisCheckout`). ⚠️ Parallel steps race on the ONE `gate/{plan}/{node}`
stream: the gate and claim handlers carry Wolverine's own retry policy (`StreamConflicts.Retry`, from each handler's `Configure`:
`RetryWithCooldown` under full jitter, a whole new handler invocation per attempt that fetches the stream again, bounded; critterstack#89
retired the hand-rolled `GateAppendRetry`), `GateEndpoints` answers 409 only when every attempt lost, and `StreamConflictRetryTests` forces a real store conflict by landing another step's start from inside
the handler's `IPlanReader.LoadAsync`, between its fetch and its append.

**Gate steps and live progress**. A gate's `steps:` (`GateStep(Id, Title?, Run?, Cwd?, Env?, Timeout?)` on
`PlanNode`, through `BuildNode` / `ToSpec`, so `PlanExportTests` covers them) make exec evidence count
per step: done only when EVERY declared step has a passing `--step` run, and an undeclared step
stands in for none (`GateStepsTests`). `NodeStatusView.Steps` carries each step's state. A step's `cwd` / `env` /
`timeout` ride a `critterstack gate exec --step` line as `--cwd` / `--env NAME=VALUE` / `--timeout` (`GateExec.Flags` writes exactly what
`GateExec.Parse` reads; `Durations` is the one duration grammar, `20m` or `00:20:00`, exported canonical). `GateExec`
applies them: the step's env first, then critterstack's own `BOBCAT_RUN_TAG` over it. A step's OWN tag (`--env BOBCAT_RUN_TAG=…`, or a
leading `BOBCAT_RUN_TAG=… cmd` assignment, which `GateExec.LeadingAssignments` peels off the shell's way) is replaced, said in one
line, and the step still runs (it used to exit 2, which broke a Nuke target that sets its own); the recorded command keeps
the assignment, so it still matches `run:`. The plan parser still refuses `BOBCAT_RUN_TAG` in a step's `env:` at authoring; past the timeout the process tree is killed, the exit
code is 124 and the finish carries `TimeoutSeconds`, so `GateRun.Timeout` / `DescribeExit` say `timed out (limit 20m)`
rather than a bare exit code. `GateStep` has value equality over `Env` on purpose: a record's reference equality on the
map would make every save a `NodeChanged` and every export a diff. A gate may also name its `repo:`: the
checkout its steps run in, which `gate run` honours (refused from a checkout of any other repository; a gate
naming none runs anywhere). `change_plan_node` replaces wholesale, so a caller that drops the three step fields
or the gate's repo silently changes the gate. ⚠️ **The command is compared**
(`GateCommands`): a pass whose recorded command is not the step's `run:` word for word (shell
tokenized) is a `mismatch`, which never passes the step (`a_step_passed_under_another_command_than_declared_never_counts_silently`);
a person accepts it by editing the step to what ran, or the declared command is run. And a `dotnet test` step is
**checked when written** (`StepChecks`): project exists, is a test project, targets the `-f` framework, read from
the csproj and the `Directory.Build.props` above it in the checkout the author names (`checkout` on the MCP tools,
`Checkout` on the REST body, `?checkout=` on import), when it is on this machine.
Warnings only, returned as `warnings`; no checkout, no check (`no_checkout_never_blocks_authoring`). ⚠️ Live progress
is MEMORY ONLY: `CritterStackObservationReader` takes the run console's `MonitorRunRegistry` (optional; absent
in the test host) and builds a `LiveRunCache` per load, so a running gate's detail says "37 of 120
finished, 2 stalled" again without the store recording a tick. The plan card prefers the
SPA's `runs-store` (fed over SignalR, so newer than the fetched status) and falls back to
`NodeStatusView.Progress`. **A step that runs a Bobcat `Gate`** (bobcat#772) publishes one run per unit under
`{plan}/{node}/{step}/{project}.{framework}` (the Gate takes the process's `BOBCAT_RUN_TAG` as its prefix):
`BobcatStatusCache.LatestUnder` gives the latest run per unit, and the step is the worst of them, running while any unit
or its wrapping exec run is (the Gate starts units as workers free). With an exec run, only units started at or after it
are its attempt; a wrapping exec run that finished red fails the step even when every published unit passed, since a unit
whose host never started publishes nothing. `GateStepView.Units` carries them, one card each in the zoom view. A step's
`env:` still may not name `BOBCAT_RUN_TAG`: exec stamps over it, so the plan would say one tag and run another.
**A gate with no steps** reads the same units under its own tag (`GateEvidence.ObservedUnits`, `NodeStatusView.Units`) when no run has the exact tag; an
exact-tag run still decides first. ⚠️ Only the `{project}.{framework}` shape counts (`UnitRun.IsGateUnit`), since a run tagged for a step must never prove a gate that
declares none (`a_step_tagged_run_never_proves_a_gate_that_declares_no_steps`). A Bobcat run stamps no commit, so only a green exec run wrapping the units proves one.
**A red step says what kind of red, and which tests** (`Gates/GateFailures.cs`, pure): `GateStepView.Failure` is `build` / `tests` / `timeout` /
`mismatch` / `abandoned` (`GateFailureKinds`), `FailedTests` the count, `Failing` up to five `FailingTestView`s (name, first line of the message, run, uid);
a gate with no steps carries the same on `NodeStatusView`. Failed scenarios first (the runs' `Failed`, else memory), then a compiler/MSBuild/NuGet/SDK error
code in the exec tail (`GateOutput.BuildError`; MSB4181/MSB3073 wrap test tasks, so not those), then a test summary in the tail (`GateOutput.TestsFailed`),
then an exec run red with no Bobcat run started in its window is `build`. ⚠️ Description only (`a_steps_failure_kind_never_decides_the_gate`,
`a_build_that_died_before_any_test_ran_never_reads_as_failing_tests`). Which tests is MEMORY: `ObservationStores.FailingTests` (`FailingTestCache`) reads the
run console's registry lazily per load, only for the runs a red gate names, never stored (`the_failing_tests_on_a_card_are_never_stored`); `NodeDetails`
derives with `Unbounded()`, so the zoom lists every one, each linked to its spec page (the `failing_spec` read). A supervised suite's tests have no message
until JasperFx/bobcat#825: the name alone. The card's chip reads `core build ✕` (hatched) or `core tests ✕ 12`. A red gate's worker
diagnoses it into findings a person accepts as fix work (beside the review node above).
A fresh claim on a gate with declared steps starts with them as its checklist (`ClaimStepsDeclared`, each step's
run tag `{plan}/{node}/{step}`), so the agent view shows it before the agent says a word; a renewal never re-seeds.

**The merge policy and cloud agents**. An issue node's work ends at a PR saying `Fixes #n`, and the node is done only when
GitHub observes the issue closed. Who merges is the node's `merge:` policy, per node: `manual-review`
(the default; the status SAYS so rather than null, or "needs a human" missed default-policy
reviews) or `merge-on-green`: the PR may be merged with no review once critterstack observes its CI green. ⚠️ critterstack merges nothing on its own initiative; whoever works the plan
acts on the policy (or asks critterstack to, below), and never while one of the node's dependencies is not done (`NodeStatusView.Unmet`). A person flips it from the card's
pill (`NodeMergePolicyChanged`, `POST .../nodes/{id}/merge`), which keeps the asserted grant where a
`NodeChanged` would clear it. ⚠️ **Only a person turns it on**: the pill's MCP twin is the lead's relay alone,
and `add_plan_node` / `change_plan_node` / `import_plan` send `FromAgent`, which
`PlanHandler.AgentAutoMerge` refuses for any node MOVING to merge-on-green (an agent passing back a
person's setting while editing is fine, and back to manual review always is).
`PlanToolsTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_on_merge_on_green` is named for it. Nothing reorders the queue: there is no expedite.
`NodeExpedited` / `NodeExpediteWithdrawn`, `NodeMarkedForCloud` / `NodeCloudMarkWithdrawn` and `PlanRealizeIssuesSet` are earlier
versions' events that fold to nothing, kept so old streams load.
**Merge when green, at an agent's request** (critterstack#39, `Coordination/Merging/`). `request_merge` / `POST .../nodes/{id}/merge-request`
appends ASSERTED `MergeRequested` to `merge/{plan}/{node}` (inline `MergeRequestRecord`), refused unless the node's `merge:` is merge-on-green (a
person's word). `MergeWhenGreen.Decide` is pure over the node's status: merge when every check on the head is green (`Checks` after #44's
`WithMayCancel`; with CI off, a stand-in gate passed on the head), open, not a draft, mergeable, no changes requested, no `Unmet`, and no open
upstream PR (`MergeOrder.OpenUpstream`, the walk `MergeOrder.Stamp` uses, since a merge-on-green node owes no `merge` need and gets no
`MergeOrder`); everything that can change by itself WAITS (a new push keeps the request, waiting for the new head); what only a person can sort
out REFUSES (the node off merge-on-green, the PR closed, several open PRs and none named). `PlanStatus` stamps `NodeStatusView.MergeRequest`
early (a refused one is the `merge-refused` need, so a stance of `you`) and its `Why` last, after the merge order. `MergeWhenGreenService` (hosted
only for a start that serves with pollers on, and it stands down unless Kestrel binds, so no test host merges) passes every derivation and every
30s: `RecordMergeAttempt` FIRST, then `IPullRequestMerger` (`GhPullRequestMerger`: `gh pr merge N --repo R --{method} --match-head-commit SHA`,
the user's own `gh`, no write token held, `GH_PROMPT_DISABLED`), then `RecordMergeOutcome`. ⚠️ Never retried: a refusal is recorded and is a
person's; a request found `merging` that this process did not start (a restart cut it off) is refused unless the PR merged
(`a_merge_cut_off_by_a_restart_is_never_run_again`). The method is a repository fact (`declare_repository_merge_method`, `RepositoryMergeMethodDeclared`,
default `merge`). The stream's `merge/` facts say `merge-requested`, `merged`, `merge-refused`; the card says it on the PR's after-line
(`lib/mergeOrder.ts` `mergeRequestLine`), so `cardHeight` is unchanged. Refused answers: `a_node_no_person_set_to_merge_on_green_is_never_merged_on_request`,
`a_merge_the_command_refuses_is_handed_to_a_person_and_never_retried`.
**Cloud agents**: no node is kept for one (critterstack#42). A cloud agent claims the node `where: cloud` (`ClaimPlacement.Cloud`), with the URL of its
session as the claim's `Link` (`NodeClaimed.Where` / `Link`, `ClaimRenewed.Link`, `NodeStatusView.ClaimWhere` / `ClaimLink`), and renews its own lease: no probe
here can see it, so its lease is its sign of life.
**Red main and the PR line**: the sweep's query reads the default branch's CI (`defaultBranch:
defaultBranchRef`, `GitHubGraph.ParseDefaultBranch` → `CheckCountsCache.RecordBase`, memory, keeping the commit it went
red at) and each failing check run's annotations (by their own query; `PullRequestLive.FailingTests`, never warnings or "Process completed").
`PullRequestView.BaseRed` / `RedOnBase` (every failing check also fails on the red default branch) say a PR is red only because its base is.
**The node whose merge turned main red** (`GitHub/BaseBreaks.cs`, pure): the sweep's `PrFacts`
reads `mergeCommit { oid }`, a scalar (dry run on JasperFx/bobcat: 16 points for 60 references with it and without;
`the_sweep_query_cost_never_moves_for_the_merge_commit` estimates by GitHub's rule). `ClosingPr` / `GitHubObservation.MergeCommit`
is kept for a MERGED PR only (an open one's is GitHub's test merge, which moves) and survives a read that leaves it out
(`KeepingKnownFacts`). `BaseBreaks.Of` / `For`: the node whose merged PR's merge commit is EXACTLY `BaseRedView.Since` (squash or
merge commit) gets `NodeStatusView.BrokeBase` (the card's amber lead `merged #819 · main red since 7c438f1 (NETSDK1045, build)`,
`lib/brokeBase.ts`) and the need `fix-base` (stance `you`) until the branch is green or any plan node's brief carries
`BaseBreaks.Marker` (`critterstack-base-red:{repo}@{sha}`; never change it). ⚠️ Only a red the sweep saw
TURN (`BaseRedView.Turned`, green on its previous read): after a restart `Since` is only the latest commit
(`a_red_main_the_sweep_never_saw_turn_is_never_attributed_to_its_latest_merge`). Not covered: two merges between two sweeps
blame the later one.
**The base fix as a node** (`Plans/BaseFixes.cs`, pure): the `fix-base` need carries "add the fix node" (`lib/brokeBase.ts` `offersBaseFix`;
needs panel, card, zoom), which posts `POST .../nodes/{broken}/base-fix` as a person; the lead relays it (`propose_base_fix`).
The endpoint builds the node from the status (`BaseFixes.Propose`): `{node}-fix-{branch}` (unique), unbound issue, manual review, brief with
the failing checks and tests, the merge and PR, "fix it on {branch} in a new PR; do not revert unless a person says", the `workflow`-scope note
and `BaseBreaks.Marker` last. `ProposeBaseFix` (`BaseFixHandler`) appends `NodeAdded` + `BaseFixProposed` + a `DependencyAdded` for each node of
the plan in that repository whose OPEN PR is `RedOnBase` (`BaseFixes.Held`; nothing unstarted), appending nothing when any active plan's brief
has the marker (`a_second_fix_is_never_proposed_for_the_same_red_commit`); `FromAgent` refuses merge-on-green. A red-on-base PR with
an unmet dependency is `waiting` (its `BlockedBy` names the fix), not `broken` (`NodeStances`). It is worked like any unbound issue: a person files and binds its issue
(`a_proposed_base_fix_waits_for_a_person_to_bind_its_issue_and_give_the_go_ahead`). `PlanRecord.BaseFixes` / `NodeStatusView.BaseFix`: `Touched` once anyone
but its proposer changes, binds, approves, links or notes it; `Resolved` when the sweep sees the branch green (or turned red
again at another commit). critterstack never reverts a merge.

A slice node is an
Event Modeling slice as a work item: `pattern` (command|view|automation|translation|query) is required,
`slice` defaults to the id, and `specs` holds the bound `{Feature}/{Scenario}` identities whose
green evidence IS the node's done — folded latest-per-identity across every Bobcat run by
the same sweep that feeds test-run-gates (a second observation stream, `bobcat/specs`). Empty specs
derive as `unrealized`: an unprovable slice never quietly counts as done. Nothing is asserted — an agent saying
"built it" moves no status; green specs do. A run tagged `{plan}/{node}` (`BOBCAT_RUN_TAG`, `Bobcat/RunTag.cs`) is what lets a slice ignore
verdicts another slice's agent produced. Edges are depends-on.
Status derivation is a pure function (`PlanStatus.For` / `ForAll`) over `ObservationStores` — a SNAPSHOT
loaded per request from the store's inline projections by `IObservationReader`
(`CritterStackObservationReader`, written to `IDocumentSessionFactory`). One async step in front of a
synchronous, testable derivation; endpoints and MCP tools call `await observations.LoadAsync(ct)`
then `PlanStatus.For`.

`Ready` = not done/missing/running, and every dependency done. Note this makes an `unknown`
node ready — defensible for gates (if Bobcat is not answering, no suite is running, so
launching one IS the action), but worth revisiting if it ever surprises someone.

### One canonical repository identity

Plans name a repository `JasperFx/bobcat`, and runs by local path (`/Users/…/code/bobcat`). `owner/name` is now the key everything joins on, and
Bobcat.Ui's `Repositories/RepositoryIdentity.cs` (`IRepositoryIdentity`, `GitRemotes`, composed with the console) is the one
place a path becomes it: it reads the
checkout's `origin` remote straight from the git files (a worktree's `.git` FILE → `gitdir` →
`commondir` → the main `.git/config`), with no `git` process per sweep, cached per root for five
minutes. It's shared by the session source (`AgentSessionObservation.Repository`) and the run
registry (`RunProjection.RepositorySlug`, resolved on `run_started` and on archive replay).
`RepositoryAttribution.For(node, repositories)` is the node half: issue/pr/consume name it, a publish
belongs to the ONE repository whose `publishes` lists the package (two is a conflict, so null), and
slices and gates are plan-level.

- **The folder name was wrong where it mattered**: worktrees outside `.claude/worktrees` (this box's
  `~/code/_bobcat_worktrees/pkg-table` read as `pkg-table`) and clones under another name. A
  worktree shares its parent's remote, so it attributes correctly by construction.
- **Only a rooted path resolves.** A run with no `run_started` reports `(unknown)`, and resolving
  that relative to the host's working directory would attribute it to whatever checkout critterstack runs
  from. A path that isn't a checkout here (a run published from another machine) stays unattributed:
  null is an answer, never a guess.
- **Resolution is observation, not registration.** It works whether or not the repository is
  registered, and it never registers one; registering is an assertion.

**Per-repository pills**: `PlanStatusView.Repositories` is `done/total` per repository,
counted through `RepositoryAttribution` (the same rule as the lanes), with one plan-level pill
(null repository) for slices, gates and unclaimed publishes. It needs the registered
repositories for publish attribution, so `ObservationStores.Repositories` carries them, loaded by
`CritterStackObservationReader` like the declarations. A pill is `Live` only while one of its nodes is
`held`, and the spinner lives on the pill rather than the plan.

**Runs.** The run board is Bobcat.Ui's (the composed console). Its wire records are Bobcat.Ui's own types, so a field
Bobcat adds arrives with the pin; the hand-kept C# mirror (`Contracts/MonitorEvents.cs`, `ContractRoundTripTests`) went in
#5, and the SPA's `monitor-events.ts` is generated from the package (`TypeScriptContractTests`).


**Runs tie to agents** through `AgentRuns.For` (`GET /api/agents/{id}/runs`, the session's page and journal), strongest link
first and labelled: `session` (the run's `RunProjection.Session`, which Bobcat stamps from `CLAUDE_CODE_SESSION_ID` on
`run_started`, bobcat#389, public on the released Bobcat.Ui; #17 needs nothing newer), `claim` (its tag is `{plan}/{node}` of a
claim the session holds, or a step under it), `inferred` (its checkout is the session's tree). ⚠️ A run stamped by ANOTHER
session is never inferred onto this one by its path. Each carries the console's live `Progress` while in flight (memory) and its
`/runs/{id}` link; a session the roster no longer lists keeps the runs stamped with its id (`AgentRuns.Stamped`). The other way
round, `BobcatRun.Session` (an additive, stored, never-changing fact) rides `NodeRunView.Session`, so a node's run links back to
the session that started it.

**Acceptance and theory rows** (Bobcat #586/#585). `SpecOutcomes` (`Coordination/Runs`) is the one
reading of the outcome words. `AcceptanceFailing` is an Acceptance spec not yet passing: neither green nor a failure.
A run gate reads the EXIT CODE, so a run whose only non-passing specs are these is done, and its detail says
`acceptance: failing N`; a SLICE bound to one stays `waiting` (not built yet), never `failed`. Exports call it skipped.
A theory / `[TestCase]` / `[DataRow]` row is its own spec naming its method in `ParentSpecId`; everything that joins on an
identity (slice gates through `SpecEvidenceCache.VerdictFor`, `slice_coverage`, the Event Model page) folds the rows:
failed when any row failed, green only when every row passed, each row picked by the #29 tag rules first. A verdict
recorded under the method before it had rows counts until the rows are newer. ⚠️ Rows group by `ParentSpecId` ONLY,
never by parsing an identity (`a_row_looking_identity_without_a_parent_is_never_parsed_into_the_method`).

**The repository lanes** (`GET /api/repositories/lanes`, the Repositories tab) are
`RepositoryLanes.For`, a pure join built FROM `PlanStatus.ForAll`, `AgentRoster.For` and
`RepositoryAttribution` rather than beside them, so a lane cannot disagree with the plan page,
the roster or the per-plan agents about status, readiness or claim health. One lane per canonical
slug that is registered, owns a plan item, has an agent in it, or ran a suite (case never splits a
lane). Items split into being worked / ready / waiting, with done only counted. A stopped session
holding nothing is not a presence, and a live one with no readable remote is listed as unplaced,
not dropped. Slices and gates name no repository and are in no lane. ⚠️ `Ready` is what an agent may take: an issue that is
`pr-open` (and nobody holds) is `Merging` with its `OpenPr`, since it waits on a merge (#55), and so is a pr node with its PR open
(#69); a lane with any item whose `Needs` is non-empty sorts first (`RepositoryLanes.NeedsPerson`), and the header counts merging. An `AgentRoster.IsQuiet` session (idle,
holding nothing, quiet past `QuietAfter`, a day; the Agents page's fold) is no presence, so a lane only it made is gone. Items carry
the node's `Needs` and `StanceWhy` (`Why`), runs their `Framework` and `Tag`; the page draws only non-empty sections.

### Session journals: session memory at metadata depth

What a session DID. `POST /api/agents/hooks` takes a Claude Code hook's payload verbatim (the
`SessionStart` / `SessionEnd` / Bash `PostToolUse` hooks in `docs/guide/first-agent.md`, a `curl
--data-binary @-` each, always 202), and `SessionHooks.Read` keeps only what is a fact about the
session: why it started (startup / resume / clear / compact) and ended, the commits it made (read
off what `git commit` PRINTED, so one that commits nothing is no commit, and a `[main abc1234]` line
from `git show` is no commit either) and the pull requests it opened (the URL `gh pr create`
printed). Those append to `journal/{sessionId}`, folded inline into `SessionJournal`; a commit sha
or PR url already there appends nothing.

`SessionJournals.For` JOINS the rest rather than copying it: the session's claims (latest per node,
from the claim snapshots — a node it claimed and someone else later re-claimed reads as theirs), its
Session-scope memories (the decisions and notes it recorded), and its runs (`AgentRuns`). Every line
carries a `Source` (`hook` / `claim` / `memory` / `run`) so an agent's own words read apart from what
was observed. Read surface: `GET /api/agents/{id}/journal`, the `session_journal` MCP tool, and the
agent page's Journal section. Deviates from the design doc's "posting to /api/ingest" on purpose:
`/api/ingest` is Bobcat's run wire; this is critterstack's, under `/api/agents`.

### `critterstack setup`: one command wires a machine and a repository

`Hosting/Setup/`. `ClaudeSetup` is the pure file half: the `critterstack` entry merged into the repository's `.mcp.json`
(the git root above the cwd, a worktree's own root included), replacing by record an entry an earlier
setup wrote under another name, and five hooks merged into `{claude config}/settings.json`: the two sidecars (`HookEvents`) and the three journal
hooks above, in the exact text `docs/guide/first-agent.md` shows. None prints into a session. A hook an earlier setup recorded
that is no longer wanted (sidecars under another folder, the session-context hook) is taken out by the record on the next run.
`SetupCommand` adds the server check (`GET /api/about`, and when that does not answer, `/api/ping` to name a
`bobcat ui` holding the address), and the folder feeds (`NuGetSetup`). Answered in `Program.cs`
BEFORE any host is built (like `gate exec`), so a first run prints no host start-up lines; it is still a JasperFx command,
so `critterstack help host` lists it, and `CliHelp` describes it from its own `Usages`. ⚠️ `SetupTests` run against temporary home folders only; nothing here may install hooks into
a real `~/.claude`.

⚠️ **Ownership is by RECORD, never by resemblance.** `{claude config}/critterstack/setup.json` lists every hook and server
setup wrote. A hand-written entry identical to setup's was never recorded, so setup cannot take it; an entry setup wrote
and a person then edited no longer matches the record, so neither an upgrade nor an uninstall touches it. Refused answers, each with a test in
`SetupTests`: a file with comments (System.Text.Json would drop them), a file that does not parse, and a `critterstack` server
setup did not write are all left exactly as they were. Each file it changes is copied to `{claude config}/critterstack/backups/`
first; `--dry-run` writes nothing at all, backups and record included.

`./build.sh PackSmoke` packs, evicts the version from `~/.nuget/packages`, installs from the folder feed alone into a
clean `DOTNET_CLI_HOME` + throwaway `NUGET_PACKAGES`, runs `setup --dry-run`, boots on a free port with every data path
in a temp folder, and asks the SPA, the console's `/runs` page and stylesheet, the API, `/api/ping` and the MCP endpoint (`docs/publishing.md`). `publish.yml` pushes the
package that smoke tested, then runs `PublishedSmoke` against nuget.org.

### `critterstack service`: the server at login (critterstack#30)

`Hosting/Service/`, answered in `Program.cs` before any host. `ServiceDefinitions` is pure (the launchd plist, the systemd user unit, the
`schtasks` arguments, `PathFor`: `gh`'s and `dotnet`'s folders as the installing shell finds them, the dotnet tools folder, the platform's usual
ones). `ServiceCommand` writes the file and runs `launchctl` / `systemctl --user` / `schtasks` through `IServiceRunner`; on macOS it boots out,
then polls `launchctl print` until the service is gone (at most `GoneWithin`, 10s) before `bootstrap`, since a bootstrap straight after a
bootout fails with "5: Input/output error". Label `net.jasperfx.critterstack` (the one this box's hand-written agent used, so install replaces
it). A scheduled task, never a Windows service: a service's account has none of the user's `gh auth`. A token is never carried into the file.
⚠️ `ServiceCommandTests` run against a temp home and a fake runner only: nothing may install a service on the machine running the tests.

### `critterstack help`: critterstack's commands, not the host's

`Hosting/CliHelp.cs`, answered FIRST in `Program.cs`, before any host. `help`, `--help`, `-h`, `?`, `help <command>`, `<command> --help`
and a group named with no verb (`gate`, `warnings`, `model`: exit 2) list or describe critterstack's own commands (`CliHelp.Groups`);
a static command's usage is its `Usage` constant, a JasperFx one's (setup, import-event-model, model, db-compact) its `Usages`. JasperFx's
own `help` listed the ~27 host commands (`db-apply`, `resources` …) and none of the commands answered before the host, and a leading
`--help` started the server (`DefaultAddress.StartServes`). The host's commands still work: `critterstack help host` is JasperFx's list,
`critterstack help <host command>` its usage. ⚠️ A new command answered before the host gets a row in `CliHelp.Groups` (and
`docs/reference/cli.md`): `CliHelpTests` finds every static class with `Matches(string[])` and a `Usage` constant and fails for one
left out.

### Repositories are first-class, and are the first formal memory (2026-09-04)

`Coordination/Repositories/` — one stream per repo (`repo/{owner}/{name}`), asserted events
folded into `RepositoryRecord`: packages published/consumed, CI workflow names, repo-level
dependencies with reasons, and append-only markdown notes with By/At (the memory shape).
`RepositoryHandler` refuses nothing it was told about the world (no dependency cycle check —
deliberate); re-asserting a known fact appends nothing. **Gates** are repository facts
too: a build target an agent runs locally (`./build.sh CommitGate`), with what it composes.
Recorded by `declare_repository_gate`, replaced by name, and **never run by the server**: a person's or a
session's `critterstack gate run` is what runs one. Not a node kind either:
a node kind implies a derivable status, and a gate's result is not observable until something posts it. `RepositoryTools` is the
MCP surface; REST is read-only (`/api/repositories`). Repository events are NOT on
`CoordinationEvents.All` — they change no plan's derived status; add them when a repositories
UI wants live updates.

**Repository icons** (0.6.0, `Repositories/RepositoryIcons.cs` pure, `RepositoryIconStore.cs`): a repository's own favicon beside its name in the
SPA (`components/RepoIcon.vue`, `lib/repoIcons.ts`; bands, cards, needs chips, pills, the Table, Repositories, Agents, ready rows). `RepositoryIconService`
reads each known repository's tree (`RepositoryIcons.Known`: registered plus every valid plan's nodes) through the sweep's token, REST, once a day
(`CritterStack:RepositoryIconRefreshHours`), the blob only when its sha changed, standing down while the rate limit is spent; no token, no icons. `Pick`: `favicon.ico`
/ `.svg` / `.png` up to 512 KB, `docs/` first, then shallowest; ⚠️ samples, scratch, test, `*_Old` and node_modules folders and the ASP.NET / Vue CLI template
icons (`TemplateIcons`, by blob sha) are never a repository's (`a_template_icon_is_never_the_repositorys_icon`): JasperFx/jasperfx and wolverine carry
ASP.NET's byte for byte. On disk under `CritterStack:IconsPath` (`~/.critterstack/icons`), never the store. `GET /api/repositories/icons` lists only repositories with one
(so the SPA makes no request for the rest); `GET .../{owner}/{name}/icon` serves an SVG sandboxed (`Content-Security-Policy: sandbox`), since 5525 is
unauthenticated and an SVG opened on its own would otherwise run in critterstack's origin.

### Memories (2026-09-11)

`Coordination/Memories/` — the general shape the repository knowledge base was the first instance
of. One stream per memory (`memory/{id}`), asserted events with By/At (`MemoryRecorded`,
`MemoryRevised`, `MemoryRefiled`, `MemoryLinked`, `MemoryArchived`, `MemoryRestored`) folded into
an Inline `MemoryRecord` snapshot. Scope is a field (global / repository / plan / session, keyed by
slug or session id) so re-filing is an event; kind is the filing vocabulary (decision, gotcha,
convention, how-to, reference, todo); an immutable memory is memorizer's "record" archetype and
refuses revision. `MemoryHandler` decides under `[WriteModel]` and appends only news, exactly like
`RepositoryHandler`. Ids are minted by callers (lower-case, `-`/`_`/`.`, no slash).

**Recall is `IMemorySearch`**, the one memory read that needs a store feature. Its Fisher half,
`Persistence/FisherMemorySearch`, runs `PlainTextSearch` and `PrefixSearch` over the
FTS5 index `CritterStackStorage.ConfigureProjections` declares on title, body and the space-joined tags,
ranked by `bm25()` with the title weighted 3, tags 2, body 1 — those weights are in the index's
declaration order, so keep the two in step. ⚠️ **The prefix search always runs and is fused**: as a fallback for an EMPTY plain search, one whole-word hit anywhere hid
every longer form ("wolverine" missed "WolverineFx"). Whole words still rank first because a word is
a prefix of itself. It is handed `MemorySearchText.PrefixTerms`, the query's words only: the store's prefix search is
not safe for raw text (it finds nothing for `&`). `IMemoryReader` is the plain listing (scope, kind,
AND-ed tags, paging) and back-links. With an `IEmbeddingProvider` registered a vector leg joins it
over `MemoryEmbedding`; with none, recall is lexical-only, by design — most deployments have no
embedding model, and a recall that threw without one would make the memory context useless to them.

**The search surface is shared, and four local copies of it are gone** (on
JasperFx.Events.Vectors from jasperfx#846). What that bought, and what it did not:

- **Fusion is `ReciprocalRankFusion.Fuse`**, not a fourth copy of `1/(k + rank)`. It fuses BY KEY,
  which is the shape here: the FTS5 index is on `MemoryRecord` and the vector on `MemoryEmbedding`,
  so the legs meet on the memory id rather than on a document. `MemoryHit.MatchedBy` is NOT on
  `HybridMatch`, so it is recovered by membership of each leg — new code on a field agents read,
  and pinned by a test that a hit no keyword found must not report itself as `lexical`.
- **The vector leg goes through the document contract** (`IDocumentReadOperations.Search`). The
  lexical leg still names Fisher — bm25 column weights, `PrefixSearch` and `IsOneOf` have no
  spelling on the contract — and THAT, not vector search, is what keeps `FisherMemorySearch` under
  `Persistence/`.
- **`MemoryVectorProjection` declares rather than hand-rolls.** `VectorProjectionMap.MapFromAggregate`
  exists for exactly its case (`MemoryRevised` is a merge, so no function of the event alone can
  produce the memory's current text), and `VectorEmbeddingPlan` owns the fold, the hash, the skip and
  the batched call. Its triggers are `MemoryEventTypes.Relayed` itself, so a memory event added there
  cannot quietly stop re-embedding. ⚠️ The shared `HashOf` is LOWER-case hex where
  `Convert.ToHexString` was upper-case, so the skip misses exactly once per memory — one extra model
  call each, the next time an event touches it. **Not** a bulk re-embed, which is what this said at
  first (corrected since): the projection is Async and the daemon resumes from its stored
  progression, so nothing replays on upgrade and a memory nothing touches again is never re-embedded.
  ⚠️ The corollary bites anything else: a NEW field on `MemoryEmbedding` is never filled in for an
  untouched memory, so it needs a backfill of its own.

⚠️ **The search narrows IN the search, not after it**. jasperfx#843's `filter` runs before
the limit and before each leg's candidate depth. The failure it closes is not a short list but an EMPTY
one when every nearest match belongs to another scope: `HybridRecallTests` fails with `[]` against the
old code, and its wanted memory shares no token with the query, so the lexical leg cannot mask the loss.

The Fisher fix needed `MemoryEmbedding` to CARRY `ScopePath` and `Archived`, since a filter is over
the document being searched and those live on `MemoryRecord`. Measured rather than argued: filtering
by in-scope ids instead (`x.Id.IsOneOf(...)`) is flat to ~1k ids then falls off a cliff — 204ms at
5k, 690ms at 10k, 2.6s at 20k — where the scalar equality is 19ms over the same 20k, the same as no
filter. Tags still narrow after the fact in both legs, because a per-tag
`Contains` over a JSON array is the one shape not every store's LINQ translates alike.

⚠️ **Two traps come with that denormalisation, each with a test named for it.** A refile or an
archival changes the narrowing and NOT the text, so the content hash matches and the shared plan
skips it — the projection therefore writes narrowing on the skip path too, with no model call, or a
refiled memory stays filed under the scope it left. And nothing backfills an async projection's
documents on upgrade, so `MemoryNarrowingBackfill` (a hosted service, no model calls, idempotent)
repairs embeddings written before the fields existed; until it reaches them the search's filter
tolerates a null scope, which is the old behaviour for exactly those documents rather than a wrong
one. Both the service and the tolerance can be deleted when no store predating the narrowing fields is left.

**One tier, on this machine.** Memory lives in the local Fisher store and nowhere else; there is no
PostgreSQL tier. Shared memory for a team is CritterWatch's, not this tool's.

**The MCP surface is `MemoryTools`**: `record_memory`, `recall`, `get_memory` (with
`includeHistory` reading the stream through `MemoryHistory`), `revise_memory`, `refile_memory`,
`link_memories`, `archive_memory` / `restore_memory`, `list_memories` — relaying
through `bus.InvokeAsync<MemoryCommandResult>` and the reader/search seams, exactly as
`RepositoryTools` does. `record_memory` mints an id from the title when the caller supplies none.

**A repository note is also a memory.** `AddRepositoryNote` still appends `RepositoryNoteAdded` to
the repository's stream and, in the same transaction, `Storage.StartStream`s a memory with
Repository scope and a deterministic id (`RepositoryHandler.MemoryIdForNote`). One note system,
not two. ⚠️ The id is `note-{owner}--{name}-{n}`: a single `-` mapped `jasper-fx/marten` and
`jasper/fx-marten` to one id and the second repository's first note threw. An owner never has `--` (GitHub's rule,
and registration refuses it). Notes minted before keep `note-owner-name-n`. **Case never splits a repository**:
`RepositoryRegistry` looks slugs up case-insensitively, and registering a spelling that differs from a registered
one only in case is refused naming the registered one (`case_never_splits_one_repository_into_two`); existing
stream keys are untouched, so nothing migrates.

**The memories screen** (`/memories/:id?`; its tab shows only once `memories-store`'s `any` is true, from `/api/memories/facets?archived=true` or a `memory_changed` push, #57, and the console bar's tab likewise) rides REST twins of those tools in
`MemoryEndpoints`: `GET /api/memories` (list, filters as query: `scope` is a scope PATH such as
`repository/JasperFx/critterstack`, `kind`, repeated `tag`, `archived`), `/search?q=` (the same
`IMemorySearch` recall), `/facets`, `/{id}` (links both ways and the whole history), and POST
`/{id}/revise|refile|links|archive|restore`. **There is no
delete**: archive is the verb, because it can be undone and keeps the history. A purge, for
something that must not be kept at all, would be its own mechanism. Bodies render through
`MarkdownView.vue`, which walks marked's LEXER tokens into Vue nodes: no memory text ever reaches
the page as HTML, so raw HTML shows as the text it is and only http(s)/mailto/relative links
become anchors. The screen refetches on the `memory_changed` push, so an agent's MCP write shows
up live.

**Memory is reactive**. The six memory events ride the `critterstack-live` relay on their own
list, `MemoryEventTypes.Relayed`, and stay OFF `CoordinationEvents.All`: they change no plan's
status, so they must not wake the broadcaster or an `await_dependencies`. `MemoryChangeHandler`
turns each into a pulse on `MemoryChangeSignal` (carrying the memory's scope path, read from the
snapshot) and a `memory_changed` push through the SignalR accumulator. `await_memories` parks on
that signal for one scope — the repository slug of the node an agent holds — and returns what
arrived after `since`, the way `await_dependencies` parks on the coordination signal. A pulse
about another scope is skipped without a read.

### Claims are leased, and are event streams

A claim is a stream per plan node (`{plan}/{nodeId}`): `NodeClaimed` / `ClaimRenewed` /
`ClaimReleased`, folded inline into the `NodeClaim` snapshot. 30-minute default lease, renewed
by `report_node`; expiry is NOT an event — liveness is `ExpiresAt > now` at read time, so a dead
agent's claim evaporates by construction and a live one is held indefinitely. A claim optionally
names the Claude Code session it was made from (`NodeClaim.Session`), which is what makes that
expiry *explainable* rather than mysterious — see the roster above.

**A claim can carry a question**: `ask_person` (MCP) appends ASSERTED `QuestionAsked` to the claim's
stream — holder-only, live-only, one open at a time — and PARKS on the coordination signal until `QuestionAnswered`
or its timeout (default 1h), renewing the lease every 5 minutes because a parked agent is alive. The REST twin
(`POST .../nodes/{id}/questions`) does not park. A person answers from the card's **? answer** (`POST
.../questions/{qid}/answer`); ⚠️ no MCP tool answers (`an_answer_is_never_accepted_from_an_agent`), the question never
moves status (`a_question_never_moves_derived_status`) and dies with its claim (`a_question_dies_with_its_claim`).
`NodeStatusView.Question` feeds the card and the strip. A question carries the agent's `Recommended` default, `ask_person` parks
for up to 4h and a timeout appends `QuestionWaitTimedOut` (the question stays open; `questionId` re-parks it,
`QuestionWaitResumed`), so a question nobody is listening for says so. ⚠️ **One call parks at most 240s** (`AskPersonWait`, `CritterStack:AskPersonParkSeconds`): a client cuts a tool call off at its own timeout (300s is common) and the
worker then guessed, so past the limit it answers `pending: true` with the `questionId` and records nothing
(`ask_person_never_outlasts_the_clients_tool_timeout`); the answer says not to carry on with the recommendation while it
is pending, and to call again with the `questionId`.

**Answering an agent from critterstack** (`Plans/NodeConversation.cs`): one conversation per node, `GET|POST
/api/plans/{slug}/nodes/{id}/conversation`, built from the claim stream's questions. A reply goes to the question an agent is parked on in `ask_person`, on its
claim; with nothing waiting it is a 409. The SPA's top bar (`NeedsHumanAlert.vue`, `lib/personAlerts.ts`) counts `buildNeedsHuman` on every page,
questions first, and opens `AgentChat.vue` (one dialog, `stores/chat-store.ts`). Nothing notifies outside the page: no desktop,
webhook or chat notification.

**Working through what waits on you** (`lib/personQueue.ts` pure, `components/PersonQueue.vue`): the ⚑'s own list (`alertItems`), one item at a time from "Work through them" or any
item in its menu, with Previous / Next and ← → (j / k). A question shows `AgentConversation` (the chat's body, which `AgentChat` now wraps in its own dialog), a node of
yours has Mark done with its brief, and the rest opens where it is handled. ⚠️ The cursor is an item's KEY, never an index (`follow`): an item arriving ahead of you never moves you off what you
are reading, and when the item in front clears, for any reason, the queue moves to the next one that was after it.

**A plan run can have a lead agent** (`Coordination/Leads/`): the session supervising the run with the person,
first responder for its workers' questions and never the authority. `lead_plan` (MCP, the lead names its session) appends
ASSERTED `PlanLeadTaken` to the plan stream, refused while another lead's session is alive; `release_plan_lead` or a
person (`DELETE /api/plans/{slug}/lead`, the header chip's ×) appends `PlanLeadCleared`. Never exported. A question carries
`needs: agent | person` on `QuestionAsked`, settled when asked (left out: `agent` while the plan has a live lead, else
`person`). `QuestionRouting` is the pure rule: a question goes to the lead only when it is marked `agent` AND the lead is
alive, where alive is the session probe's answer when it sees the lead's session (running, idle or awaiting input; stopped is gone),
else heard from within ten minutes (`LeadPresence`, memory only): `lead_plan`, `await_questions`, `answer_question`,
`escalate_question` and every relay mark the lead's session heard (`QuestionRouting.IsLive`, #17). `await_questions` parks for the
lead's questions (every pass is a sign of life), `answer_question`
answers one (`QuestionAnswered.ByLead`), `escalate_question` flips it to `person` for good. `NodeStatusView.QuestionRoute`
and `PlanStatusView.Lead` feed the card ("? with lead"), the header and the strip (which leaves out lead-routed ones).
⚠️ Refused answers: `a_question_marked_person_is_never_answerable_over_mcp` and
`a_lead_whose_session_is_gone_never_leaves_a_question_unrouted`; #114's `an_answer_is_never_accepted_from_an_agent` is now
`..._that_is_not_the_plans_live_lead` and pins `answer_question` as the only answering tool. The lead holds none of the
person-only checkpoints of its own (`a_lead_holds_no_persons_checkpoint_of_its_own`), and critterstack still never launches it.

**The lead relays a person's controls** (decided 2026-11-09, reversing #120's "no MCP twin" on purpose; `Leads/LeadRelay.cs`,
`Leads/LeadRelayTools.cs`): every person-only control above has an MCP twin (`set_merge_policy`, `accept_partial`,
`mark_person_node_done`, `reverify_gate`, `accept_stale_gate_pass`, `allow_asserted_results`, `propose_base_fix`, `add_person_note`, `decide_review`, `set_repository_ci`, `set_gate_stand_in`) that ONLY the plan's
declared lead may call, while `QuestionRouting.IsLive` sees its session, sending the endpoint's own command. Each takes `relayFor` (the
person) and stores it as `By`, the lead as `RelayedBy` (`IRelayedDecision`, an optional field, so old streams fold), and the Activity reads
"merge policy now merge-on-green, relayed by net11-lead" by the person. `LeadRelay.WhyNot` is the one gate: refused for a non-lead
(`an_agent_that_is_not_the_plans_live_lead_can_never_relay_a_decision`), a gone lead (`a_lead_whose_session_is_gone_can_never_relay_a_decision`),
an empty or self-naming `relayFor`, a node the lead holds a live claim on (`a_lead_never_relays_a_decision_on_a_node_it_holds_itself`: a worker
still cannot merge or accept its own node), and a repository no node of the plan names. Still a person's
alone: a purge and clearing a lead. The old "no twin" tests now pin this rule
(`RelayedControls.OnlyTheLeadRelays`). Re-verify, allow-asserted, CI off, a stand-in and a sign-off read `by` from `?by=` or a JSON body (`PersonWord`, net11 gotcha 17).

**A claim can carry the holder's steps**: `declare_node_steps` / `report_node_step` (REST
`/api/plans/{slug}/nodes/{id}/steps[/{stepId}]`) append `ClaimStepsDeclared` / `ClaimStepReported`
to the claim's own stream. They are holder-only and live-only, and they die with the claim
(`Apply(NodeClaimed)` starts a fresh, empty list, so a lapsed agent's checklist is never
inherited). ⚠️ **They never move derived status.**
`ClaimStepsDerivationTests.every_step_reported_done_never_makes_the_node_done` is named for the
refused answer. A step's `runTag` is the one way its completion is OBSERVED: the roster shows the
latest run carrying it as `Evidence`, beside the agent's `State` and never in place of it. A
step reported running and untouched for a claim's default lease reads `Stalled`. Step events stay
OFF `CoordinationEvents.All`, like memory events, because they change no plan's status. `ClaimHandler`
decides (`[WriteModel(Required = false)] IEventStream<NodeClaim>`, appends explicitly, returns a
result); the MCP tools only `bus.InvokeAsync<ClaimResult>(new ClaimNode(...))` and relay.

### The store, and the discipline around it

Built 2026-08-21 (issue #2). **Fisher on SQLite, as the host's MAIN store**, registered in
`src/CritterStack/Persistence/CritterStackStorage.cs` — the one file allowed to say `using Fisher`.
`StoreDisciplineTests` scans the source tree to enforce that; everything else is written to the
`JasperFx.Events` seam (`GlobalUsings.cs` pulls in `JasperFx.Events.Documents`) and Wolverine's
store-agnostic handler surface: `[WriteModel]` / `[Entity]` / `Storage.AppendEvents`, projections
as self-aggregating `Projections.Snapshot<T>` documents with `Apply` methods (no projection class,
no store type). A second store is a twin of `Persistence/`, not a rewrite.

**Main store, not ancillary** (decided 2026-08-21, superseding the 08-17 ancillary plan): the
coordination context lives in the host's main store, registered by `AddCritterStackStore`. No
`ICritterStackStore` marker, no `[Storage(typeof(...))]` on handlers.

⚠️ **The add-on half of that decision is retired (2026-09-18).** It read "critterstack is either a
standalone application or an add-on to CritterWatch", the add-on shape contributing
`CritterStackStorage.ConfigureProjections` to CritterWatch's store. **critterstack is a standalone tool.**
Bundling it with CritterWatch is a commercial arrangement, not a technical one — and the
technical path was never as close as that sentence implied:

- `src/CritterStack` is `PackAsTool`. There is no library package for another host to reference.
- `ConfigureProjections` takes **Fisher's** `StoreOptions`, so it could only ever have joined
  CritterWatch's SQLite flavour — not the Marten/Postgres one that is its primary.
- Since the console folded in, this host binds a port, serves a SPA, runs the async daemon
  and hosts every MCP tool. That is an application, not a module.

What stays true: both stores use string stream identity and the same serialization choices, which
is why they still read alike to a human and to any future migration between them.

Two things learned the hard way: **handler classes must end in `Handler`** for Wolverine's
discovery — `ClaimHandlers` is a class handled by nothing, with no error; and
`chain.IsTransactional` is not proof a commit exists —
`ObservationRecordingTests.every_recording_and_claim_chain_actually_commits` is the gate that a
chain's generated code really ends in `SaveChangesAsync`.

### The store is the coordination bus (live updates, issue #3)

`CritterStackStorage` runs the async daemon (`DaemonMode.Solo`) and a Fisher → Wolverine subscription
(`PublishEventsToWolverine("critterstack-live", ...)`) that relays every coordination event
(`CoordinationEvents.All`) as an `IEvent<T>` message. `Coordination/Live/CoordinationChangeHandler`
turns each into a pulse on `CoordinationChangeSignal`; the `await_*` MCP tools park on that
signal (5s backstop tick) instead of a timer, and `PlanStatusDerivations` waits on it, debounces
250ms and re-derives every valid plan from one snapshot, ONCE per change (critterstack#22): the
derivation (`PlanDerivation`: the registry, the observations, the statuses) goes to every consumer
through `Next` / `Latest`. `PlanStatusBroadcaster` pushes `PlanStatusUpdated` — the same
shape as `GET /api/plans/{slug}/status` — through `SignalRBatchAccumulator` for any plan whose
derived status changed, and `SupervisorFeed` passes the same derivation. ⚠️ Never give a consumer
a load and a `PlanStatus.ForAll` of its own: two used to cost about 10% of busy time under a burst.
Every loop compares versions and sequences rather than only waiting on the next pulse, since
`BackgroundService` runs `ExecuteAsync` off the starting thread and a pulse can land before it waits.
`PlanStatusDerivationTests` count derivations through `PlanStatusDerivations.Count` on a rig with its
own signal and a `FakeTimeProvider`. Going through the store rather than the recording handler is what makes
it fire for events written by anyone (another process, a replay, the CritterWatch host). Wire
type names are the event's snake_case simple name (`SignalRBatchAccumulator.WireTypeName`);
`relayToStore.ts` folds `plan_status_updated` with `plansStore.applyStatus`, and `PlanView.vue`
keeps a 60s backstop poll only because a claim lease expiring is time, not an event.

### The supervisor event stream (critterstack#8)

`Coordination/Supervisor/`. One log with a cursor, read as SSE (`GET /api/events/stream`, `Last-Event-ID`), a JSON long poll
(`GET /api/events?since=&wait=`) and MCP `await_events`, at most 240s a call (`SupervisorWait`, `CritterStack:AwaitEventsSeconds`,
`ask_person`'s reason). Reference: `docs/reference/events.md`; contract version 1 (`SupervisorLog.ContractVersion`), a kind is added,
never renamed. It reports; nothing here starts, claims or merges.

- **Stored events are DERIVED, by diff** (`SupervisorFacts`, pure). A pass (`SupervisorFeed`, over every derivation the shared
  `PlanStatusDerivations` makes, and after 30s with none for what moves with no event: a red default branch, a spent rate limit, a
  lease running out; that pass reuses the latest derivation while it is fresh, `FreshFor` 5s with no change since, else derives
  alone) takes the derivation's `PlanStatus.ForAll` and observations into a set of facts (`pr/`, `issue/`, `base/`, `feed/`, `pin/`, `sweep/`, `node/`, `need/`,
  `assert/`, `session/`), diffs them against `SupervisorBaseline` and appends the events. Same derivation as the page, so the stream
  cannot say what the page does not, and it sees writes from anyone. ⚠️ The first pass a store ever sees is silent (everything would be
  "new"). Monitor facts are read from `ObservationStores.ObservedGitHub` / `ObservedNuGet`, never the assertion overlay, so a
  contradicted assertion never reads as a PR reopening.
- **Needs** are each own node's `Needs` (actor `person`), `Launch` `next` (need `claim`, actor `agent`) and stance `broken` (actor `any`),
  `need-appeared` / `need-cleared`, both stored.
- **The log** (`SupervisorLog`): stored events are `SupervisorEntry` documents numbered from 1 (`Seq`), appended in ONE commit with the
  new baseline (no gap or duplicate across a crash or restart). Ephemeral events (`ci-progress` from `CheckCountsCache`, `run-*` from
  `SupervisorRunSink`, `session-activity` at most once a minute) are numbered in memory per run (`Epoch`) and never stored. Cursor
  `{stored}.{ephemeral}.{epoch}`; a ring of 2,000 serves recent reads. A cursor whose ephemeral half cannot be served (another epoch,
  a plain number, off the ring) gets ONE `snapshot` of the ephemeral present, then the stored events; no cursor gets the snapshot with
  the open needs and the end; behind the retention floor, `truncated` plus a snapshot with needs. Retention 7 days / 20,000 events
  (`CritterStack:EventRetentionDays` / `EventRetentionCount`), trimmed hourly.
- **Asserted observations** (`assert_observation`, `POST /api/observations/asserted`): `pr-merged`, `issue-closed`,
  `package-published`, ASSERTED on `assertion/{id}` (`ObservationAsserted`, folded into the inline `AssertedObservation`). A pending one
  is laid over the observations in `CritterStackObservationReader` (`AssertedObservations.Overlay`: a merge also closes the issues the PR
  closes when its base is the default branch), so the waiting node advances; `NodeStatusView.Asserted` says so (and a contradiction,
  for a day; the card's chip). `AssertedObservationJudge` (signal or 15s) judges against what the sweeps OBSERVED:
  confirmed when observed, contradicted when a sweep READ the subject after `at` + grace (30s GitHub, 15 min feeds,
  `CritterStack:AssertedGitHubGraceSeconds` / `AssertedPackageGraceMinutes`) and did not see it. ⚠️ "Read", not "recorded": a sweep that
  sees nothing new appends nothing, so `WolverineObservationRecorder` notes every read in `ObservationReads` (memory). A feed answering
  with an error reads nothing. ⚠️ A `package-published` assertion is about the publishes its version would FINISH
  (`PlanStatus.PublishTakes`: `version:`, else a bump above the baseline, else a rehearsal's pack), never every publish of the
  package (#24, `a_package_assertion_is_only_ever_on_the_publish_its_version_finishes`); `AssertedObservations.Concerns` is the one
  rule the card's `Asserted` and the `assert/` fact's nodes read, whatever the state, so a confirmation names its node.
- **A plan filter keeps a session's events only for a session tied to the plan** (#25, `SupervisorFilter.About`): its claims, the
  nodes its stamped Bobcat runs were tagged for (the `session/` fact's nodes) and the plans it leads (`SupervisorFact.Plans`, the
  event's `plans`). Every other no-node event still passes. A run's `counts.total` is null while its size is unknown, never the
  count so far.

### Progress: named, nested steps (critterstack#51)

`Coordination/Progress/`. A script or an agent declares the steps of what it is doing and reports through them; the wire contract,
version 1, is `docs/reference/progress.md` (published first, for JasperFx/bobcat#905's client). ASSERTED events on `progress/{id}`
(`ProgressStarted`, `ProgressStepsAdded`, `ProgressReported`, `ProgressFinished`), folded into the inline `ProgressRecord` (steps kept
flat with their `Parent`; `ProgressViews.For` nests them, derives a parent's state from its children unless it was reported, and lets a
step with a `RunTag` follow the latest Bobcat run under it from `ObservationStores.Runs` / `LiveRuns`, memory only). `ProgressHandler`
decides (a report that changes nothing appends nothing; a finished progress refuses reports, 409; a client may name the id, so a start is
safe to repeat). Routes in `ProgressEndpoints` (a report's `total` is a `JsonElement`, so left out keeps and `null` clears), MCP twins in
`ProgressTools`, and `critterstack progress start|add|report|finish` (`Hosting/ProgressCommand.cs`, before any host, ⚠️ never fails the
script: exit 0 and a stderr line, and `start` still prints an id). The supervisor stream's `progress/` facts make `progress-started` /
`-step` / `-finished` on its next pass; `ProgressTicks` publishes the ephemeral `progress-tick` from the report path, one per step per 5s.
`ProgressRetentionService` removes one finished or silent past `CritterStack:ProgressRetentionDays` (7). The Agents page, a session's page and a
node's zoom draw it (`components/ProgressStrip.vue`, `lib/progress.ts`). ⚠️ It describes: nothing in a plan's derivation reads it
(`a_progress_never_moves_a_nodes_status`). Claim steps (`declare_node_steps`) are unchanged beside it. A node's CARD carries the newest running progress tied to it as one row (`lib/nodeProgress.ts` `progressByNode`, `NodeCardBody`'s `work`, `WORK_LINE` in `cardHeight`), which the plan page reads from `GET /api/progress?plan=` every 10s while some runs, else every 30s, since nothing pushes a report. Not built here: grouping a push gate's runs under its progress on `/runs` (Bobcat's, JasperFx/bobcat#915).

### Spoken updates (critterstack#53)

`Coordination/Voice/`. A progress report with `speak: true` (`ProgressEndpoints.Report`, `ProgressTools.ReportProgress`; the CLI goes through the
route) is offered by `VoiceOffers.OfferAsync` to `VoiceQueue` (memory, singleton) ONLY while `VoiceSwitch.Speaks`: its message, else note, else
step title and state, after `VoiceQueue.ShortName` of the session's name. The queue's rules each refuse a wrong answer: past `MaxWait` dropped, a
repeat collapsed, cut at `MaxLength`, one per agent per `PerAgent`. `VoiceService` says them one at a time through `ISpeechSink`
(`SpeechSinks.For`: `CommandSpeechSink`, `{text}` as ONE argument, no shell; `WindowsSpeechSink`, System.Speech in process; `NoSpeechSink`), and
clears the queue whenever the voice is off or muted. `VoiceSwitch` is memory: a restart goes back to `CritterStack:Voice:Enabled` (false). ⚠️ The
switch is a person's: `/api/voice/on|off|mute` are the first routes behind `LocalPersonRequest.Refusal`; the page sends the header with a constant
value (a name may not be ASCII), `critterstack voice` (`Hosting/VoiceCommand.cs`) sends it from the terminal; no MCP tool switches it
(`no_mcp_tool_switches_the_voice`). ⚠️ No test speaks: the service stands down unless Kestrel binds, `VoiceTests` use a fake sink, and
`SpecHost` sets `CritterStack__Voice__Command=none`.
**Later (critterstack#54)**: `VoiceEvents.Of` (pure) says a supervisor event (`checks-*` as `ci`, a question need, a failed progress, run, node or
merge as `failure`, `package-published`); `VoiceEventFeed` reads the stream from now on (`SupervisorLog.WaitAsync`) and offers the kinds
`VoiceSwitch.Events` holds (settings `Events`, none by default; `PUT /api/voice/events`) as `critterstack`, urgent ones (question, failure) ahead of
routine and never held back by the interval. `VoiceQueue.VoiceFor` gives each speaker a stable voice from `Voices` (`{voice}` in the command,
dropped with its flag when none); `QuietHours` refuses offers and drops what waited. `BrowserVoice` is a page's lease (30s, renewed every 10s):
while held, `VoiceService` hands messages to it instead of the sink, even with no voice here; the SPA's `lib/browserVoice.ts` elects one tab through
localStorage `critterstack.voice.browser`, polls `/api/voice/browser/messages` and speaks a sentence at a time (Chrome cuts long ones).

### The Timeline page (critterstack#52)

`Coordination/Timeline/`. `AgentTimeline.Build`, pure: every agent's lines, newest first, from each active plan's own Activity
(`PlanTimeline.LoadAsync`, its `claim` and `gate` lines only, so the two never disagree), the claims' questions, the Bobcat runs (one
line at a run's start saying where it stands now; `BobcatRun` keeps no finish time), each `ProgressRecord` (start, steps starting and
finishing, messages, finish) and the session journals' commits and PRs. Each line names its agent (the session's name, else its short
id), repository, plan and node, and its provenance. `GET /api/timeline`; `views/TimelineView.vue` (`lib/timeline.ts`) filters on the
client from `?agent=&repository=&plan=&kind=`, refetches on the plan and run pushes, and polls 15s. The tab is in App.vue and
`ConsoleShell.Bar` (the parity test keeps them equal). Each line carries `Plans` (critterstack#76): its own plan, a run's tagged active
plan, else the plans its session holds a claim in or leads (the supervisor stream's #25 rule); the page's plan filter (every valid plan
in the plans store) and its colour stripe read it (`lib/timeline.ts` `plansOf`, the line's own `plan` on an older server).

### The Event Model's halves

The store is Bobcat.Ui's `EventModelStore` (bobcat#799): one contribution per model and source, each push stamped with
its time and the optional `root`, `repository` and `branch` the producer sent; on its first start it migrates the fork's
`event-model.{source}.json` files (renamed `.migrated`). critterstack's layer is `Coordination/EventModel/EventModelHalves.cs`:
`GET /api/event-model/halves` (the canvas's "N halves" drawer) judges `store.Models()`. A merged half (one naming the model
the bare `GET` serves) last pushed more than `CritterStack:EventModelStaleAfterDays` (default 7) before the newest half of
its model is flagged, with a banner. ⚠️ A FLAG, never a drop (`a_stale_half_is_flagged_and_still_merged`): a host export is
pushed far less often than the spec halves. A merged half from another repository than the newest half, or another root
of the same one (`repository` resolved from `root` through `IRepositoryIdentity` when only the root came), is flagged in
the same `Stale` reason. ⚠️ Judged only on what BOTH pushes said: a half naming no provenance, or a newest half naming
none, is never flagged by it. Every model's halves are judged within their own model (the page picks any model, #58), and a
half whose rooted `root` is gone from this machine is flagged (`EventModelHalves.RootIsHere`); `Merged` still means the model the
bare read serves. The page counts `shownHalves` only, and **Forget** removes
every half of a model through the same DELETE. Each half carries its own slice count (`EventModelSourceSummary.Slices`), and a person removes
one through Bobcat.Ui's `DELETE /api/event-model/{source}?name={model}` (the drawer sends the model: one source may push
halves of several models); its next push brings it back.

**critterstack's own half** (critterstack#71, `Coordination/EventModel/OwnEventModel.cs`): `OwnEventModelPublisher` assembles the "critterstack"
model from the host's own sources (`EventModelDiscovery`, what `EventModelSpecs` assembles minus the spec assembly's half) once the host
has started and stores it as source `default`, repository `JasperFx/critterstack` (root only when running from a critterstack checkout),
unless the stored half is the same descriptor. Registered only for a start that serves, and it stands down unless the server binds with
Kestrel, so a test host never writes to this machine's store. ⚠️ The host half carries a slice per HTTP endpoint too (query slices),
and leaves out every slice whose handler or endpoint is a type of the composed Bobcat.Ui assembly (critterstack#74): Bobcat's are Bobcat's.
`OwnEventModelSpecs` pins it.

### The Event Model tools' warnings

`wolverine scaffold --json` (wolverine#4928) and `critterstack import-event-model --json` (bobcat#454, here since #6) each write what they
could not decide, with stable codes. A person pipes either into `critterstack warnings push` (`Hosting/WarningsPush`, answered
before any host is built, like `gate exec`; it also prints the warnings as text) or curls it to the OPEN
`PUT /api/event-model-warnings[/{source}]`, beside the Event Model wire. `Coordination/EventModel/ModelWarnings.cs`:
`ModelWarningParser` reads both shapes into one `ModelWarning` (told apart by `notices` vs `callouts`), keeping scaffold
kinds `Edit` / `UnknownTrigger` / `Skipped` / `Warning` and every import code except `spec-project-file-kept` and
`merged-*`; `ModelWarningStore` keeps the latest report per source as `model-warnings.{source}.json` in the console data
path. A push replaces its source, so fixing and re-running is what clears a warning (observed). A person's dismissal
(`POST /api/event-model-warnings/dismissals`, `DELETE …/dismissals/{key}`) is the one assertion. ⚠ Refused answers:
`a_rewording_never_turns_one_warning_into_a_new_one` (the key is tool, code, subject and where, never the message) and
`a_dismissal_never_outlives_the_warning_it_was_about` (a push drops its source's dismissals for warnings it no longer
reports). `model_warnings_changed` refreshes the Event Model page's "⚠ n warnings" drawer, the slice drill-down and a
plan's slice card badge (`NodeStatusView.Slice`, `?slice=` deep link). ⚠ The import's tool id stays `bobcat-import`
(`ModelWarningTools.Import`) though the command moved: a dismissal's key carries it.

### The board import: `import-event-model` and `model import` (critterstack#6)

`ModelImport/`, both answered in `Program.cs` before any host is built (files into files, so the application written into
need not compile, which is why the command left Bobcat). **Only the command moved**: the reader, segmentation and C#
writer are `Bobcat.EventModel` (pinned with the other Bobcat packages), whose stub layout `write-specs` also reads.

- **`critterstack import-event-model`** (`ImportEventModelCommand`, `BoardImport`) is Bobcat 1.2.4's
  `ImportEventModelCommand` ported: the SAME flags, short aliases (`-m -n -o -f -u`, the rest long-only), refusals, exit
  codes and `--json` body (the library's `ImportJson`, so every callout code is Bobcat's). `BoardImport.RunAsync` writes to
  the writers it is handed, never the console, so tests read it and `model import` captures it. `--url` pushes the model
  with `PushProvenance` (root, `owner/name` and branch, read with Bobcat.Ui's `GitRemotes`, so the app takes no Bobcat
  core). ⚠️ **It pushes under its OWN source, `import` (`BoardImport.DefaultSource`; `--source <name>` renames it), never the
  bare `PUT /api/event-model`, which is source `default`, the application's own export**: a push replaces only its own
  (source, model) half, and the import's one chapter used to replace the host's whole half (#27, 115 slices read 84). Fixed, not
  file-named, so a board exported again under a new name replaces its old half. `model import` passes `--source` to the import
  step only. `EventModelImportHttpSpecs` runs the import against the booted host: the halves list both and the canvas is the union. `ImportEventModelCommandTests` pin the flag surface (`FlagsOf`, read off the usage graph as Bobcat's
  `ShortFlagTests` did) on copies of Bobcat's boards (`CritterStack.Tests/Fixtures/boards`).
- **Titles resolve by label on every format** (critterstack#78, Bobcat 1.3.5, bobcat#935). `BoardImport.LabelsOf` scans the
  `[EventModelLabel]`s under `--out` once (`ImportLabels.Scan`) and hands them to all four paths: `EventModelImport.Run` through
  `EventModelImportOptions.Labels` for emlang and eventmodelers.ai, and ⚠ `DcbPlaygroundReader.ToCurated` / `EsdmReader.ToCurated`
  directly, since those lower the model BEFORE `Run` and a call without labels silently resolves nothing (what #78 fixed). The
  `title-matches-no-label` / `title-label-ambiguous` callouts arrive in the report lines and `--json` with no work here. A field
  callout's `field` is part of its warning key (`ModelWarningParser`), added only when present so every other key is unchanged:
  without it, the fields of one type collapsed into one warning. `ImportLabelTests`: one board per format (Bobcat's `typed.json`
  and `tool-lending.dcb.json`, the ESDM guide's MIT model with its licence) plus a no-labels theory over all four. ⚠ Never add
  the Nebulit eventmodelers.ai demo here: it is CC BY-NC.
- **`critterstack model import <board> --project <app>`** (`ModelCommand`, `ModelLoop`; `model plan` is the other verb,
  below): the import, then
  `dotnet run --project <app> -- write-specs <board> …` with the import flags AS GIVEN plus `--store` / `--acts`, then
  `-- scaffold`, as child processes (`ChildRunner`; critterstack references no Wolverine to run them). Stops at the first
  failing step with its exit code (`ModelCommand.RunAsync` returns it in place of JasperFx's 0/1); `--dry-run` prints the
  three commands; `--json` hands `--json` to each step and writes one `{exitCode, failedStep, steps}` object. The verb is a
  string argument, not an enum: JasperFx's generated parser reads an enum case-sensitively. It runs only what a person
  typed (the rule of thumb). `ModelImportLoopTests` fake the children.

### Plan from the model: `model plan` (critterstack#7)

`Coordination/Plans/PlanFromModel.cs`, pure, two halves. `Derive(EventModelDescriptor, options)` → a `DerivedPlan` (the
document parsed back through `PlanParser`, its YAML with no `color:` so a new plan takes the server's, `GroupedBy`, `Notes`): a
`slice` node per slice (`IdFor` kebab id, `-2` on a clash in model order; `slice`, `pattern` (read from the shape and said when
missing), `domain`, `specs` sorted), a `test-run-gate` `gate-{group}` per module or chapter (Auto: module when EVERY slice names
one, else chapter when any does, else module when any does, else one gate for the model) with a brief and the `--repo`, and a
`review` depending on every gate. Edges: view → slices emitting an event it consumes; automation → slices emitting or publishing
its `ConsumedEvents` / `TriggerType`, or an event whose name matches its `TriggerLabel` (a board's automation carries only the
label); query → views projecting its `ReadsFrom` / `ReadModelTypes`; command and translation → none. An edge closing a cycle is
left out and noted. `Merge(derived, stored, workedOn, options)` folds it into the stored plan and its YAML goes through the
ordinary `ImportPlan` diff, so ⚠ an unchanged model appends NOTHING. ⚠ A slice only derived from code that binds no specification
(`IsDerivedOnly`: no Declared rung, an unattributed slice counting as declared) gets no node, is in no gate and is listed in
`DerivedPlan.LeftOut` / `leftOut` (critterstack#23: GET routes, inline snapshots and trigger events read `unrealized` forever and
held every gate); `IncludeDerived` (`--include-derived`) brings them back. Every slice still takes its id, so leaving some out
never renames a kept node. The model owns slice / gate / review nodes and the edges
BETWEEN them; a person's nodes, header and edges to non-model nodes stay, and on a model node every field the model has no word on
(`carry`: brief, steps, repo, uses, agent, model, skills, assignee, exclusive, reverify). ⚠ A model node the model no longer
derives is removed only when `workedOn` is null and no remaining non-model node depends on it
(`a_slice_dropped_from_the_board_is_never_removed_once_someone_worked_on_it`). Refused: a node of another kind on a derived id, and
a stored plan sharing no slice with the model that would lose nodes.

`PlanFromModelRun.RunAsync` (`PlanFromModelEndpoints.cs`) is the one server path: `POST /api/plans/from-model` and the
`plan_from_model` MCP tool (`FromAgent`). It reads `EventModelStore.Read(model)` (or a `descriptor` in the body), defaults the
gates' repository from the model's halves when they name one (`RepositoryOf`), and `WorkedOn` is a claim ever (released or
lapsed: `ClaimSnapshot.Latest`), a gate run, a submitted review, or another plan's qualified dependency. `critterstack model plan`
(`ModelImport/ModelPlan.cs`, answered before any host like `model import`) posts to it; a model file and `--dry-run` with no
server derive locally as a new plan. Never builds or runs the application, and starts no work.

**Each gate's test step comes from the spec run's half** (critterstack#28, `Plans/SpecProjects.cs`). A spec run pushes its half
under `EventModelStore.SpecSourceFor(assembly)` with its checkout as the push's `root`; `SpecProjects.Find` (the one impure part,
in `RunAsync`) reads every non-`default` half of the model whose root is on this machine, finds the ONE `*.csproj` under it (depth
6, skipping dot folders, bin, obj, node_modules) whose `AssemblyName` (else file name) gives that source, and records its path from
the root, the namespaces its `.cs` files declare, its framework (package references, through `StepChecks.PropertySources`) and the
push's repository. `Derive` (`stepsFor`, pure, `PlanFromModelOptions.SpecProjects`) gives a chapter gate a `specs` step per project
holding it: `dotnet test --project {path} --filter-namespace {ns}`, `ns` being Bobcat.EventModel's `ModelLayout.NamespaceFor(assembly,
ChapterFolder(chapter))` (write-specs' layout) or the one declared namespace ending at that segment, ONLY when the sources declare it
and the project is xUnit; the model's single gate runs each project unfiltered; a module gate, a chapter gate of slices naming no chapter,
and no project at all get no step. The gate's `repo:` is the projects' repository unless `--repo` names one (then a project pushed
from another is ignored). Every gate left without a step is `DerivedPlan.NeedsStep` / `PlanFromModelMerge.NeedsStep` / `needsStep`
(`GateWithoutStep`, with why), said by `ModelPlan.Describe`; `Merge` computes it from the MERGED gates, so a person's step clears it.
⚠ `carry` keeps any stored steps, so a re-run never replaces a step a person edited (`a_re_run_never_overwrites_a_step_a_person_edited`),
and a gate made before the half existed takes the step on the next run. Evidence or nothing: a namespace not in the sources is no step,
never a guess (`PlanFromModelGateStepTests`).

## Not built yet

- **A warm snapshot behind `IObservationReader`.** Every request loads the documents today,
  which is fine for a localhost tool and honest about where the record lives, except spec evidence,
  which `SpecEvidenceMemory` keeps level with its stream (#18) because it was the one large document.
- **Full transcript capture.** Session memory is captured at metadata depth (below); the
  turn-by-turn transcript is a later opt-in, once a projection wants it.

## Naming conventions

Carried over from Bobcat, and they are load-bearing there:

- **Pascal casing for all public or internal members** — `SweepAsync()`, `LatestFor()`.
- **camel casing for all private or protected members** — `gateNode()`, `_gate`, `keyFor`.

Accessibility is visible at every call site: an uppercase call reaches outward, a lowercase one
stays inside the type. Private instance fields keep the `_` prefix. Types stay Pascal
regardless of accessibility.
