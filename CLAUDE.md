# CLAUDE.md

Guidance for Claude Code (claude.ai/code) working in this repository.

## What is Stoat?

The AI agent coordination tool for the Critter Stack: a cross-repo dependency DAG over GitHub
issues, PRs, NuGet publish/consume steps, and test-run gates, plus the MCP surface agents use
to find ready work, claim it, and block on upstream instead of polling.

Split out of Bobcat on 2026-08-09. All design decisions of record live in
`research/agent-coordination-design.md` in the private JasperFx/stoat repository (this repository started as a snapshot of it on 2026-11-30, without `research/`) — read it before
changing the model.

## Build & Test Commands

```bash
dotnet build stoat.slnx
```

```bash
dotnet test --project src/Stoat.Tests/
```

The host-backed tests (`ClaimHandlerTests`, `ObservationRecordingTests`, `ClaimToolsTests`) stand
up a real Wolverine + Fisher host on a throwaway SQLite file each via `StoatHost` — no docker, no
services, a host per test. ⚠️ `StoatHost` turns off `hostBuilder:reloadConfigOnChange`: the config file watchers rooted
every disposed host and used up inotify instances. The other root was JasperFx.Events: a stopped daemon's subscription
agents kept their heartbeat timer queued, so Stoat.Tests held every host it ever booted (13 GB, OOM-killed in a 13 GB
sandbox). JasperFx 2.90.2 fixed that upstream (jasperfx#1022; every pin since, 2.91.0 now, carries it), which is why
`StoatHost` no longer disposes the agents by reflection. With both and Static codegen below, the suite peaks under 1 GB of
physical footprint. The app itself keeps its store at `~/.stoat/coordination/stoat.db`
(`Stoat:DataPath` / `Stoat:ConnectionString` override).

**Stoat runs on Static codegen** (decided 2026-11-01, stoat#202), in `Program.cs` and `StoatHost`. Handler and endpoint code
is committed in `src/Stoat/Internal/Generated` and nothing compiles at run time. After changing a handler, an endpoint or
anything that shapes a chain, run:

```bash
./build.sh Codegen
```

`CodegenCheck` (in `CommitGate` and `tests.yml`) rewrites the folder and fails if that changed anything, leaving the new code
for you to commit. It stops stale code and it is what refuses an invalid chain, because `codegen write` assembles every chain
where Dynamic only assembled the ones a test reached. The output is the same with pollers, a token, Development or
`Stoat:LiveUpdates` off. `stoat-console` is not packed, boots one host a process and stays Dynamic.

⚠️ Why it is not Dynamic, for anyone tempted back: every compile builds a new `AssemblyGenerator`, which reads the whole
reference closure (277 DLLs, 117 MB) through `MetadataReference.CreateFromFile` into native memory (`AllocHGlobal`) and never
disposes it, so only a finalizer frees it, after a gen2 the GC has no reason to run: it cannot see native memory, and on a
128 GB box its high-memory threshold is 121.6 GB. A host per test made about 1,100 compiles, so about 130 GB. It was garbage,
not a leak: after a forced gen2 the managed heap was under 450 MB. `DOTNET_GCHeapHardLimit` takes effect and does not help,
since it caps only the managed heap. The fix belongs in JasperFx.RuntimeCompiler (jasperfx#1110): one shared reference per DLL
path took the same run to a 1.8 GB peak.

⚠️ **On macOS measure physical footprint (`top -stats mem,cmprs`), never RSS.** The system compresses and swaps a runaway, so
RSS FALLS as it grows: one run read 18 GB of RSS at 100 GB of footprint, with swap going from 15 GB to 46 GB in 20 seconds.

**Every spec is an xUnit test now** (Bobcat 0.41.0, bobcat#471). Bobcat 0.50.0 deletes the Gherkin
lane, so Stoat went first: the nine `.feature` files are projected specs, `Stoat.Specs` (the Bobcat
Gherkin runner with its own `Main`, which `dotnet test` silently skipped and CI had to run as its
own step) is gone, and `dotnet test --solution stoat.slnx` runs everything. Two spec projects, one per host:

- `Stoat.ProjectedSpecs` -- the coordination host. Node Claims and the composed Event Model
  assertions (both Gherkin until 0.41.0), plus the specs that were always C#: nested payloads,
  HTTP wire shapes, pure merges.
- `Stoat.Console.Specs` -- the run console, end to end over `POST /api/ingest` and the read
  routes. Live Runs, Retries, Ejection, Exports, Foreign Runs and Event Model; Gherkin on
  `Bobcat.Mtp` until 0.41.0.

Both state the MTP properties themselves (the names do not end in `.Tests`), so `dotnet test` runs them:

```bash
dotnet test --project src/Stoat.ProjectedSpecs/
dotnet test --project src/Stoat.Console.Specs/
```

How a projected spec reads: a method name IS the scenario title, `[BobcatFeature]` names the
feature, and `[BobcatSpec(typeof(TheCommand))]` (or `[Fact]` + `[BobcatSlice]`) binds the slice.
The spec identity is `{Feature}/{method name with spaces}`, so punctuation a method name cannot
spell is gone from it, unless `[BobcatSpec(Name = "...")]` (Bobcat 0.50.0) states the scenario name
verbatim. The three Node Claims titles with an apostrophe or a dash in them do that, so their
identities are the ones the Gherkin feature had, and `EventModelSpecs` asserts the original. BOBCAT036
fails the build when two specs end up with one identity.

- **`StoatSpec`** is Bobcat core's `CritterStackSpec` (the store-only Given/When/Then vocabulary)
  over the shared host, plus `WhenReceived(command)`: the Wolverine act Bobcat core cannot have.
  It restates `[EventModelRole(SliceRole.Command, ...)]` because the generator reads the roles off
  the method a test calls, never what that method calls. That is what puts the command, aggregate,
  emitted events and read model on the Event Model, where the Gherkin type captures used to, and
  `CritterStackScenario` records the touched types for each run's evidence. `NodeClaimSpecs` rides
  it. Since Bobcat 1.0.0-rc.2 `CritterStackSpec` / `CritterStackScenario` ship in **WolverineFx.Bobcat** (bobcat#744,
  wolverine#5082, same namespaces), so `Stoat.ProjectedSpecs` references it; no other project does, and the Stoat app
  still references no Bobcat. Its WolverineFx floor moves every WolverineFx pin with it (6.55.1 with Bobcat 1.0.0,
  JasperFx 2.96.0, Fisher 1.24.1).
- **`StoreSpec`** is the older home-grown vocabulary (`GivenEvents` / `WhenReceived` /
  `ThenEventIsEmitted` / `ThenNoEvents` / `ThenCommandRefused`) as `[BobcatStep]` helpers, from
  before Bobcat shipped a projected store vocabulary. It diffs one named stream where `StoatSpec`
  reads the store's high-water mark, and its helpers stamp no roles. Prefer `StoatSpec` for new
  specs. Keep `StoreSpec`'s helpers non-generic: an interceptor cannot be generated for a generic
  helper, so the aggregate is a `Type` argument.
- **`ViewerSpec`** is the console suite's vocabulary, the old `ViewerSteps` grammar module with the
  same `[Given]` / `[When]` / `[Then]` sentences. Every Then that used to RETURN a value for the
  Gherkin runner to compare takes the expected value as an argument and reports through
  `SpecAssert`, throwing when no recording is open so a check can never pass by having nowhere to
  report. Tables are `StepTable` literals built with `TableRunner.BuildRows<T>`. Helpers are
  `internal`, never `protected`: the interceptor that renders a call is an extension method.
- One booted host per assembly (`SpecHost`, `MonitorHost`), an xUnit assembly fixture booted with
  Alba directly (Bobcat.Alba is deleted in 0.50.0), reset before every test, so both assemblies run
  **serially**. xUnit promises no order, so a test that needs "nothing published yet" says so:
  the console's Event Model specs call `MonitorHost.ForgetEventModelAsync()` first.
- `EventModelSpecs` assembles the "Stoat" model from the host's sources plus this assembly's own
  generated `BobcatEventModelSource`. A projected run attached to a console PUTs its spec half to
  `/api/event-model/{source}` once per run bracket (Bobcat 0.50.0, bobcat#488/#491; the producer
  was the Gherkin runner's before that). `SpecEventModelPublishingTests` in Stoat.Console.Tests
  watches it end to end: the bracket resolves its console once per process, so the run under test
  is a CHILD process, the same assembly filtered down to `WalletSpecs` with `BOBCAT_MONITOR_URL`
  aimed at a fake console. That includes the rule that a half naming a different model is withheld
  rather than allowed to hide the host's half.
- ⚠️ Both spec hosts point `Stoat:PlansPath` at an empty temp folder. Unset, it falls back to
  `~/.stoat/plans`, and the startup import seeds this box's real plans into the throwaway store,
  racing the first reset. Likewise `BOBCAT_MONITOR_DATA`: unset, every run a spec ingests lands in
  `~/.bobcat/monitor/runs` and the box's own Stoat replays it on its next start.

```bash
dotnet run --project src/Stoat
```

```bash
cd src/Stoat.FrontEnd && npm install && npm run dev
```

The frontend's checks, exactly as CI runs them:

```bash
cd src/Stoat.FrontEnd && npx vue-tsc -b && npx vitest run
```

⚠️ **`vue-tsc -b`, never `vue-tsc --noEmit`.** The root `tsconfig.json` is `"files": []` with
references to the app, node and vitest configs, so `--noEmit` against it type-checks NOTHING and
passes. That is how main went red for five pushes (2026-10-02, from the run buttons on): the check
run by hand was vacuous, and CI's `-b` was not. The vitest config has `lib: []`, so a test reaches
the DOM through `@vue/test-utils` (stub `teleport` for a dialog), never through `document`.

⚠️ **`global.json` pins the .NET 10 SDK** (`10.0.403`, `latestFeature`, the `10.0.x` CI installs). Under the 11.0.100 SDK a box
defaults to since the .NET 11 train, a Debug build of `src/Stoat` dies in StaticWebAssets ("scoped css bundles do not have
matching endpoints: _framework/Microsoft.NET.Sdk.BlazorWeb.HotReload…"), which stops `./build.sh Codegen` and so CommitGate. The pin
and CI move together with Stoat's own TFM move (`stoat-tfm` on `critter-stack-net11`).

Tests run on **Microsoft.Testing.Platform**, not VSTest — `Directory.Build.props` sets
`OutputType=Exe` + `UseMicrosoftTestingPlatformRunner` for any `*.Tests` project, so a new test
project cannot silently fall back. `global.json` puts `dotnet test` in the platform's own mode
(`"test": {"runner": "Microsoft.Testing.Platform"}`), which collects every project whose
`IsTestingPlatformApplication` is true (the xunit.v3 package sets it on every project that
references it). So the project or solution is named with an option and test-host options follow
directly, with no `--` separator. The old positional form fails with "Specifying a solution for
'dotnet test' should be via '--solution'", and `--filter "FullyQualifiedName~X"` is long gone:

```bash
dotnet test --solution stoat.slnx
dotnet test --project src/Stoat.Tests/ --filter-class "*PlanStatusTests"
```

**Versions that move together:** `xunit.v3` 4.0.2 on `Microsoft.Testing.Platform` 2.5.1, the pair
Bobcat.Xunit 0.60.0 builds against (bobcat#470). A 3.x `xunit.v3` beside a 2.x platform dies at run
time with a `TypeLoadException` on `IDataConsumer` from xUnit's auto-registered MSBuild extension,
which is why both sat at 3.2.2 / 1.9.1 until Bobcat moved. xUnit 4 also turned
`CollectionBehavior(DisableTestParallelization = true)` into a compile error; the two spec
assemblies say `[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]`. A
helper project that references the platform or xunit core without being a test host needs
`IsTestingPlatformApplication=false`, or `dotnet test` collects it (Stoat has none today).

## Security — no authentication, so this machine only

Stoat is MIT and free: there is no licence gate, and nothing checks a key. What it does have is a server with
**no authentication** on either port, and any web page open in a browser on the box can send requests to
`localhost`. Three controls, all in `src/Stoat/Security/`, are what stand in for a sign-in:

- **Loopback by default** (`ListenAddresses`). With nothing configured the host binds `http://localhost:5526` and
  the run receiver on `localhost`, so no other machine can reach it. `ListenAddressesTests` pins that no default
  address is reachable from another machine, and `LocalRequestGuardHttpSpecs` that the booted host asked for loopback.
- **Local requests only** (`LocalRequestGuard`, first in the pipeline in `Program.cs`). A request is local when it
  comes from a loopback address (or none, in process) and carries no `X-Forwarded-For` / `Forwarded` header: a
  reverse proxy on the box forwards for someone else. Anything else is a 403 naming the setting, on every route:
  the API, `/api/mcp`, the SignalR hub and the page.
- **A person on this machine, on Stoat's own page** (`LocalPersonRequest`), for a route that starts or shapes a
  process here: `LocalRequestGuard.IsLocal`, a loopback `Host` (DNS rebinding), the page's `X-Stoat-Person` header (a cross-origin
  page cannot send it without a CORS preflight, and Stoat configures no CORS) and, when the browser sends `Origin`,
  the server's own. No route asks it today, since nothing in the server starts a process; `LocalPersonRequestTests` pins the check.

**Serving other machines is an explicit opt-in, in two steps**: an address they can reach (`ASPNETCORE_URLS`, or
a reverse proxy on the box) AND `Stoat:AllowRemoteRequests=true` (`Stoat__AllowRemoteRequests`). A wider address
alone serves nobody new, and startup says so (`ListenAddresses.Notice`); with both, startup warns that the server
is open with no authentication. ⚠️ Opting in never reaches `LocalPersonRequest`: a request from another machine is
never a person here (`a_server_told_to_serve_other_machines_never_takes_one_for_a_person_here`).

A new route that starts a process, or does anything else only a person at this machine should, calls
`LocalPersonRequest.Refusal(context)` first and gets a test named for each refusal. Everything else is covered by
the guard with no per-route code.

`GET /api/about` (`Hosting/AboutEndpoints.cs`: version, docs, release notes) is what the SPA's About dialog
(`components/AboutDialog.vue`, the topbar's ⓘ, `lib/about.ts`) reads, and what `stoat setup`, `stoat db-compact`
and `PackSmoke` ask to see whether a server answers. Docs links go through `lib/docs.ts` (`docsLink`, and
`pageDocs` for the topbar's Docs link per page).

## Architecture

### The core stance: observe, never own

Stoat is a **read model**. It never owns issue, PR, package, or test state — it folds
observations into projections. Two provenances, kept distinct on every event:

- **Observed** — emitted by pollers (GitHub, NuGet, Bobcat). Idempotent by construction:
  change-detection against the last-observed state, so a re-poll never appends a duplicate.
- **Asserted** — emitted by agents via MCP (claims, notes). Append-once by nature.

The dashboard can always answer *"does the plan believe this because GitHub said so or because
an agent said so."* Anything a poll can observe comes from the poll — a crashed agent's issue
must not render "in progress" forever.

**A plan is a work queue, and Stoat starts no agent session.** A person, or an agent supervising for
them, works it through the MCP tools and their REST twins: `next_ready_nodes` (or `/api/plans/ready`)
says what is free to take, `claim_node` / `report_node` / `release_node` hold and hand back a node,
`stoat gate exec` / `gate run` prove a gate, and the `await_*` tools park on upstream. Stoat records
what it is told and observes the rest; it launches, steers and merges nothing.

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

⚠️ **The two Bobcat events carry what changed, never the whole window** (stoat#93/#94, after the
store reached 31.8 GB on one box). A running suite's progress is not a change (`BobcatRun.Settled`
drops it), `BobcatRunsChanged` is the runs added or changed plus the ids removed, and
`SpecEvidenceChanged` is only the verdicts that move the fold. `ObservationDeltaTests` pins the one
property that makes it safe: folding the changes gives back exactly what folding the whole window
did. The old `BobcatRunsObserved` / `SpecEvidenceObserved` still fold, for streams written before.

**When the sweep cannot see GitHub it says so** (stoat#168, `GitHub/GitHubSweepHealth.cs`). With no `Stoat:GitHubToken`,
`GITHUB_TOKEN` or `GH_TOKEN` the token is `gh auth token` (`Stoat:GitHubTokenFromGh` false turns it off; the spec hosts do).
A spent rate limit (`GitHubRateLimit.SpentUntil`: GraphQL `RATE_LIMITED`, or 403/429 with no points left) pauses every sweep
until the reset, logged once; before, one server asked every 60s and logged 15,671 stack traces. A never-observed issue, pr
or consume node carries the reason (`ObservationStores.GitHubProblem`) instead of a bare `unknown`; one observed before keeps
its last observation. Since stoat#151 (part 2) the reason is on the plan too (`PlanStatusView.GitHubProblem`, only for a plan with
issue, pr or consume nodes; the plan page's banner), and it also covers GitHub's secondary limit (a 403 saying so, points
left or not) and a sweep failing for any other reason, by repository and since its FIRST failure, cleared when that
repository answers (`GitHubSweepHealth.Failed` / `Answered(repo)`). Manual interdiction is not built (on the .NET 11 train), and a REST fallback was dropped (decided 2026-10-30): the sweep's cost fell far enough.

⚠️ **The sweep's GraphQL cost is the box's budget** (stoat#169). GitHub charges for every connection call a query COULD
need, so `annotations` inside 10 closing PRs × 50 contexts made bobcat's query cost 594 points (27 without), once a minute,
against 5,000 an hour shared with every `gh` call on the box. The sweep reads no annotations: `GitHubGraph.FailingCheckRunIds`
→ `AnnotationsQuery` (`nodes(ids:)`, ~1 point per hundred) for FAILING runs only, each once (a completed run never changes),
merged back by `WithAnnotations` so the parsers read one shape. A settled reference (closed, merged, missing) is read every
`SettledEvery` (15 min), an open one every sweep. The query asks `rateLimit`, and one costing over 100 is logged. Measure
a query change with `rateLimit(dryRun: true)` before shipping it.

**A PR's facts are split by how fast they move** (stoat#129, #130, #132). One GraphQL query reads them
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

**Observed streams are compacted; asserted ones never are** (stoat#95). Nothing derives from an
observation stream's history (status reads the inline snapshots), so `ObservationCompactor`
replaces it with one `Compacted<T>` event plus the newest N: daily in the server
(`ObservationRetentionService`, `Stoat:ObservationHistoryEvents`, default 100) and offline with
`stoat db-compact`, which also checks every stream rebuilds to its snapshot and runs `VACUUM`.
⚠️ **In batches of 25, never in one call**: a compaction fetches every event it replaces, and
`bobcat/specs` once held 22 GB. `ObservationCompactionMark` records how far each stream got, so a
pass starts there rather than walking up from version 1. The check after compacting covers every
observed stream and is not decoration: on this box's first run (30.5 GB → 16 MB) it caught
`bobcat/specs`, whose document had dropped 89 verdicts before #33 made its `Apply` merge.
Compacting cannot cause that, only reveal it; `--adopt-rebuilt` stores the rebuilt snapshot.

`BobcatPoller` is the newest and the reason **Stoat has no reference to Bobcat at all**. A
`test-run-gate` node correlates to a Bobcat run by `BOBCAT_RUN_TAG` and reads its verdict from
`GET /api/runs` — the documented public wire shape, mirrored in `BobcatRun`. Bobcat is MIT and
must never depend on Stoat; holding the dependency at *zero* rather than one-way makes that
impossible to get wrong.

Consequence worth knowing: a gate whose evidence source is unreachable renders **unknown**,
never "waiting". "No run yet" and "we cannot see whether there was a run" are different facts,
and only the first means the gate is genuinely outstanding.

### Ports: 5526 and 5527, never 5525 (stoat#128)

⚠️ **5525 is `bobcat ui`'s**, the run board and Event Model canvas in Bobcat's free tool, and the
address every Bobcat publisher probes by default. Stoat binds **5526** (coordination) and **5527**
(its run receiver: `/api/ingest`, `/api/runs`, the Event Model wire), set in `Program.cs` from
`Hosting/RunReceiver` (`Stoat:RunReceiverUrl`, else `STOAT_RUN_RECEIVER_URL`, else 5527). Every
route is served on both ports. Runs reach Stoat because `BOBCAT_MONITOR_URL` is a list (bobcat#530):
`MonitorTargets` keeps what a process inherited (or 5525 when unset) and appends the receiver, and
it is applied by `gate exec` (and so `gate run`) to the command it wraps.
Gates and the run MCP tools therefore never depend on `bobcat ui` running.

- **A checkout pinning Bobcat 0.60.4 or earlier gets the receiver alone.** Those read the variable
  as one URL and throw building a `Uri` from a list, outside the probe's try, so a list would break
  the suite. `MonitorTargets.PinnedBobcat` reads `Directory.Packages.props` and project files.
- **Stoat's `/runs`, `/runs/:id` and spec pages are link pages** (`BobcatUiView.vue`) to the same
  path on `bobcat ui`; the run board views are gone. `runs-store` stays: the plan page's gate
  progress reads it. The **Event Model page stays**, because it carries Stoat's own tool warnings
  (#91) and halves (#92), which `bobcat ui` does not, and a plan card's ⚠ badge opens it.
  `stoat watch-event-model` is retired for `bobcat watch-event-model`.
- **Tests never bind 5525, 5526 or 5527**: a live Stoat may own them. Use in-process hosts or a
  throwaway port.

### The fourth source is a filesystem (issue #10)

**Built 2026-08-28.** `Coordination/Sessions` observes the Claude Code sessions on the box by
reading `~/.claude` — the only source that is a directory rather than a wire, and the only one
that can see the two supervision failures of 2026-08-10: **stopped-while-claiming-to-wait** (the
wait-trap) and **silent user-stop casualties**. It needs no cooperation from the agent, which is
the whole point — a crashed agent cannot report its own death.

`IClaudeSessionSource` is the seam; `ClaudeFileSessionSource` reads three things per sweep
(default 5s, `Stoat:SessionPollSeconds`; root from `Stoat:ClaudeConfigPath` → `CLAUDE_CONFIG_DIR`
→ `~/.claude`):

- `sessions/{pid}.json` — session id, cwd, pid, `procStart`, version, entrypoint, name, and
  Claude Code's own `status` (busy, idle, waiting, with a `waitingFor`).
- `projects/{encoded-cwd}/{sessionId}.jsonl` — the transcript, **tail only** (64 KB, memoised on
  length+mtime): branch, last activity, and the shape of the last turn.
- `{sessionId}/subagents/agent-*.meta.json` — Task runs in flight.

State is `running` / `idle` / `stopped` / `awaiting-input` / `unknown`.

**`awaiting-input` comes from the session file** (stoat#188): `status: "waiting"` with a `waitingFor`, confirmed live on Claude Code 2.1.314 as `permission prompt`. It needs no hook.
`dialog open` is a person using a menu, not blocked on one, and reads as whatever the transcript says
(`a_dialog_the_person_opened_is_never_awaiting_input`). `waitingFor` rides `AgentSessionObservation` into the claim's reason. Hooks stay as a fallback for an older
Claude Code (`HookSidecars.cs`), and `SessionEnd` is still the only source of `user-exited`: `HookAwareSessionSource` is the second
implementation of `IClaudeSessionSource` and a **decorator**, not a peer: what a hook knows is a
refinement of a session, not a second view of one, so the poller, the recorder and the roster still
see one source returning whole observations.

`stoat setup` wires it (below); by hand it is a one-liner with no parsing because the sidecar is Claude
Code's own hook payload written verbatim:

```json
// ~/.claude/settings.json
{
  "hooks": {
    "Notification": [
      { "hooks": [ { "type": "command",
          "command": "mkdir -p ~/.claude/stoat/hooks && cat > ~/.claude/stoat/hooks/$CLAUDE_CODE_SESSION_ID.json" } ] }
    ],
    "SessionEnd": [
      { "hooks": [ { "type": "command",
          "command": "mkdir -p ~/.claude/stoat/hooks && cat > ~/.claude/stoat/hooks/$CLAUDE_CODE_SESSION_ID.json" } ] }
    ]
  }
}
```

With no hooks installed the directory is absent, the decorator is a pass-through, and the roster is
exactly what it was.

⚠️ **Every merge rule refuses a specific wrong answer, and each has a test named for the answer it
refuses** — `HookSidecarTests` for `Notification`, `Stoat.ProjectedSpecs/SessionEndSpecs.cs` for `SessionEnd`.

On `Notification`:

- **A sidecar can never revive a stopped session.** Liveness is the process probe's, and a killed
  agent fires no closing hook, so its last `Notification` sidecar outlives it by days. Overlaying it
  would render a dead agent as alive and waiting — the exact failure this source exists to prevent,
  reached from the other direction, and indistinguishable on the roster from an agent that really is
  waiting.
- **Activity after the prompt means it was answered.** Without that check the state latches and every
  session ever prompted reads as awaiting input for the rest of its life. A permanently amber roster
  is one nobody reads, which is worse than never emitting the state.

On `SessionEnd` (issue #16), where the trap is bigger than it looks:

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
- **A session's file goes at a graceful exit** (stoat#188). It stays after a kill, until something cleans it up. So the poller gives a gone session one sweep's grace (the
  exit's last records land around that moment, and a file being rewritten skips a sweep), then closes it with `IClaudeSessionSource.StopCauseOf`: the transcript,
  sharpened by a `SessionEnd` sidecar, since a closed session is no longer in `ReadAsync` for the decorator to refine. A cause already derived stands
  (`a_vanished_session_never_loses_a_cause_already_derived`): the vanish used to overwrite `killed-mid-turn` with `unknown`. Sessions closed before this keep their `unknown`.
- **What ended while Stoat was down is closed on the first sweep** (stoat#188, `SessionPoller.closeGhostsAsync`). `_lastSeen` is process memory, so a session gone across a
  restart stayed live in the store for good: 54 alive and 7 contested trees on a box with 11 and 2, and one holding a claim would never read orphaned. A declaration is left to its lease.
- **Change detection ignores `LastActivityAt` and `ObservedAt`** (`AgentSessionObservation.SameAs`).
  A running agent's transcript ticks on every tool call; if that were news the store would grow a
  row every few seconds for every open terminal. Transitions are the news. The cost is that
  `LastActivityAt` on the snapshot is as old as the last transition — it is informational, and
  nothing derives from it. The fresh reading is kept in MEMORY (stoat#272): `SessionPoller` hands it to the
  `SessionActivityCache` singleton (like `CheckCountsCache`), `ObservationStores.SessionActivity` carries it and
  `AgentSessionView.ActiveAt` is the newer of it and `LastActivityAt`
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
  and quietly freeing a node because a session looked idle would be Stoat deciding something it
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
canonical `owner/name` from its checkout's git remote (stoat#64); the folder-name `Project` is only
the fallback for a session whose remote could not be read. **Ambiguity refuses to guess**: two
live sessions on one repository leaves the claim `unlinked`, and that ambiguity is itself a
contested tree the roster surfaces.

**Per plan** (stoat#71/#72): `PlanStatusView.Live` is true only when one of the plan's claims is
`held` — a stalled or orphaned claim never spins — and `LastActivityAt` is the latest of the
plan's edit, its nodes' own `ObservedAt` (each is about that node alone: a gate's is its
correlated run, so someone else's suite moves nothing), and its claims' `NodeClaim.ActivityAt()`,
releases included. The plans list sorts on it and `lib/planActivity.ts` groups each plan's claims
into agents by session, worst health first; `PlanAgents.vue` renders them on the list and the
plan page.

Read surface: `GET /api/agents`, `GET /api/agents/{sessionId}` (session id is a first-class key —
the deep-link target issue #11 builds the UI route over), and the `agent_roster` MCP tool.

**Declarations (stoat#53) are the only way off the box.** Every observed input above is local by
construction (files in `~/.claude`, a pid on this machine), so an agent on another machine, or a
non-Claude agent, can only be seen if it pushes. `declare_agent` / `report_activity` /
`depart_agent` (and REST twins under `/api/agents/{sessionId}/`) append ASSERTED
events to `declaration/{sessionId}`, folded into an inline `AgentDeclaration`: leased (default 10
minutes, liveness `ExpiresAt > now` at read time), with a heartbeat inside the lease's first half
appending nothing. `AgentDeclarations.Merge` joins them into the session cache once, in
`StoatObservationReader`, so the roster, claim health and correlation all see one list:

- ⚠️ **A declaration never overrules the probe — either way.** Where both exist the observation is
  kept whole; the declaration contributes intent and activity only (`AgentSessionView.Declaration`).
  `AgentDeclarationMergeTests.a_declaration_never_revives_a_session_the_probe_found_stopped` is the
  test named for the refused answer, and its mirror pins that a lapsed declaration cannot stop a
  running session.
- **A declaration nothing observes is its own roster entry**, `Provenance = declared`, running while
  its lease holds and then stopped as `departed` or `lapsed`, so it ages out by construction.
- **A path is only an identity on its own machine**: a remote declaration's tree is
  `{host}:{cwd}`, so two agents in `/code/stoat` on two boxes are not a contested tree; one
  declared from THIS box keeps its plain path, so a real contest is still seen.

### Plan model

**Plans are event streams in the store** (decided 2026-08-21, issue #5) — one per plan
(`plan/{slug}`), fine-grained events with `By`/`At` on each (`Coordination/Plans/PlanEvents.cs`),
folded into a `PlanRecord` snapshot whose `ToDocument()` is the `PlanDocument` everything
downstream always consumed. **Every planning step is a command** (`Coordination/Plans/PlanHandler.cs`:
create/change-header/add-node/change-node/remove-node/link/unlink/bind/archive/import), sent
identically by the MCP tools and the REST endpoints (`PlanEndpoints`), decided under
`[WriteModel]`, validated with the parser's own rules (`PlanParser.BuildNode` /
`ValidateEdges` / `SortByDependencies`) before anything is appended. **Nobody edits YAML by
hand**: it is an import/export format only — `import_plan` / `PUT /api/plans/{slug}` diff a
document into the existing plan, and `export_plan` / `GET /api/plans/{slug}/export` (stoat#65,
`PlanParser.Export`, the plan page's YAML view) write one back out. ⚠️ The export's contract is
that importing it into the plan it came from appends NOTHING (`PlanExportTests`): it writes the
stored colour, leaves out what `BuildNode` would only default back in, and writes nothing
time-dependent, so a field added to `PlanNode` must reach `ToSpec` or that test goes red; and the `Stoat:PlansPath` directory is fed through the same
import at startup (`PlanFileImportService`) and on `POST /api/plans/rescan` — ⚠️ **`SeedOnly`:
the store is the master copy** (decided 2026-10-10). A directory import creates a plan the store
has NEVER had and otherwise appends nothing — no adds, no changes, no removals, and no
resurrection of an archived plan (`PlanCommandResult.AlreadyStored`; outcomes `imported` /
`stored` / `archived` / `failed` in the itemized `ImportReport`). It used to diff the file in (only
removals were held back, issue #21), so every restart rebuilt each archived plan from its stale
file and lost what had been authored since; `ImportSemanticsTests` and
`PlanSpecs.A_directory_import_never_changes_a_plan_the_store_already_has` pin it. That holds for the
rescan button too, so an ignored file's `ImportEntry.Note` says the plan is store-sourced and names the
`PUT /api/plans/{slug}` that would diff the edit in (stoat#158) — a bare 200 read as "done" to the person
who had just edited the file. `NuGetFeeds` never caches a miss for the same reason a restart should not
be the fix (stoat#158): a feed configured after startup resolves on the next sweep. A declared `color:` in a document is the
author's word and is honored, never remapped (issue #20). The agent work loop has REST twins
beside the MCP tools (issue #19, `ClaimEndpoints`): `GET /api/plans/ready` and `POST
/api/plans/{slug}/nodes/{id}/claim|report|release`. `IPlanReader` loads
the active plans as a `PlanRegistry` snapshot per request; `PlanHistory` reads a plan's stream, and
`PlanTimeline` (`GET /api/plans/{slug}/timeline`, the plan page's Activity, 2026-10-15) joins it with each
node's claim, gate and GitHub streams into one newest-first list, a line per change naming its node, who
(with the session for a claim) and whether it was asserted or observed. Only news: a renewal is a line when
its note changed, a GitHub sweep only for what moved. Pure in `PlanTimeline.Build`; the page falls back to
`/history` on a server without it.
Archiving removes a plan from the active set and keeps its stream. **Purging** (stoat#96,
`PlanPurger`, `POST /api/plans/{slug}/purge`, the plans page's archived list) deletes an ARCHIVED
plan's stream, claim streams and baselines with their documents, after exporting its YAML to
`Stoat:PurgedPath`. People only, no MCP tool; refused while an active plan depends on it. The seam has
no stream delete, so `IStreamPurger` is a Stoat seam with Fisher's `TombstoneStream` in `Persistence/`.
⚠️ A `PurgedPlan` tombstone is what stops the directory import (`SeedOnly`, "never had it")
bringing a purged plan straight back from its file: `PlanPurgeTests` is named for that refusal.

**Dependencies cross plans** (decided 2026-08-21): `depends_on` is a bare id or a qualified
`plan/node` reference to a node another plan owns (`PlanRefs`). `PlanStatus.ForAll` derives every
active plan in one global order; `For` is its single-plan projection. Each `NodeStatusView` carries
`Plan`/`Color` (its home plan) and `Unblocks`/`UnblocksPlans` (leverage — transitive dependents
across plans); a `PlanStatusView` carries `Borrowed` (other plans' nodes it depends on, drawn as
ghost cards). `PlanHandler` validates qualified refs against the other active plans — existence,
cross-plan cycles, and a borrowed node cannot be removed from under its dependents. Every plan has
a server-assigned colour (`PlanColors`, stored on `PlanCreated`/`PlanHeaderChanged`); the
cross-plan ready board (`ReadyBoardView`, `/`) is the landing page, derived client-side from the
pushed statuses (`lib/readyBoard.ts`). Its **"needs a human" strip** (stoat#66,
`lib/needsHuman.ts`) lists what waits on a person: agents blocked on a permission prompt (the
roster, polled), stalled claims, and open PRs under `manual-review` (an issue's open closing PR
links to the PR itself; `merge-on-green` is left out, since no person is asked to review it) (stoat#129, #132).
`NodeStatusView.Merge` carries the policy. The link/unlink endpoints take the dependency in the
body/query — a slash in a path segment does not survive routing.

Node kinds: `issue`, `pr`, `publish`, `consume`, `test-run-gate`, `slice`, `review`, `person`. Publish/consume are
not NuGet-only (stoat#12): `feed: npmjs.org` makes a publish node read the npm registry through
the same `INuGetFeed` seam (`NpmRegistryFeed`, which unions what it has seen so a stale CDN read
never retracts a version), and a consume node's `manifest:` names the pin file — a `package.json`
pins the floor of its range, anything else is read as MSBuild XML.

**A gate's own evidence** (stoat#98, `Coordination/Gates/`). A suite that reports to no Bobcat
monitor is run through `stoat gate exec [<plan>/<node>] [--step] -- <command>`, answered in
`Program.cs` BEFORE any host is built (it wraps every gate command, so it is a process and two HTTP
posts, ~0.1s). It appends OBSERVED `GateRunStarted` / `GateRunFinished` to `gate/{plan}/{node}`,
reads the gate from `BOBCAT_RUN_TAG` by default, records its OWN pid and start time on `GateRunStarted`
(stoat#107: the wrapper waits on the command, so it dies with the agent that ran it), and ⚠️ never fails the command: an unreachable or
refusing Stoat is said on stderr and the exit code stands. `report_gate_result` (MCP) and its REST
twin append an ASSERTED `GateResultAsserted`, which decides the gate only where a person allowed it
(`GateAssertionsAllowed` on the plan stream, `POST /api/plans/{slug}/nodes/{id}/allow-asserted`, the
card's button). That grant is the go-ahead's twin: a person's, over MCP only as the lead's relay (an agent could otherwise
allow itself), cleared when the node changes, never exported. A started run with no finish whose exec process is gone on THIS machine (`GateRunLiveness`, probed once per
load by `StoatObservationReader` and folded on as the unstored `GateRun.Gone`) is abandoned at once, not after
`RunStaleAfter` (6h): a killed agent used to leave its gate "running", and a running gate is never ready. A run
on another host, or recorded before pids were, is never called gone. Precedence in `PlanStatus.gateNode`, for a
gate with no steps: a Bobcat run under the tag, then exec, then an allowed assertion; `NodeStatusView.Evidence` says
which. `GateEvidenceTests.an_asserted_result_never_turns_a_gate_done_unless_a_person_allowed_it` and
`a_green_gate_exec_run_never_outvotes_a_red_bobcat_run` are named for the refused answers. ⚠️ With steps declared
the steps ARE the verdict (stoat#153): a run under the bare `{plan}/{node}` tag names no step, so it is said on the
detail ("names no step and decides nothing") and never decides the gate, and within a step the NEWER of its Bobcat
run and its exec run decides (`GateEvidence.resolve`, by start time; a tie is the Bobcat run's, which is the
`gate exec --step` wrapper's own case, since the suite it launches starts after its record).
`GateStepsTests.a_bobcat_run_under_the_bare_gate_tag_never_decides_a_gate_that_declares_steps` and
`a_newer_gate_exec_pass_outranks_an_older_failed_bobcat_run_on_the_same_step` pin both. ⚠️ A Bobcat run that started
INSIDE an exec run's window is that attempt's, never newer (stoat#225: `./build.sh LocalGate` exited 255 after the sample
suites it ran published green under the step's tag, and only the newest is kept): the exec run's exit code decides, red fails
the step and an unfinished one keeps it running (`a_red_exec_run_never_passes_its_step_on_a_green_bobcat_run_it_launched`).
It says what it recorded (stoat#121): `stoat: step http for {plan}/{node} is running (run 7f3a…) — it has no result until this
prints its exit code` on stderr at the start and `… finished: failed (exit 1) after 7s, exit code 1 — recorded` at the end, or `NOT
recorded` after the reason. ⚠️ Never a start line that reads like a pass (stoat#204: a worker read "recorded step CommitGate" as one,
reported and exited 534 tests into 3054): a `report_node` or `release_node` while a gate run of the node is still going answers
`gateRunning` (`GateEvidence.StillRunning`): wait for the exit code in the foreground.
The finish carries the wrapper's duration and the last 1 KB of the command's output, BOTH streams
(`GateOutput`; MSBuild writes its errors to stdout, so a build that died before any test ran leaves
stderr empty), which `GateRun.DescribeExit` turns into `exited 1 after 7s: …error NETSDK1005…` on the
detail, the step chip and the Activity. Description, never evidence:
`GateEvidenceTests.the_output_tail_never_decides_a_gate`. A failed card whose claim is `held` reads
`failing` ("agent still on it") with no ready badge (`lib/cardMotion.ts`): presentation only.

**What a plan needs from a person** (stoat#196, `Plans/PlanNeeds.cs`): every action a person owes a plan, grouped, on `PlanStatusView.Needs` and pure over the status, so it cannot disagree with the
cards and a lead agent reads the same answer. `Stalled` is work waiting and nothing running, a banner on the plan page and the ready board: a plan of calm `waiting` cards hid exactly that on
`critterwatch-1-2`. Its headline says which: `StalledHeadline` when a person owes something, `UnclaimedHeadline` when ready work waits only for an agent to claim it. A consume whose publish shipped carries `NodeStatusView.BumpDue` and says "has shipped: bump this pin" rather than "waiting for", which read as a healthy wait.

**Every card is in one of five classes, and a waiting card names its root blocker** (stoat#233, `Plans/NodeStances.cs`, pure, stamped LAST in
`PlanStatus.ForAll` over every per-plan rewrite): `NodeStatusView.Stance` is `you` / `broken` / `held` / `moving` / `waiting` with `StanceWhy` in a few
words, in that precedence after one exception: an agent on it with a healthy claim reads `moving` even with red CI (`lib/cardMotion.ts`'s "agent still on
it"). ⚠️ `you` is exactly `Needs` non-empty, on a done node too (a diamond on a done pin), so a card cannot disagree with the panel
(`a_cards_stance_never_disagrees_with_the_needs_panel`); review findings are a need (`NodeNeeds.Findings`) for that reason. A stalled or orphaned claim is
`broken`, as is an `unknown` issue, pr or consume while the GitHub sweep fails.
A waiting card that is not ready walks upstream, across plans, to the frontier (a node that is `you`, `broken` or `held`, or whose own dependencies are
done) and carries it as `BlockedBy` (at most five, `BlockedByTotal`), spelled as its plan would reference it; the card leads its detail with
`waits on p0-sdk (✋ your go-ahead)` (`lib/stances.ts`). `Holds` is how many not-done nodes wait on a `you` / `broken` / `held` node, and `PlanNeeds`
ranks each group's items by it before `MaxItems` cuts the list (`PlanNeedItem.Holds`, "unblocks N"). Refused answer:
`a_waiting_card_never_hides_what_it_is_ultimately_waiting_on`. The lens over it is #234.

**A consume is measured against the newest release, and a diamond is said** (stoat#231, nov-5: Polecat took JasperFx 2.100.1 while Wolverine's card, linked to the
2.100.0 publish, read done). Its target is the newest REAL release any publish of its package shipped in its plan or a plan it borrows from (read before the walk, so
an unlinked publish counts), within the linked release's major, and never for a node a rehearsal feeds (the replay moves it). `NuGet/VersionSkew.cs` is pure: repository R
takes Q, Q's repository pins P at b, R pins P below b → a sentence on R's pin of P (`NodeStatusView.VersionSkew`, need `align`, "Align a version"), from the plan's own
consume pins only, never a status change (`a_repository_pinning_a_package_below_what_one_of_its_upstream_releases_needs_is_never_silent`).

**A node says its repository and what it needs** (stoat#210): `NodeStatusView.Repository` is `RepositoryAttribution.ForPlan`, spelled as its pill (`For` hands back the node's own spelling, and case never splits a repository), and `pills()` counts from it, so a card and a pill cannot disagree. `NodeStatusView.Needs` is `PlanNeeds.Of`: `For`'s own predicates, one node at a time, on borrowed nodes too. ⚠️ Filter on it, never on `PlanNeedsView`, whose `Items` stop at `MaxItems` (`a_node_keeps_its_need_past_the_panels_max_items`), and never on `merge:`, which is the default: the need is an open PR under it (`an_issue_with_no_open_pr_never_owes_a_merge_under_manual_review`).

**A ready node says whether it is free to take** (stoat#176, `Plans/NodeLaunch.cs`). `NodeStatusView.Launch` is `NodeLaunches.For`, pure,
on a ready node of a kind an agent works (issue, slice, test-run-gate, review) with nobody on it, not kept for a cloud agent or a person:
`go-ahead` (an issue a person has not approved) or `next` (nothing holds it). `PlanStatus.ForAll` then says what else holds it:
`machine-resource` (stoat#191) and `exclusive` (stoat#221). `plan_status`, `next_ready_nodes`, `/api/plans/ready`, the zoom's readiness
sentence and the card's badge all read it. `NodeLaunchTests` pins the rule. A `next` node's stance is `waiting`, "ready for an agent to
claim": nothing in the server starts work, so a plan is worked by whoever reads this and claims.

**Agents can realize an approved unbound node** (stoat#193): `PlanRecord.RealizeIssues` (`PUT /api/plans/{slug}/realize-issues`, the header's button; a person's, MCP only as the lead's relay, never exported, off by default, since an
issue may be public). A go-ahead then goes on the unbound node (`GoAhead.WhyNot(..., realizable)`), whoever works the node creates the issue from its title and brief and binds it with `POST .../nodes/{id}/realize`
(`RealizeNode` → `NodeBound.Realized`), which keeps the go-ahead a plain bind would clear; `RealizeNode` refuses anything else, because it is a bind that skips that check. The title and brief are the plan author's, and an
agent can write those, so turning this on lets the plan's words reach GitHub.

**A PR attaches to its node however its body is worded** (stoat#265, design #248 case 1.6): the sweep finds a node's PRs only through
GitHub's closing keywords, so wolverine#5475 ("Part of #n") sat green for two hours with nothing tying it to its node. `report_node`'s
`pr` (MCP and REST, holder only, after the claim check) and `POST .../nodes/{id}/linked-pr` (REST, for a PR its holder did not report) send `LinkNodePr`, appending
`NodePrLinked` to the plan stream (`PlanRecord.LinkedPrs`, issue nodes only, the node's own repository, cleared by a rebind, never exported).
`GitHubPoller.CollectReferences` observes it like a pr node's and `PlanStatus.withLinkedPrs` adds it to `Prs` / `OpenPrs` (an open one makes an
open issue `pr-open`), so the card and the merge policy read it like a closing PR. ⚠️ It never closes the node
(`a_linked_pr_never_closes_its_node`): the issue closing does, or `leftOut` holds it as partial.

**A partial is held** (stoat#200, `Claims/NodeClaim.cs` `ScopeReport`): `Fixes #n` closes an issue whatever a PR delivered, and three green PRs in one night closed issues they only partly did.
`report_node`'s `leftOut` (`ClaimScopeReported` on the claim stream, outliving the claim; `[]` clears) makes an issue node `partial` with no live claim, even with its issue closed: not ready, not done, so
its dependents wait. ⚠️ A worker's word can only hold a node back, never finish one. A person accepts
(`POST .../nodes/{id}/accept-partial`, `NodePartialAccepted`, MCP only as the lead's relay, never exported): the node counts as done with the gap still said, and a report newer than the accept holds it
again. A person sends an acceptance back (stoat#229, `DELETE .../accept-partial`, `NodePartialAcceptWithdrawn`, the card's "send back" on
`NodeStatusView.PartialAccepted`): the node reads `partial` again (`a_withdrawn_acceptance_never_leaves_the_node_counting_as_done`). The PR body is not parsed.

**Landing** (stoat#261, design #248 case 1.5, `Plans/Landing.cs`, pure): an issue node that reads done (issue closed some other way, or a partial accepted) while
a closing PR is still open carries `NodeStatusView.Landing = { Pr }`. Its own `Status` stays `done` (the card says `done · landing #790`); what its DEPENDENTS read
does not: `Landing.Done` is what `doneKeys` (readiness, `Unmet`), `NodeStances`' blocker walk and holds, `await_dependencies` and the zoom's readiness sentence take as
done, so a landing node is a frontier with a stance (`you` under manual review, else `moving` "landing #790") until the PR merges or a person closes it
(`a_node_with_an_open_pr_never_counts_as_done_for_its_dependents`, `an_accepted_partial_with_its_pr_open_never_releases_its_dependents`).
`pills()` still counts it done.

**Merge order** (stoat#267, design #248 case 1.5, `Plans/MergeOrder.cs`, pure, stamped in `PlanStatus.ForAll` after the stances): under manual review nothing stops a
person merging out of order on GitHub (weasel#792 merged ahead of weasel#790 and made the TFM move conflict), so Stoat says the order. Every node owing a `merge`
need carries `NodeStatusView.MergeOrder` (`Rank` in its plan, `After`, `Words`): `After` is the nearest upstream nodes, in any plan, with an open PR (`MergeOrder.OpenPr`:
not `Landing.Done`, so a landing node or a not-done one), walking through a not-done node with none and stopping at a done one. The rank is the depth under open PRs
(never graph depth: a merge with nothing open above it can go now), then `RepositoryOrder.For`, then `Holds`, then document order. `PlanNeeds` sorts the merge
group by it before `MaxItems` and carries `Words` as `PlanNeedItem.After` (`after #790 (weasel-tfm): this depends on it`; another repository's PR is named
`JasperFx/jasperfx#1157`). The SPA only renders it (`lib/mergeOrder.ts`): the panel's line, the card's detail lead (amber, no new row), the table's needs cell and
the strip (`needsHuman.ts` sorts a plan's reviews by the rank). Refused answers: `a_dependents_merge_is_never_offered_ahead_of_its_upstreams_open_pr`,
`a_merge_naming_no_open_upstream_carries_no_after_line`. The table keeps the board's reading order, which is upstream first by band and column.

**A node a person does** (stoat#199, `Plans/PersonControls.cs` `PersonNode`): `assignee: person` on a node of a kind an agent works, or `kind: person` with no repository.
`next_ready_nodes` and `/api/plans/ready` leave it out, `claim_node` refuses it, and it takes no go-ahead; `NodeStatusView.ForPerson` carries the answer. Ready, it is a `person`
item in the needs-a-human strip. ⚠️ Only a person's node can be marked done (`POST|DELETE .../nodes/{id}/done`, `NodeMarkedDone`, MCP only as the lead's relay, never exported):
`only_a_persons_node_can_be_marked_done`, because every other node is done by evidence. An agent's replace can't take `assignee: person` off (`PlanHandler.AgentTakesPersonNode`).

**Which skills a node's work uses** (stoat#185, `Plans/WorkerSkills.cs`): `PlanNode.Skills` (YAML `skills:`, through `BuildNode` / `ToSpec`, MCP `skills`), else the plan's
`skills:`, else a default for the kind (only a slice has one, `critterstack-sdd-code-from-specs`). `PlanStatus` stamps the answer on `NodeStatusView.Skills`, so
`claim_node`, `next_ready_nodes` and `get_node` read one answer, and `stoat setup` lists what plans here use and this machine lacks (`GET /api/plans/skills`). A session is
told which skills to load, never forced. A plan's and a node's `model:` are the same kind of fact: the model a session working the node is asked to use, stored
(`PlanWorkersDeclared`, `PlanNode.Model`), exported, and read by whoever starts the session.

**Exclusive nodes** (stoat#221, `Claims/MachineReservation.cs`, pure): `exclusive: machine` on a node an agent works (YAML, `add_plan_node` / `change_plan_node`, exported) keeps the machine
to itself, for a memory stress test or a benchmark another agent would spoil. Its own claim is refused (`Held`, "waiting for the machine to drain") until every other live claim (stalled
included, orphaned not) and every running `gate exec` on this host (hand-run included, gone not) has finished. While it holds a live claim the machine is reserved: every other claim in
every plan is refused as `Held`, a ready node's `Launch` says `exclusive`, and `PlanStatusView.Reservation` carries it. ⚠️ A node that is merely ready reserves nothing, so a forgotten
exclusive node can never freeze the box. While any exclusive node exists every fresh claim appends to `slots/machine` (`Claims/MachineSlots.cs`), so an exclusive claim and a rival cannot
both read an empty machine (`ExclusiveNodeRaceTests`). ⚠️ Running work is never stopped, and `gate exec` is never refused: its start answer carries `reserved`, which it says on stderr.

**CI off on purpose, per repository** (stoat#224, `RepositoryCiModeSet`, `Repositories/RepositoryEvents.cs` `CiOffView`): a person turns a repository's CI off (the band header's CI toggle,
`POST|DELETE /api/repositories/{owner}/{name}/ci-off?reason=`; MCP only as the lead's relay, `CiModeTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_ci_off`), so the Actions queue gates only a release.
`NodeStatusView.CiOff` (issue and pr nodes) carries it with the repository's commit gate and its `scope` hint (`declare_repository_gate`'s markdown for running only what a change needs): whoever
works the node proves the change locally, scoped, instead of waiting for checks. The card's PR line says `CI off` where it would say nothing.
⚠️ **A conflict resolution is said** (stoat#268): a head observed while the PR's last stored `Mergeable` was `conflicting` is `ClosingPr.ResolvedAt` / `GitHubObservation.ResolvedAt`,
worked out by `KeepingKnownFacts` from the previous observation and STORED, never memory: it is a transition no single sweep sees, a restart must not forget it, and it moves only with a new
head, which is news anyway. `PullRequestView.ResolvedUntested` is stamped in `PlanStatus` only under CI off, until `LocalGates.PassedOn` (the commit gate's latest run, exit 0, clean, on the
head, ANY command, so a scoped run counts), and the PR line says `resolved at 1a2b3c4, not tested`. CI on changes nothing (`ConflictResolutionStatusTests`).

**Local gates stand in for CI** (stoat#189, `Gates/LocalGates.cs`): a repository gate declared with a `role` (`commit` / `push`), optionally `checkout: primary` and a `timeout`, is run on a node's work
through `stoat gate run <plan>/<node>` (`--step` for one step), landing on the node's `gate/{plan}/{node}` stream as an exec run under the gate's name. `NodeStatusView.LocalGates` is pure over that evidence and the open PR's
head. ⚠️ A pass proves a commit, never a node: it is `passed` only on the head it ran on, on a clean tree, under the declared command, else `stale` or `mismatch`, so nobody's word moves it.
⚠️ **Only a person says a gate stands in for CI** (`RepositoryGateStandIn`, `POST|DELETE /api/repositories/{owner}/{name}/gates/{gate}/stand-in`, the Repositories page; MCP only as the lead's relay): it tells whoever decides a
merge to read that gate in place of the PR's checks, and an agent able to set it could have work merged on a gate that proves nothing. A new command or checkout clears it
(`an_agent_changing_a_gates_command_takes_the_stand_in_back`). The gate-exec rules still apply, and Stoat runs no gate itself: a session or a person does.

**Local packs and rehearsals** (stoat#217-#220, `NuGet/LocalPacks.cs`): a publish on a folder feed (`Stoat:Feeds:{name}:Path`) is a local pack, `{release}-local.N` with N one past the
feed's highest (`LocalPacks.Next`). `NodeStatusView.Pack` carries the next version, the folder, the repository that packs it (the node's `repo:`, else the one registered repository that
publishes the package) and its recipe: `RepositoryPackDeclared` (`declare_repository_pack`; a command with `{version}` and `{feed}`), a repository fact whoever packs first records. ⚠️ Done
is the `.nupkg` on the feed, never anybody's word (`a_pack_command_that_wrote_nothing_never_makes_the_node_done`). Stoat packs nothing and edits no pin: a session does, and the sweep observes.
- **Rehearsals** (#220): a local publish `rehearses:` the real publish (same package, another feed, same plan; validated in `PlanParser.validateRehearsals`, exported). The rehearsal is done by
  any local pack of the real release (`classifyRehearsal`: its own baseline means nothing on a folder feed). A real publish that a rehearsal rehearses is a person's (`NodeNeeds.Publish`,
  `NodeStatusView.RehearsedBy`). `ConsumePinView.Replay` is `local` / `due` / `replayed`: once the real release ships, a pin that took the rehearsal is due to move to it, and owes a `bump`.
- **The feed must be visible to NuGet** (`NuGetSources.WhyNot`: a `packageSourceMapping` is exhaustive and the nearest wins whole; a `<clear/>` hides the machine's sources), and `stoat setup`
  registers each folder feed machine-wide with a `*` mapping (`Hosting/Setup/NuGetSetup.cs`, by record in `{claude}/stoat/nuget-setup.json`, `GET /api/plans/feeds`), never a committed `nuget.config`.
- **A pin-bump PR** (#226): whoever opens a PR that moves a consume node's pin records it (`POST .../nodes/{id}/bump-pr`, REST only, `NodeBumpPrRecorded` on the plan stream, never
  exported; the same PR appends nothing). The sweep observes it like a pr node's (`GitHubPoller.CollectReferences`), and the node carries it as `Prs` (the card's PR line) under its own
  `merge:` (manual review by default). Open, it is a `Merge` need and never a `Bump` (`a_pin_with_its_bump_pr_open_is_never_asked_of_a_person_as_a_bump`); closed unmerged, the `Bump` is back.
  `bumped_by: <node>` on a consume (YAML, MCP `bumpedBy`, exported) says another node moves the pin, e.g. the release PR: the card names that node and no person is asked to bump it.
- Every pin is read from GitHub, at the node's branch (`PinBranchFor`): a pin committed on a branch nobody pushed is not seen until it is pushed.

**Node authoring on the plan page** (stoat#109, `components/NodeEditor.vue` over the pure
`lib/nodeAuthoring.ts`): **+ node** and a card's ✎ add, change, remove and rewire a plan's own nodes
through the existing REST twins, with no new backend. ⚠️ A change to a node's own fields is a full replace
(`NodeChanged`), which CLEARS its go-ahead and asserted grant, so `planEdits` sends a rewire as
link/unlink and a new number as bind, and the preview warns before a replace that would clear one.
A node's **brief** (stoat#123, `PlanNode.Brief`, YAML `brief:`, `add_plan_node` / `change_plan_node`, the
editor's textarea) is the author's markdown instructions on any kind, which `get_node` hands to whoever works the node;
it never changes status. `PlanParser.NormalizeBrief` (and `normalizeBrief` in
the SPA, the same rule) stores `\n` endings with no trailing whitespace, so a `|` block's final newline or a
CRLF save is no change; the export writes it as a literal block. A new brief is a `NodeChanged` and clears
the go-ahead, on purpose. "Needed by" links OTHER nodes to this one (the motivating case: a new node four waiting gates must
depend on). Removal unlinks the plan's own dependents first (the handler refuses otherwise, on purpose)
after a confirm naming them. merge-on-green is never edited here, only carried through a replace. The
preview says what the save does to the run and warns before an upstream goes under a running or done
node. ⚠️ Element Plus's `ElSelect` recurses forever when rendered open in jsdom, so the tests stub it
and drive the draft; check the real selects in a browser.

**Notifications** (stoat#116, #222, `Notifications/CalloutNotifications.cs`), opt-in: nothing leaves the
box unless `Stoat:Notifications` names a channel (a Mac's desktop notification is on by default, stoat#141) — `Desktop: true` (osascript / notify-send), `Webhook: <url>` (JSON
with a Slack-readable `text`, or `WebhookFormat: text` for ntfy), `Discord:Webhook` (an embed per notification, `allowed_mentions` empty, a 429's `retry_after` honoured once,
`DiscordNotification`), `Kinds`, `BaseUrl` for the link (the node's page, `LinkFor`). `CalloutNotificationService` checks every 5s and re-reads the store only when the coordination signal moved.
Kinds are `NotificationKinds`, all on by default: `question` (an `ask_person` question waiting on a person, `QuestionRouting.Open`), `review` (a manual-review PR, per PR), `person` (a
person's node that came ready) and `stalled` (`PlanNeedsView.Stalled`), the last three read from `PlanStatus.ForAll` (`NodeStatusView.Needs`), so a notification never disagrees with a card.
Each has a key: it notifies when it appears and again only after it went away and came back. `Batch` caps a pass at `MaxAtOnce` (5) with a summary, since a restart with forty PRs open must
not be forty notifications. On macOS `terminal-notifier` is used when installed (`TerminalNotifier.Find`, PATH then Homebrew's homes; `-open` the node's page, `-group` the key), since
`osascript` posts as Script Editor, and `stoat setup` says to install it.

**A person's note** (stoat#119): `POST /api/plans/{slug}/notes` and `/nodes/{id}/notes` (a person's, MCP
only as the lead's relay — `a_note_over_mcp_is_only_ever_a_persons_word_relayed_by_the_live_lead`; an agent's notes ride its claim) append an ASSERTED `PlanNoteAdded` to the plan stream,
kept on `PlanRecord.Notes`, never exported. The latest note on a node rides `NodeStatusView.PersonNote` (the card's ✍,
its tooltip marked as a person's word); every note is an Activity line of source `note`. Nothing derives from it:
`a_note_never_changes_a_nodes_status_or_readiness`. "+ note" sits on the plan's strip and in the node editor.

**A node zoomed in** (stoat#139, `Plans/NodeDetails.cs`, `GitHub/GitHubProse.cs`, `components/NodeDetailDialog.vue`): clicking a
card on the plan page or a ready-board row opens a modal, deep-linked as `/plans/{slug}/nodes/{id}` (route `plan-node`, the
same `PlanView`). `GET /api/plans/{slug}/nodes/{id}` and the `get_node` MCP tool serve one `NodeDetailView`: the card's own
`NodeStatusView` from `PlanStatus.ForAll` (so the zoom never disagrees with the card), a `readiness` sentence, the latest
claim, its questions, notes, gate runs, this node's
`PlanTimeline` lines, direct neighbours across plans, and a recall of repository notes and plan/repository memories.
`GET .../github` is separate on purpose so the modal opens fast: `NodeGitHubReader` reads the issue (body, labels, milestone,
last 10 comments) and its closing PRs (description, diff stat, checks with summaries and annotations, and a failing GitHub
Actions job's log tail via `IGitHubQueryClient.GetTextAsync`, a default member) through the sweep's token, cached a minute in
memory, never stored; a failure or no token is `unavailable`, never a throw. The modal renders Markdown only through
`MarkdownView` (no HTML injection), prefers the plans store's pushed card and refetches the detail when it changes. ⚠️ Its
dialog class is `bm-node-zoom`: `bm-node-detail` is already the card's detail line, and a test found the collision.
Not built: an agent's transcript tail, and a PR's conflicting files (GraphQL does not serve them).

**The plan page's views and what stands at the top of it** (stoat#205). `lib/planViews.ts` is the one switcher (`?view=`, Graph the default, left out of the URL); `.bm-plan-views`
replaced `el-tabs` because `.el-tabs__content` clips its panes, so nothing in one could stick. The graph stays mounted behind `v-show`, so the board keeps its scroll, and a jump from
another view waits for it to show. `PlanNeedsBar` is the panel's one-line stand-in once `useScrolledPast` says the panel has gone: it sits in a zero-height sticky element, so its coming
and going moves nothing. ⚠️ What stands at the top is CSS variables on `.bm-plan-page` (`--bm-plan-bar-h`, `--bm-plan-views-h`, `--bm-dag-columns-h`), read by the board's `max-height` and a
card's `scroll-margin-top`, which is what lands a `bringIntoView` clear of them. Anything joining the sticky row must add to those, and the bar's room is kept whenever the plan
has needs, shown or not, so the page never resizes as it comes and goes. `.bm-dag-scroll` has no top padding on purpose: a sticky child stops at the padding's edge.

**The lens** (stoat#234, pure in `lib/planLens.ts`): All · ✋ You · Stuck (broken and held, together for now) · Moving, in the sticky views row, read from the server's
`Stance` (#233), never re-derived. A lens mutes every other card and edge; a click on a muted WAITING card traces its path to its `BlockedBy` (`traceOf`) instead of
zooming; `n` / `p` step the highlighted cards by id. `?lens=` in the URL (All left out). A stalled plan opens in ✋ once per visit (`openingLens`), unless this browser
turned that off (`stoat.planLens.stalledDefault`) or no card is `you`, since a lens that mutes everything hides the plan; a person who picks All is never put back.

**Bands per repository** (stoat#235, pure in `lib/planBands.ts`, `components/PlanBandHeader.vue`): the dependency columns and edges stay `layoutDag`'s, and each repository's cards
stack in a band (`PlanStatusView.RepositoryOrder`, then other repositories, the plan-level band last). ⚠️ That order is upstream first (stoat#240,
`Plans/RepositoryOrder.cs`, pure): edges are cards depending across repositories, weighted by count, plus repository facts (declared
dependencies, published/consumed packages); each pair is netted to its stronger direction, since a real release plan runs both ways (a JasperFx card waiting on a
Wolverine verification put ten of `critter-stack-net11`'s twelve repositories in one cycle), then Kahn's algorithm with more repositories downstream first, then
alphabetical, and a cycle that survives is broken at the one most upstream by weight (`a_downstream_verification_never_lifts_wolverine_above_jasperfx`). The band header is its
repository's name and icon, its done and ready counts (counted from the band's own cards), "approve all N in {repo}" (`cardApprovals`), and CI on/off (one toggle, read from the band's issue
and pr cards' `ciOff`; a band with neither shows none), and it is sticky on both edges inside its band, which is what `--bm-dag-columns-h` clears.
**Compact bands** (stoat#238): a band lays out only the columns its own cards use (`BandCard.slot`, `Band.cols`), in the plan's column order, so a card's x is its band's
slot and the board is as wide as its widest band (`boardCols`; `critter-stack-net11` went from about 11,000 px to 4,608). An edge across bands can run right to left, so
`edgeCurve` draws an S. Under a lens, a band with no lit card (highlighted or traced) folds to its header (`collapsedBands`, "▸ N cards, none in this lens"; a person opens one
for the visit), never under All; `bringIntoView` opens a folded band first. A person folds or opens any band
under any lens too (stoat#242): a ▼ / ▶ at the start of its line, and Expand all / Collapse all in the sticky views row (`collapsedBands`' `folded`
set), for the visit only, cleared with the lens. Opening a page in a lens (the stalled default or `?lens=`)
lands on its first card once (`landsOnFirstCard`), in reading order (band, then slot, then row), and `bringIntoView` never scrolls the window sideways, only the board.

**Cards at a glance** (stoat#237): a title wraps to two lines (`cardHeight` adds a line past ~30 characters, still arithmetic), the merge policy is an icon (🔎 manual review,
🤖 merge-on-green, `mergePolicyIcon`; it was 👤, the person-step icon, until stoat#238), every needs item carries its node's `Repository` (`PlanNeedItem.Repository`, a chip on
`PlanNeedLine`), and the board's outline shows until the status lands. **The card's body is `components/NodeCardBody.vue`** (stoat#273, #246's
"one card, two pages"): head line, title, claim, detail, gate row and `PrLines`, several roots with no wrapper, drawn from the `NodeStatus` alone
(helpers in `lib/cardProgress.ts`; the live count, launch hold and model warnings come in as props). The board keeps the card element (position,
`data-*`, click) and passes its controls in the `head` and `controls` slots; `cardHeight` stays in `PlanView.vue`. ⚠️ Its scoped styles target the
body's own elements, so a rule for them belongs there; `PlanViewCards.test.ts` pins the board's card whole.

**The Agents page** (stoat#274-#276, pure in `lib/agentBoard.ts`, `views/AgentsView.vue`, `components/AgentCard.vue`, guide `people.md#watching-the-agents-work`):
`agentBoard(roster, plans.statuses, now)` places every session ONCE, in the first group that claims it: a plan's lead (read off `PlanStatusView.Lead`, so the page loads every valid
plan's status), a session holding claims (an ended one too, as "gone, still holding" while its lease holds: claims on the roster are live ones), a live one holding
nothing, an ended one. Within a group, attention (a `you` / `broken` stance, a stalled or orphaned claim) first, then `activeAt`. ⚠️ A card IS the plans store's own `NodeStatus`
("a card on the Agents page is the plan store's own node status"), through `NodeCardBody`; the page fetches any claimed plan the store lacks, and shows the
roster's one line until it lands. The strip: `active Ns ago`, `quiet 47m` past ten minutes (not on an idle session holding nothing; a label,
never a health), a running gate step timed from `GateStepView.At` (an exec-only step says "exit code only", never an empty bar). A resume command
(`cd <cwd> && claude --resume <session>`, built from the roster's own session) is offered only for a session that is gone. Read-mostly: `? answer`, copy a resume command, eject;
nothing else. A 10s poll of `/api/agents`. `AgentView.vue` draws its claims with the same cards (`cardsOf`).

**The keyboard** (stoat#250-#254, `lib/keyboard.ts`, `composables/useShortcuts.ts`, guide `docs/guide/keyboard.md`): ONE table of
every shortcut (`SHORTCUTS`, by id), a pure reader (`createKeyReader`: sequences like `g p`, Shift Shift, Mod as ⌘ or Ctrl) and the
words (`keysOf`, `withKey` for a tooltip); the `?` overlay (`ShortcutsOverlay.vue`) is generated from it, so a key exists there or
nowhere. One window listener hands an id to the newest active scope (`useShortcuts`): the app shell's `?` and `g` keys, the plan
page's. Nothing fires while typing (bar Esc), on Enter/Space over a focused control, or while a modal other than the node zoom is
open. The plan page has ONE cursor (a card's page id, `PlanView`'s `cursor`; the lens's ‹ › counter reads it), moved by
`lib/boardCursor.ts` (`nextWhere` for `n`/F2, `spatialMove` for arrows, `[`/`]` history, `b` blockers); with a node zoomed the
action keys act on it and moving keys move the zoom. Card actions are `lib/nodeActions.ts`, the card buttons' own predicates, for
both the keys and the `⌥↵` menu (`NodeActionsMenu.vue`): one that does not apply says why and changes nothing. ⚠️ A key does what
its button does, confirm included; the one change is `a` (go-ahead) with an Undo toast and no confirm (decided 2026-11-12).
`n`/`p` stepped the lens until then: `j`/`k` do now, and `p` opens the PR. Search is `lib/nodeSearch.ts` (`/`, ⌘K, Shift Shift;
id, title, `#n`, `repo#n`, a PR's number), and `?focus={id}` focuses a card without opening it. **The table** (stoat#243,
`lib/planTable.ts`, `components/PlanTable.vue`, `?view=table`, `t`): attention, then worked, then the rest, each in the board's
reading order, lens-filtered; a selection (`x`, `⇧X`, the boxes) gives or withdraws go-aheads through the band's batch endpoint and
confirm, and a row that leaves the table leaves the selection (`stillSelected`).

**Controls read as controls** (stoat#236): the plan's toggle says on or off (`aria-pressed`; ⚙ agents create issues), and the machine is in the
app's top bar, not a plan's header (`components/MachineControls.vue`, pure in `lib/machineControls.ts`): "⟳ N" (the words in its tooltip since stoat#239,
so the bar fits a 1,024px window; below 1280px the tabs and gaps tighten and the connection is a dot), the live claims whose agent is there across
active plans (`workingClaims`, from the roster's claims, polled every 30s; it counted live Claude sessions until stoat#238, this conversation included).
A person's step carries `PersonIcon` (👤) on the card, "Ready for you" and the
⚑ menu and queue. A card of a kind an agent works toggles ⛰ heavy (#191) and 🔒 exclusive (#221) through `POST .../nodes/{id}/machine-use`
(`SetNodeMachineUse` → `NodeMachineUseChanged`, `NodeStatusView.Heavy` / `Exclusive`): its own event because a replace clears the go-ahead, and how much of the
machine a node takes says nothing about whether an agent may start on it (`marking_a_card_heavy_or_exclusive_never_clears_its_go_ahead`). A person's REST, MCP
only as the lead's relay; agents still set both through `change_plan_node`. It writes `uses` in the parser's order, so the export of a toggled card imports back as no change.
The title's ✎ renames a plan (`lib/planRename.ts`, the existing `PATCH /api/plans/{slug}`, `PlanHeaderChanged` with by and at): the TITLE only, since the slug is the key of
the plan's stream, every claim, gate and cross-plan reference; an unchanged title sends nothing.

**A review node** (stoat#125, `Coordination/Reviews/`): kind `review`: a review of the plan's work as a whole,
which changes nothing. Its agent (the claim holder) records findings with
`submit_review` (MCP) or `POST .../nodes/{id}/review` on `review/{plan}/{node}`; a resubmission replaces only undecided
findings. A PERSON accepts (`.../findings/{fid}/accept`: the fix node — a test-run gate by default, titled and briefed
by the finding, starting from the review's own dependencies — is added, and the review is linked to depend on it, so
the PR beyond waits), rejects (`.../reject`, with a reason) or signs off a review that found nothing
(`.../review/sign-off`). Status: `waiting` (no submission, free to claim) → `findings` (a person decides; not ready) →
`fixing` (accepted fix nodes not done) → `done`. ⚠️ No MCP tool but the lead's relay (`decide_review`) decides a finding
(`a_reviewers_finding_never_becomes_plan_work_without_a_person_accepting_it`) and an empty review is not done until signed
off (`a_review_never_decides_its_own_completion`). The card's findings button opens `ReviewFindings.vue`.
**A red gate's findings** (stoat#270, #248 case 2.3-2.4, decisions 6 and 7) ride the same stream and tools: `submit_review` takes a
test-run gate's holder too (`refusalFor`; sign-off is refused, a gate's runs decide it). A gate finding needs a `cause`
(`FindingCauses`: product, test, environment, tooling, flaky, lane-clash; product names its `repository`), and may carry `fixKind`
and `evidence` (`FindingEvidence`: failing tests, step, framework, re-run). With an open finding a gate not done or running reads
`findings` (a need; not ready). Accepting (`ProposedFix` → `gateFix`) adds an unbound `issue` in
the suggested repository (else the gate's), depending on nothing, its brief carrying the evidence (`GateFixBrief`), or a `person` node; the
gate is linked to depend on it, so it waits on its fixes. Whoever works a red gate stops re-running the whole gate, re-runs
failing classes alone with no tag, compares frameworks, reads `failing_tests` / `failing_spec` / `flaky_ledger`, and
submits one finding per cause. Refused answer: `a_gate_finding_never_becomes_plan_work_without_a_person_accepting_it`.

**Shared resources** (stoat#101). A plan declares `resources: { postgres: { capacity: 1 } }`
(YAML, `declare_plan_resources`, `PUT /api/plans/{slug}/resources`; `PlanResourcesDeclared` replaces the map) and a node
`uses: [postgres]`, validated against it in the parser and in every planning command (a resource still used cannot go).
⚠️ A plan-scoped resource is a declaration: `get_plan` carries it, and the sessions working the plan honour its capacity among
themselves. The server enforces only what is scoped to the machine (below).

**Machine resources** (stoat#191, `Claims/MachineResources.cs`, pure): `scope: machine` on a declared resource (`docker-fleet: { capacity: 1, scope:
machine }`, `PlanResourcesDeclared.Machine`, `declare_plan_resources`' `machine`, exported) makes it the whole machine's, and `heavy` is built in: a node with
`uses: [heavy]` needs no declaration and runs one at a time across every plan and repository, while light work carries on (nov-5: the Polecat and
Wolverine local gates overloaded the box; `exclusive` would have stopped everything). Enforced by the SERVER: a node HOLDS while it has a live
claim (orphaned not) or a `gate exec` of it is still running on this host, released claim or not (stoat#204,
`a_released_claim_never_releases_a_resource_its_running_gate_still_holds`). A claim is refused as `Held` ("waiting on heavy, held by polecat/pc-gate for 41
minutes"), a ready node's `Launch` says `machine-resource`, and `PlanStatusView.MachineResources` lists holders.
Two plans declaring different capacities share the smaller. ⚠️ A `gate exec` start asks to wait (`GateRunStartRequest.Wait`): while another node holds the
resource it records nothing, says who holds it every 5 minutes, and asks again every 15s; `--no-wait` (and an older exec) records at once, since gate exec never
fails the command. Every claim and start on a machine resource appends to `slots/machine`, the #197/#221 race guard
(`MachineResourceRaceTests.two_heavy_gates_never_run_at_once_across_plans_and_repositories`).

**Verifying a gate again** (stoat#124, #257). The card's **⟲ re-verify** on a done gate (a person's, MCP only as the lead's relay, `POST .../nodes/{id}/reverify`,
`GateReverifyRequested` on the plan stream, never exported) makes a pass from before the request stop counting: the gate reads `stale`, ready again, and its dependents wait.
On a gate with steps every step reads `pending` until a run that STARTED after the request decides it (`GateEvidence.Since`; the gate keeps its
old `ProvenAt`/`Proof`, the zoom and Activity keep the older runs): `a_reverified_gates_steps_never_read_passed_from_before_the_request`.
`reverify: on-branch-change` on a test-run gate (YAML, MCP, the editor's checkbox) is the author's word that the gate verifies the whole branch, so its pass stands only for the
tree it ran on. It is stored and exported, and `get_node` carries it; the server watches no branch, so whoever works the plan runs the gate again, or a person asks with ⟲.

**A gate says what it proved** (stoat#228, `GateProofView` on `NodeStatusView.Proof`): the commit its runs passed on and
whether the tree was dirty, from the evidence (a dirty pass keeps it, though it has no `ProvenAt`). The card leads with `proven at 96b9202 · dirty`, amber when dirty.
⚠️ **A dirty proof is `stale`, not done** (stoat#256, `PlanStatus.rearmed`, `NodeStatusView.StalePass` `dirty`;
its passed steps read `stale` so whoever runs it next reruns them): ready again, its dependents wait
(`a_gate_pass_on_a_dirty_tree_never_reads_done`). A
person accepts the pass as it stands (`POST|DELETE .../nodes/{id}/accept-stale`, `GateStalePassAccepted` / `...AcceptWithdrawn` on the plan
stream, `NodeStatusView.StalePassAccepted`, never exported; the lead relays it as `accept_stale_gate_pass`); it counts for a pass whose
`ObservedAt` is not after it, so a newer run replaces it (`a_person_accepted_stale_pass_reads_done_until_a_newer_run`). `StalePasses.ForAsync`
refuses one with nothing stale. A Bobcat-decided step or exact-tag run carries the commit (and `ProvenAt`) of the GREEN exec run that
launched it (`a_run_backed_pass_still_carries_the_commit_its_exec_run_recorded`); none launched, no commit.

**`stoat gate run <plan>/<node> [--parallel N] [--step id]...`** (stoat#155, `GateRunCommand`, answered in `Program.cs` before
any host like `gate exec`). Reads the gate's declared steps from the plan's export (`PlanParser.Parse`, so every step field is what an
import reads) and runs each through `GateExec.RunAsync` itself, at most N at once (default 1), starting in declaration order; every
selected step runs, the exit code is the worst, a summary line per step closes it, and parallel output is `[step]`-prefixed a whole
line at a time. Steps run from the checkout ROOT (`GitRemotes.FindRoot`), and a gate naming a `repo:` other than this checkout's remote
is refused (`GateRunCommand.NotThisCheckout`). ⚠️ Parallel steps race on the ONE `gate/{plan}/{node}`
stream: `GateEndpoints` wraps every gate append in `GateAppendRetry` (a whole new handler invocation per attempt, bounded, jittered;
409 only when every attempt lost), and `GateAppendRetryTests` forces a real store conflict by landing another step's start from inside
the handler's `IPlanReader.LoadAsync`, between its fetch and its append.

**Gate steps and live progress** (stoat#99). A gate's `steps:` (`GateStep(Id, Title?, Run?, Cwd?, Env?, Timeout?)` on
`PlanNode`, through `BuildNode` / `ToSpec`, so `PlanExportTests` covers them) make exec evidence count
per step: done only when EVERY declared step has a passing `--step` run, and an undeclared step
stands in for none (`GateStepsTests`). `NodeStatusView.Steps` carries each step's state. A step's `cwd` / `env` /
`timeout` (stoat#154) ride a `stoat gate exec --step` line as `--cwd` / `--env NAME=VALUE` / `--timeout` (`GateExec.Flags` writes exactly what
`GateExec.Parse` reads; `Durations` is the one duration grammar, `20m` or `00:20:00`, exported canonical). `GateExec`
applies them: the step's env first, then Stoat's own `BOBCAT_RUN_TAG` over it. A step's OWN tag (`--env BOBCAT_RUN_TAG=…`, or a
leading `BOBCAT_RUN_TAG=… cmd` assignment, which `GateExec.LeadingAssignments` peels off the shell's way) is replaced, said in one
line, and the step still runs (stoat#155: it used to exit 2, which broke a Nuke target that sets its own); the recorded command keeps
the assignment, so it still matches `run:`. The plan parser still refuses `BOBCAT_RUN_TAG` in a step's `env:` at authoring; past the timeout the process tree is killed, the exit
code is 124 and the finish carries `TimeoutSeconds`, so `GateRun.Timeout` / `DescribeExit` say `timed out (limit 20m)`
rather than a bare exit code. `GateStep` has value equality over `Env` on purpose: a record's reference equality on the
map would make every save a `NodeChanged` and every export a diff. A gate may also name its `repo:` (stoat#154): the
checkout its steps run in, which `gate run` honours (refused from a checkout of any other repository; a gate
naming none runs anywhere). The SPA's `nodeAuthoring.ts` carries the three
step fields and the gate's repo through a replace without inputs for them yet; `change_plan_node` replaces wholesale,
so dropping them there would have silently changed the gate. ⚠️ **The command is compared**
(stoat#122, `GateCommands`): a pass whose recorded command is not the step's `run:` word for word (shell
tokenized) is a `mismatch`, which never passes the step (`a_step_passed_under_another_command_than_declared_never_counts_silently`);
a person accepts it by editing the step to what ran, or the declared command is run. And a `dotnet test` step is
**checked when written** (`StepChecks`): project exists, is a test project, targets the `-f` framework, read from
the csproj and the `Directory.Build.props` above it in the checkout the author names (`checkout` on the MCP tools,
`Checkout` on the REST body, `?checkout=` on import), when it is on this machine.
Warnings only, returned as `warnings`; no checkout, no check (`no_checkout_never_blocks_authoring`). ⚠️ Live progress
is MEMORY ONLY: `StoatObservationReader` takes the run console's `MonitorRunRegistry` (optional; absent
in the test host) and builds a `LiveRunCache` per load, so a running gate's detail says "37 of 120
finished, 2 stalled" again without the store recording a tick (stoat#93). The plan card prefers the
SPA's `runs-store` (fed over SignalR, so newer than the fetched status) and falls back to
`NodeStatusView.Progress`. **A step that runs a Bobcat `Gate`** (stoat#167, bobcat#772) publishes one run per unit under
`{plan}/{node}/{step}/{project}.{framework}` (the Gate takes the process's `BOBCAT_RUN_TAG` as its prefix):
`BobcatStatusCache.LatestUnder` gives the latest run per unit, and the step is the worst of them, running while any unit
or its wrapping exec run is (the Gate starts units as workers free). With an exec run, only units started at or after it
are its attempt; a wrapping exec run that finished red fails the step even when every published unit passed, since a unit
whose host never started publishes nothing. `GateStepView.Units` carries them, one card each in the zoom view. A step's
`env:` still may not name `BOBCAT_RUN_TAG`: exec stamps over it, so the plan would say one tag and run another.
**A gate with no steps** reads the same units under its own tag (stoat#182, `GateEvidence.ObservedUnits`, `NodeStatusView.Units`) when no run has the exact tag; an
exact-tag run still decides first. ⚠️ Only the `{project}.{framework}` shape counts (`UnitRun.IsGateUnit`), since a run tagged for a step must never prove a gate that
declares none (`a_step_tagged_run_never_proves_a_gate_that_declares_no_steps`). A Bobcat run stamps no commit, so only a green exec run wrapping the units proves one.
**A red step says what kind of red, and which tests** (stoat#269, `Gates/GateFailures.cs`, pure): `GateStepView.Failure` is `build` / `tests` / `timeout` /
`mismatch` / `abandoned` (`GateFailureKinds`), `FailedTests` the count, `Failing` up to five `FailingTestView`s (name, first line of the message, run, uid);
a gate with no steps carries the same on `NodeStatusView`. Failed scenarios first (the runs' `Failed`, else memory), then a compiler/MSBuild/NuGet/SDK error
code in the exec tail (`GateOutput.BuildError`; MSB4181/MSB3073 wrap test tasks, so not those), then a test summary in the tail (`GateOutput.TestsFailed`),
then an exec run red with no Bobcat run started in its window is `build`. ⚠️ Description only (`a_steps_failure_kind_never_decides_the_gate`,
`a_build_that_died_before_any_test_ran_never_reads_as_failing_tests`). Which tests is MEMORY: `ObservationStores.FailingTests` (`FailingTestCache`) reads the
run receiver's registry lazily per load, only for the runs a red gate names, never stored (`the_failing_tests_on_a_card_are_never_stored`); `NodeDetails`
derives with `Unbounded()`, so the zoom lists every one, each linked to its spec page (the `failing_spec` read). A supervised suite's tests have no message
until JasperFx/bobcat#825: the name alone. The card's chip reads `core build ✕` (hatched) or `core tests ✕ 12`. A red gate's worker
diagnoses it into findings a person accepts as fix work (stoat#270, beside the review node above).
A fresh claim on a gate with declared steps starts with them as its checklist (`ClaimStepsDeclared`, each step's
run tag `{plan}/{node}/{step}`), so the agent view shows it before the agent says a word; a renewal never re-seeds.

**The go-ahead, the merge policy, expedite and cloud agents** (stoat#68, #69). An issue node's work ends at a PR saying `Fixes #n`, and the node is done only when
GitHub observes the issue closed. Who merges is the node's `merge:` policy, per node: `manual-review`
(the default; the status SAYS so rather than null, or "needs a human" missed default-policy
reviews) or `merge-on-green`: the PR may be merged with no review once Stoat observes its CI green. ⚠️ Stoat itself merges nothing; whoever works the plan
acts on the policy, and never while one of the node's dependencies is not done (`NodeStatusView.Unmet`, stoat#227). A person flips it from the card's
pill (`NodeMergePolicyChanged`, `POST .../nodes/{id}/merge`), which keeps the go-ahead where a
`NodeChanged` would clear it. ⚠️ **Only a person turns it on**: the pill's MCP twin is the lead's relay alone,
and `add_plan_node` / `change_plan_node` / `import_plan` send `FromAgent`, which
`PlanHandler.AgentAutoMerge` refuses for any node MOVING to merge-on-green (an agent passing back a
person's setting while editing is fine, and back to manual review always is).
`PlanToolsTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_on_merge_on_green` is named for it. The second
checkpoint is the **go-ahead**: an issue is not free to take until a person has approved it
(`NodeApprovedForAgents` on the plan stream, `POST /api/plans/{slug}/nodes/{id}/approve`, the plan
page's button; its `Launch` says `go-ahead` until then). It is kept beside the nodes in `PlanRecord.Approvals`, never in the YAML, and is
cleared by a change to or rebinding of the node. ⚠️ Over MCP only the lead relays it: an
agent able to approve its own work is no checkpoint. A band's **approve all** (stoat#127, per repository band since #235,
`POST /api/plans/{slug}/approve` `{nodes, by}`, `ApproveNodesForAgents`; `DELETE ...?node=` withdraws) records one
`NodeApprovedForAgents` per node with the same by/at, skipping (and naming) a card that went done, unbound or
approved since the confirm. ⚠️ **The go-ahead is read in ONE place**, `Plans/PersonControls.cs` (`GoAhead.Of`,
`GoAhead.WhyNot`), stamped by `PlanStatus.ForAll` as `ApprovedForAgents` and `Approvable`: plan_status,
next_ready_nodes, `/api/plans/ready` and the page's band header all read those fields
(`plan_status_and_next_ready_nodes_agree_on_every_go_ahead_and_expedite`; seen disagreeing 2026-10-16). **Expedite**
(stoat#131, `NodeExpedited` / `NodeExpediteWithdrawn`, `POST|DELETE .../nodes/{id}/expedite`, the card's ⇡) is the
same kind of person-only control: `PlanRecord.Expedited`, never exported, MCP only as the lead's relay
(`PersonControlsTests.a_worker_can_never_approve_or_expedite_its_own_node`), kept through a `NodeChanged` (its turn, not its content) but cleared by
a rebind or removal, and DERIVED away once the node is done (`Expedite.Of`; nothing appends when an issue closes). It says "take this next";
it never skips the go-ahead, a resource or a dependency.
**Cloud agents** (stoat#140, `Plans/PersonControls.cs` `CloudAgent.Of`): a node is kept for a cloud agent by a person's ☁
(`NodeMarkedForCloud` / `NodeCloudMarkWithdrawn`, `POST|DELETE .../nodes/{id}/cloud`, `PlanRecord.CloudMarks`, never exported,
MCP only as the lead's relay, kept like an expedite) or the plan's own `agent: cloud` (`PlanNode.Agent`, through `BuildNode` / `ToSpec`, MCP
`placement`); `NodeStatusView.Cloud` says which, and its stance is `held`, "kept for a cloud agent". A cloud agent claims the node `where: cloud`, with the URL of its
session as the claim's `Link` (`NodeClaimed.Where` / `Link`, `ClaimRenewed.Link`, `NodeStatusView.ClaimWhere` / `ClaimLink`), and renews its own lease: no probe
here can see it, so its lease is its sign of life.
**Red main and the PR line** (stoat#143): the sweep's query reads the default branch's CI (`defaultBranch:
defaultBranchRef`, `GitHubGraph.ParseDefaultBranch` → `CheckCountsCache.RecordBase`, memory, keeping the commit it went
red at) and each failing check run's annotations (by their own query since stoat#169; `PullRequestLive.FailingTests`, never warnings or "Process completed").
`PullRequestView.BaseRed` / `RedOnBase` (every failing check also fails on the red default branch) say a PR is red only because its base is.
**The node whose merge turned main red** (stoat#259, `GitHub/BaseBreaks.cs`, pure): the sweep's `PrFacts`
reads `mergeCommit { oid }`, a scalar (dry run on JasperFx/bobcat: 16 points for 60 references with it and without;
`the_sweep_query_cost_never_moves_for_the_merge_commit` estimates by GitHub's rule). `ClosingPr` / `GitHubObservation.MergeCommit`
is kept for a MERGED PR only (an open one's is GitHub's test merge, which moves) and survives a read that leaves it out
(`KeepingKnownFacts`). `BaseBreaks.Of` / `For`: the node whose merged PR's merge commit is EXACTLY `BaseRedView.Since` (squash or
merge commit) gets `NodeStatusView.BrokeBase` (the card's amber lead `merged #819 · main red since 7c438f1 (NETSDK1045, build)`,
`lib/brokeBase.ts`) and the need `fix-base` (stance `you`) until the branch is green or any plan node's brief carries
`BaseBreaks.Marker` (`stoat-base-red:{repo}@{sha}`; never change it). ⚠️ Only a red the sweep saw
TURN (`BaseRedView.Turned`, green on its previous read): after a restart `Since` is only the latest commit
(`a_red_main_the_sweep_never_saw_turn_is_never_attributed_to_its_latest_merge`). Not covered: two merges between two sweeps
blame the later one.
**The base fix as a node** (stoat#260, `Plans/BaseFixes.cs`, pure): the `fix-base` need carries "add the fix node" (`lib/brokeBase.ts` `offersBaseFix`;
needs panel, card, zoom, `⌥↵` `base-fix` with no key), which posts `POST .../nodes/{broken}/base-fix` as a person; the lead relays it (`propose_base_fix`).
The endpoint builds the node from the status (`BaseFixes.Propose`): `{node}-fix-{branch}` (unique), unbound issue, manual review, brief with
the failing checks and tests, the merge and PR, "fix it on {branch} in a new PR; do not revert unless a person says", the `workflow`-scope note
and `BaseBreaks.Marker` last. `ProposeBaseFix` (`BaseFixHandler`) appends `NodeAdded` + `BaseFixProposed` + a `DependencyAdded` for each node of
the plan in that repository whose OPEN PR is `RedOnBase` (`BaseFixes.Held`; nothing unstarted), appending nothing when any active plan's brief
has the marker (`a_second_fix_is_never_proposed_for_the_same_red_commit`); `FromAgent` refuses merge-on-green. A red-on-base PR with
an unmet dependency is `waiting` (its `BlockedBy` names the fix), not `broken` (`NodeStances`). It is worked like any unbound issue: a go-ahead, and `RealizeIssues` to file it
(`a_proposed_base_fix_waits_for_a_persons_go_ahead`). `PlanRecord.BaseFixes` / `NodeStatusView.BaseFix`: `Touched` once anyone
but its proposer changes, binds, approves, expedites, marks, links or notes it; `Resolved` when the sweep sees the branch green (or turned red
again at another commit). Stoat never reverts a merge.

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
(`StoatObservationReader`, written to `IDocumentSessionFactory`). One async step in front of a
synchronous, testable derivation; endpoints and MCP tools call `await observations.LoadAsync(ct)`
then `PlanStatus.For`.

`Ready` = not done/missing/running, and every dependency done. Note this makes an `unknown`
node ready — defensible for gates (if Bobcat is not answering, no suite is running, so
launching one IS the action), but worth revisiting if it ever surprises someone.

### One canonical repository identity (stoat#64)

Plans name a repository `JasperFx/bobcat`, sessions used to name it by folder (`bobcat`), and runs by
local path (`/Users/…/code/bobcat`). `owner/name` is now the key everything joins on, and
`Stoat.Console/Repositories/RepositoryIdentity.cs` is the one place a path becomes it: it reads the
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
  that relative to the host's working directory would attribute it to whatever checkout Stoat runs
  from. A path that isn't a checkout here (a run published from another machine) stays unattributed:
  null is an answer, never a guess.
- **Resolution is observation, not registration.** It works whether or not the repository is
  registered, and it never registers one; registering is an assertion.

**Per-repository pills** (stoat#70): `PlanStatusView.Repositories` is `done/total` per repository,
counted through `RepositoryAttribution` (the same rule as the lanes), with one plan-level pill
(null repository) for slices, gates and unclaimed publishes. It needs the registered
repositories for publish attribution, so `ObservationStores.Repositories` carries them, loaded by
`StoatObservationReader` like the declarations. A pill is `Live` only while one of its nodes is
`held`, and the spinner lives on the pill rather than the plan.

**Runs tie to agents** (stoat#76) through `AgentRuns.For` (`GET /api/agents/{id}/runs`), strongest
link first and labelled: `session` (the run's `run_started.session`, which Bobcat stamps from
`CLAUDE_CODE_SESSION_ID`, bobcat#389), `claim` (its tag is `{plan}/{node}` of a claim the
session holds), `inferred` (its checkout is the session's tree). ⚠️ A run stamped by ANOTHER
session is never inferred onto this one by its path: that is the shared-checkout case the stamp
exists for. The run board shows the repository slug as a pill (learned from `/api/runs`, since
events carry only the local path) and filters by it. Bobcat 0.29.0 carries `session` and
`command`, and `ContractRoundTripTests` round-trips both through Bobcat's own client (stoat#80).
⚠️ `Contracts/MonitorEvents.cs` is a hand-kept MIRROR of Bobcat's wire (Stoat references no Bobcat
assembly), so a field Bobcat ADDS is silently dropped at ingest — `StepCell.Value` (bobcat#396) was,
for a whole release, and every table literal's inputs rendered empty.
`ContractRoundTripTests.the_mirror_has_every_field_bobcats_wire_records_carry` now fails on a bump
that adds one; add the field and run `dotnet run --project src/Stoat.Console -- generate`.

**Acceptance and theory rows** (stoat#133/#134, Bobcat #586/#585). `SpecOutcomes` (Stoat.Console/Runs) is the one
reading of the outcome words. `AcceptanceFailing` is an Acceptance spec not yet passing: neither green nor a failure.
A run gate reads the EXIT CODE, so a run whose only non-passing specs are these is done, and its detail says
`acceptance: failing N`; a SLICE bound to one stays `waiting` (not built yet), never `failed`. Exports call it skipped.
A theory / `[TestCase]` / `[DataRow]` row is its own spec naming its method in `ParentSpecId`; everything that joins on an
identity (slice gates through `SpecEvidenceCache.VerdictFor`, `slice_coverage`, the Event Model page) folds the rows:
failed when any row failed, green only when every row passed, each row picked by the #29 tag rules first. A verdict
recorded under the method before it had rows counts until the rows are newer. ⚠️ Rows group by `ParentSpecId` ONLY,
never by parsing an identity (`a_row_looking_identity_without_a_parent_is_never_parsed_into_the_method`). Since Bobcat
1.0.0-rc.1 these are typed round trips in `ContractRoundTripTests`, and the reflection check
(`the_mirror_has_every_field_bobcats_wire_records_carry`) covers every field. The mirror also carries rc.1's
`run_finished.skipped` (bobcat#655), `scenario_finished` `logs` / `attachments` / `suppressedAttachments`
(bobcat#547/#571) and `test_started` / `test_finished` `specId` (bobcat#515); nothing renders or folds on them yet.
Since rc.3 the check also covers `run_progress`'s verdict split and busy workers and `run_finished.droppedEvents`
(bobcat#767/#771), which `IngestionToleranceTests` had pinned from raw JSON while the package predated them.

**The repository lanes** (stoat#74, `GET /api/repositories/lanes`, the Repositories tab) are
`RepositoryLanes.For`, a pure join built FROM `PlanStatus.ForAll`, `AgentRoster.For` and
`RepositoryAttribution` rather than beside them, so a lane cannot disagree with the plan page,
the roster or the per-plan agents about status, readiness or claim health. One lane per canonical
slug that is registered, owns a plan item, has an agent in it, or ran a suite (case never splits a
lane). Items split into being worked / ready / waiting, with done only counted. A stopped session
holding nothing is not a presence, and a live one with no readable remote is listed as unplaced,
not dropped. Slices and gates name no repository and are in no lane.

### Session journals: session memory at metadata depth (stoat#4)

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
`/api/ingest` is Bobcat's run wire; this is Stoat's, under `/api/agents`.

### What a starting session hears (stoat#186)

`Sessions/SessionContext.cs`, pure, behind `POST /api/agents/session-context`. A sixth hook, `SessionStart` on `startup|clear|compact`, posts its payload and PRINTS the
answer, which is Claude Code's `hookSpecificOutput.additionalContext`: the repository's ready nodes with their skills, the claims on it, and its memories, at most
five of each. ⚠️ The hook is on every session on the box, so an empty 200 is the ordinary answer: only a repository registered, or named by an active plan, hears
anything (decided 2026-10-30), and `-f` plus `|| true` keep a refused or absent server silent. A nudge, and the text says so.
The zoom view's copy-to-start line (`lib/startCommand.ts`) opens a session on a ready node; Stoat launches nothing.

### `stoat setup`: one command wires a machine and a repository (stoat#174)

`Hosting/Setup/`. `ClaudeSetup` is the pure file half: the `stoat` entry merged into the repository's `.mcp.json`
(the git root above the cwd, a worktree's own root included), and six hooks merged into `{claude config}/settings.json`
— the two sidecars (`HookEvents`), the three journal hooks above and the session context, in the exact text `docs/guide/first-agent.md`
shows. `SetupCommand` adds the server check (`GET /api/about`, the receiver's `/api/ping`).
Answered in `Program.cs` BEFORE any host is built (like `gate exec`), so a first run prints no host start-up lines;
it is still a JasperFx command, so `stoat help` lists it.

⚠️ **Ownership is by RECORD, never by resemblance.** `{claude config}/stoat/setup.json` lists every hook and server
setup wrote. A hand-written hook identical to setup's is "already present", never recorded, so `--uninstall` cannot
take it; an entry setup wrote and a person then edited no longer matches the record, so neither an upgrade nor an
uninstall touches it. A later `setup` replaces only recorded entries whose text changed (a new URL, a new command).
Refused answers, each with a test in `SetupTests`: a file with comments (System.Text.Json would drop them), a file
that does not parse, and a `stoat` server setup did not write are all left exactly as they were. Each file it changes
is copied to `{claude config}/stoat/backups/` first; `--dry-run` writes nothing at all, backups and record included.

`./build.sh PackSmoke` packs, evicts the version from `~/.nuget/packages`, installs from the folder feed alone into a
clean `DOTNET_CLI_HOME` + throwaway `NUGET_PACKAGES`, runs `setup --dry-run`, boots on free ports with every data path
in a temp folder, and asks the SPA, API, receiver and MCP endpoint (`docs/publishing.md`). `publish.yml` pushes the
package that smoke tested, then runs `PublishedSmoke` against nuget.org.

### Repositories are first-class, and are the first formal memory (2026-09-04)

`Coordination/Repositories/` — one stream per repo (`repo/{owner}/{name}`), asserted events
folded into `RepositoryRecord`: packages published/consumed, CI workflow names, repo-level
dependencies with reasons, and append-only markdown notes with By/At (the memory shape).
`RepositoryHandler` refuses nothing it was told about the world (no dependency cycle check —
deliberate); re-asserting a known fact appends nothing. **Gates** (stoat#55) are repository facts
too: a build target an agent runs locally (`./build.sh CommitGate`), with what it composes.
Recorded by `declare_repository_gate`, replaced by name, and **never run by the server**: a person's or a
session's `stoat gate run` is what runs one (stoat#189). Not a node kind either:
a node kind implies a derivable status, and a gate's result is not observable until something posts it. `RepositoryTools` is the
MCP surface; REST is read-only (`/api/repositories`). Repository events are NOT on
`CoordinationEvents.All` — they change no plan's derived status; add them when a repositories
UI wants live updates.

**Repository icons** (0.6.0, `Repositories/RepositoryIcons.cs` pure, `RepositoryIconStore.cs`): a repository's own favicon beside its name in the
SPA (`components/RepoIcon.vue`, `lib/repoIcons.ts`; bands, cards, needs chips, pills, the Table, Repositories, Agents, ready rows). `RepositoryIconService`
reads each known repository's tree (`RepositoryIcons.Known`: registered plus every valid plan's nodes) through the sweep's token, REST, once a day
(`Stoat:RepositoryIconRefreshHours`), the blob only when its sha changed, standing down while the rate limit is spent; no token, no icons. `Pick`: `favicon.ico`
/ `.svg` / `.png` up to 512 KB, `docs/` first, then shallowest; ⚠️ samples, scratch, test, `*_Old` and node_modules folders and the ASP.NET / Vue CLI template
icons (`TemplateIcons`, by blob sha) are never a repository's (`a_template_icon_is_never_the_repositorys_icon`): JasperFx/jasperfx and wolverine carry
ASP.NET's byte for byte. On disk under `Stoat:IconsPath` (`~/.stoat/icons`), never the store. `GET /api/repositories/icons` lists only repositories with one
(so the SPA makes no request for the rest); `GET .../{owner}/{name}/icon` serves an SVG sandboxed (`Content-Security-Policy: sandbox`), since 5526 is
unauthenticated and an SVG opened on its own would otherwise run in Stoat's origin.

### Memories (2026-09-11, stoat#35)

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
FTS5 index `StoatStorage.ConfigureProjections` declares on title, body and the space-joined tags,
ranked by `bm25()` with the title weighted 3, tags 2, body 1 — those weights are in the index's
declaration order, so keep the two in step. ⚠️ **The prefix search always runs and is fused**
(stoat#82, both tiers): as a fallback for an EMPTY plain search, one whole-word hit anywhere hid
every longer form ("wolverine" missed "WolverineFx"). Whole words still rank first because a word is
a prefix of itself. It is handed `MemorySearchText.PrefixTerms`, the query's words only: neither
store's prefix search is safe for raw text (Marten's is a `to_tsquery` syntax error on `&`). `IMemoryReader` is the plain listing (scope, kind,
AND-ed tags, paging) and back-links. With an `IEmbeddingProvider` registered a vector leg joins it
over `MemoryEmbedding`; with none, recall is lexical-only, by design — most deployments have no
embedding model, and a recall that threw without one would make the memory context useless to them.

**The search surface is shared, and four local copies of it are gone** (stoat#45, on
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
  first (corrected in stoat#52): the projection is Async and the daemon resumes from its stored
  progression, so nothing replays on upgrade and a memory nothing touches again is never re-embedded.
  ⚠️ The corollary bites anything else: a NEW field on `MemoryEmbedding` is never filled in for an
  untouched memory, so it needs a backfill of its own.
- **The two `IMemorySearch` implementations stay two**, and not because of the search API: the Fisher
  tier indexes two documents and joins them, the Marten tier indexes one and lets the store fuse it.
  The contract has nothing to say about a document-shape difference.

⚠️ **Both tiers now narrow IN the search, not after it** (Marten in stoat#45, Fisher in stoat#52).
jasperfx#843's `filter` runs before the limit and before each leg's candidate depth. The failure it
closes is not a short list but an EMPTY one when every nearest match belongs to another scope — both
tiers have a test that fails with `[]` against the old code, and the Fisher one is the sharper of the
two because its wanted memory shares no token with the query, so the lexical leg cannot mask the
loss.

The Fisher fix needed `MemoryEmbedding` to CARRY `ScopePath` and `Archived`, since a filter is over
the document being searched and those live on `MemoryRecord`. Measured rather than argued: filtering
by in-scope ids instead (`x.Id.IsOneOf(...)`) is flat to ~1k ids then falls off a cliff — 204ms at
5k, 690ms at 10k, 2.6s at 20k — where the scalar equality is 19ms over the same 20k, the same as no
filter. Tags still narrow after the fact in both tiers' Fisher-side legs, because a per-tag
`Contains` over a JSON array is the one shape not every store's LINQ translates alike.

⚠️ **Two traps come with that denormalisation, each with a test named for it.** A refile or an
archival changes the narrowing and NOT the text, so the content hash matches and the shared plan
skips it — the projection therefore writes narrowing on the skip path too, with no model call, or a
refiled memory stays filed under the scope it left. And nothing backfills an async projection's
documents on upgrade, so `MemoryNarrowingBackfill` (a hosted service, no model calls, idempotent)
repairs embeddings written before the fields existed; until it reaches them the search's filter
tolerates a null scope, which is the old behaviour for exactly those documents rather than a wrong
one. Both the service and the tolerance can be deleted when no store predating stoat#52 is left.

⚠️ **The Marten tier's tests SKIP without a PostgreSQL carrying pgvector**, so they prove nothing on
a box that has none. CI provisions one (`.github/workflows/tests.yml`); locally, point
`stoat_postgres_database` at one before trusting a green run of `src/Stoat.Marten.Tests`.

**The MCP surface is `MemoryTools`** (stoat#37): `record_memory`, `recall`, `get_memory` (with
`includeHistory` reading the stream through `MemoryHistory`), `revise_memory`, `refile_memory`,
`link_memories`, `archive_memory` / `restore_memory`, `list_memories` — relaying
through `bus.InvokeAsync<MemoryCommandResult>` and the reader/search seams, exactly as
`RepositoryTools` does. `record_memory` mints an id from the title when the caller supplies none.

**A repository note is also a memory.** `AddRepositoryNote` still appends `RepositoryNoteAdded` to
the repository's stream and, in the same transaction, `Storage.StartStream`s a memory with
Repository scope and a deterministic id (`RepositoryHandler.MemoryIdForNote`). One note system,
not two. ⚠️ The id is `note-{owner}--{name}-{n}` (stoat#105): a single `-` mapped `jasper-fx/marten` and
`jasper/fx-marten` to one id and the second repository's first note threw. An owner never has `--` (GitHub's rule,
and registration refuses it). Notes minted before keep `note-owner-name-n`. **Case never splits a repository**:
`RepositoryRegistry` looks slugs up case-insensitively, and registering a spelling that differs from a registered
one only in case is refused naming the registered one (`case_never_splits_one_repository_into_two`); existing
stream keys are untouched, so nothing migrates.

**The memories screen** (stoat#73, `/memories/:id?`) rides REST twins of those tools in
`MemoryEndpoints`: `GET /api/memories` (list, filters as query: `scope` is a scope PATH such as
`repository/JasperFx/stoat`, `kind`, repeated `tag`, `archived`), `/search?q=` (the same
`IMemorySearch` recall), `/facets`, `/{id}` (links both ways and the whole history), and POST
`/{id}/revise|refile|links|archive|restore`. **There is no
delete**: archive is the verb, because it can be undone and keeps the history. A purge, for
something that must not be kept at all, would be its own mechanism. Bodies render through
`MarkdownView.vue`, which walks marked's LEXER tokens into Vue nodes: no memory text ever reaches
the page as HTML, so raw HTML shows as the text it is and only http(s)/mailto/relative links
become anchors. The screen refetches on the `memory_changed` push, so an agent's MCP write shows
up live.

**Memory is reactive** (stoat#39). The six memory events ride the `stoat-live` relay on their own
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

**A claim can carry a question** (stoat#114): `ask_person` (MCP) appends ASSERTED `QuestionAsked` to the claim's
stream — holder-only, live-only, one open at a time — and PARKS on the coordination signal until `QuestionAnswered`
or its timeout (default 1h), renewing the lease every 5 minutes because a parked agent is alive. The REST twin
(`POST .../nodes/{id}/questions`) does not park. A person answers from the card's **? answer** (`POST
.../questions/{qid}/answer`); ⚠️ no MCP tool answers (`an_answer_is_never_accepted_from_an_agent`), the question never
moves status (`a_question_never_moves_derived_status`) and dies with its claim (`a_question_dies_with_its_claim`).
`NodeStatusView.Question` feeds the card and the strip. Since stoat#141 a question carries the agent's `Recommended` default, `ask_person` parks
for up to 4h and a timeout appends `QuestionWaitTimedOut` (the question stays open; `questionId` re-parks it,
`QuestionWaitResumed`), so a question nobody is listening for says so. ⚠️ **One call parks at most 240s** (stoat#264,
`AskPersonWait`, `Stoat:AskPersonParkSeconds`): a client cuts a tool call off at its own timeout (300s is common) and the
worker then guessed, so past the limit it answers `pending: true` with the `questionId` and records nothing
(`ask_person_never_outlasts_the_clients_tool_timeout`); the answer says not to carry on with the recommendation while it
is pending, and to call again with the `questionId`.

**Answering an agent from Stoat** (stoat#141, `Plans/NodeConversation.cs`): one conversation per node, `GET|POST
/api/plans/{slug}/nodes/{id}/conversation`, built from the claim stream's questions. A reply goes to the question an agent is parked on in `ask_person`, on its
claim; with nothing waiting it is a 409. The SPA's top bar (`NeedsHumanAlert.vue`, `lib/personAlerts.ts`) counts `buildNeedsHuman` on every page,
questions first, and opens `AgentChat.vue` (one dialog, `stores/chat-store.ts`). Desktop notifications default ON for
`question` on macOS (`NotificationSettings.From`, `macOS`), still nothing off the box.

**Working through what waits on you** (stoat#223, `lib/personQueue.ts` pure, `components/PersonQueue.vue`): the ⚑'s own list (`alertItems`), one item at a time from "Work through them" or any
item in its menu, with Previous / Next and ← → (j / k). A question shows `AgentConversation` (the chat's body, which `AgentChat` now wraps in its own dialog), a go-ahead has Approve, a node of
yours has Mark done with its brief, and the rest opens where it is handled. ⚠️ The cursor is an item's KEY, never an index (`follow`): an item arriving ahead of you never moves you off what you
are reading, and when the item in front clears, for any reason, the queue moves to the next one that was after it.

**A plan run can have a lead agent** (stoat#120, `Coordination/Leads/`): the session supervising the run with the person,
first responder for its workers' questions and never the authority. `lead_plan` (MCP, the lead names its session) appends
ASSERTED `PlanLeadTaken` to the plan stream, refused while another lead's session is alive; `release_plan_lead` or a
person (`DELETE /api/plans/{slug}/lead`, the header chip's ×) appends `PlanLeadCleared`. Never exported. A question carries
`needs: agent | person` on `QuestionAsked`, settled when asked (left out: `agent` while the plan has a live lead, else
`person`). `QuestionRouting` is the pure rule: a question goes to the lead only when it is marked `agent` AND the lead is
alive, where alive is the session probe's answer (running, idle or awaiting input), never a timeout of the lead's own.
`await_questions` parks for the lead's questions (`not-routed` at once when Stoat cannot see the lead), `answer_question`
answers one (`QuestionAnswered.ByLead`), `escalate_question` flips it to `person` for good. `NodeStatusView.QuestionRoute`
and `PlanStatusView.Lead` feed the card ("? with lead"), the header and the strip (which leaves out lead-routed ones);
`CalloutNotifier.Due` takes person-routed questions, re-read when the coordination signal moves.
⚠️ Refused answers: `a_question_marked_person_is_never_answerable_over_mcp` and
`a_lead_whose_session_is_gone_never_leaves_a_question_unrouted`; #114's `an_answer_is_never_accepted_from_an_agent` is now
`..._that_is_not_the_plans_live_lead` and pins `answer_question` as the only answering tool. The lead holds none of the
person-only checkpoints of its own (`a_lead_holds_no_persons_checkpoint_of_its_own`), and Stoat still never launches it.

**The lead relays a person's controls** (stoat#244, decided 2026-11-09, reversing #120's "no MCP twin" on purpose; `Leads/LeadRelay.cs`,
`Leads/LeadRelayTools.cs`): every person-only control above has an MCP twin (`approve_for_agents`, `set_merge_policy`, `accept_partial`,
`mark_person_node_done`, `expedite_node`, `set_machine_use`, `mark_for_cloud`, `reverify_gate`, `accept_stale_gate_pass`, `allow_asserted_results`,
`set_realize_issues`, `propose_base_fix`, `add_person_note`, `decide_review`, `set_repository_ci`, `set_gate_stand_in`) that ONLY the plan's
declared lead may call, while `QuestionRouting.IsLive` sees its session, sending the endpoint's own command. Each takes `relayFor` (the
person) and stores it as `By`, the lead as `RelayedBy` (`IRelayedDecision`, an optional field, so old streams fold), and the Activity reads
"approved for agents, relayed by net11-lead" by the person. `LeadRelay.WhyNot` is the one gate: refused for a non-lead
(`an_agent_that_is_not_the_plans_live_lead_can_never_relay_a_decision`), a gone lead (`a_lead_whose_session_is_gone_can_never_relay_a_decision`),
an empty or self-naming `relayFor`, a node the lead holds a live claim on (`a_lead_never_relays_a_decision_on_a_node_it_holds_itself`: a worker
still cannot approve or merge its own node), and a repository no node of the plan names. Still a person's
alone: a purge and clearing a lead. The old "no twin" tests now pin this rule
(`RelayedControls.OnlyTheLeadRelays`). Re-verify, allow-asserted, CI off, a stand-in and a sign-off read `by` from `?by=` or a JSON body (`PersonWord`, net11 gotcha 17).

**A claim can carry the holder's steps** (stoat#55): `declare_node_steps` / `report_node_step` (REST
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
`src/Stoat/Persistence/StoatStorage.cs` — the one file allowed to say `using Fisher`.
`StoreDisciplineTests` scans the source tree to enforce that; everything else is written to the
`JasperFx.Events` seam (`GlobalUsings.cs` pulls in `JasperFx.Events.Documents`) and Wolverine's
store-agnostic handler surface: `[WriteModel]` / `[Entity]` / `Storage.AppendEvents`, projections
as self-aggregating `Projections.Snapshot<T>` documents with `Apply` methods (no projection class,
no store type). A second store is a twin of `Persistence/`, not a rewrite.

**Main store, not ancillary** (decided 2026-08-21, superseding the 08-17 ancillary plan): the
coordination context lives in the host's main store, registered by `AddStoatStore`. No
`IStoatStore` marker, no `[Storage(typeof(...))]` on handlers.

⚠️ **The add-on half of that decision is retired (2026-09-18).** It read "Stoat is either a
standalone application or an add-on to CritterWatch", the add-on shape contributing
`StoatStorage.ConfigureProjections` to CritterWatch's store. **Stoat is a standalone tool.**
Bundling it with CritterWatch is a commercial arrangement, not a technical one — and the
technical path was never as close as that sentence implied:

- `src/Stoat` is `PackAsTool`. There is no library package for another host to reference.
- `ConfigureProjections` takes **Fisher's** `StoreOptions`, so it could only ever have joined
  CritterWatch's SQLite flavour — not the Marten/Postgres one that is its primary.
- Since the console folded in, this host binds two ports, serves a SPA, runs the async daemon
  and hosts 88 MCP tools. That is an application, not a module.

What stays true: both stores use string stream identity and the same serialization choices, which
is why they still read alike to a human and to any future migration between them.

Two things learned the hard way: **handler classes must end in `Handler`** for Wolverine's
discovery — `ClaimHandlers` is a class handled by nothing, with no error; and
`chain.IsTransactional` is not proof a commit exists —
`ObservationRecordingTests.every_recording_and_claim_chain_actually_commits` is the gate that a
chain's generated code really ends in `SaveChangesAsync`.

### The store is the coordination bus (live updates, issue #3)

`StoatStorage` runs the async daemon (`DaemonMode.Solo`) and a Fisher → Wolverine subscription
(`PublishEventsToWolverine("stoat-live", ...)`) that relays every coordination event
(`CoordinationEvents.All`) as an `IEvent<T>` message. `Coordination/Live/CoordinationChangeHandler`
turns each into a pulse on `CoordinationChangeSignal`; the `await_*` MCP tools park on that
signal (5s backstop tick) instead of a timer, and `PlanStatusBroadcaster` waits on it, debounces
250ms, re-derives every valid plan from one snapshot and pushes `PlanStatusUpdated` — the same
shape as `GET /api/plans/{slug}/status` — through `SignalRBatchAccumulator` for any plan whose
derived status changed. Going through the store rather than the recording handler is what makes
it fire for events written by anyone (another process, a replay, the CritterWatch host). Wire
type names are the event's snake_case simple name (`SignalRBatchAccumulator.WireTypeName`);
`relayToStore.ts` folds `plan_status_updated` with `plansStore.applyStatus`, and `PlanView.vue`
keeps a 60s backstop poll only because a claim lease expiring is time, not an event.

### The Event Model's halves (stoat#92)

`EventModelStore` keeps one half per producer (`event-model.{source}.json`) and merges those naming the current model.
Since #92 it stamps each push (`model-halves.json` beside them; the file's mtime for a half from before) and lists the
halves (`GET /api/event-model/halves`, the canvas's "N halves" drawer). A half last pushed more than
`Stoat:EventModelStaleAfterDays` (default 7) before the newest half of its model is flagged, with a banner. ⚠️ A FLAG,
never a drop (`a_stale_half_is_flagged_and_still_merged`): a host export is pushed far less often than the spec
halves. A person removes one (`DELETE /api/event-model/{source}`, open like the wire); its next push brings it back.
Step 2 (stoat#126): the optional `root`, `repository` and `branch` query parameters on the push are kept per half
(`model-provenance.json`, `HalfProvenance`; `repository` resolved from `root` through `GitRepositoryIdentity` when only the
root came), and a merged half from another repository than the newest half, or another root of the same one, is flagged in
the same `Stale` reason as the age rule. ⚠️ Judged only on what BOTH pushes said: a half naming no provenance, or a newest
half naming none, is never flagged by it, and a push naming none clears the source's last provenance. The producers stamp
it once bobcat#532 and wolverine#5067 ship. A source name is letters, digits, `-` and `_` only (it was any character but
`.`, `/` and `\`, which let a query-looking string through as a file name).

### The Event Model tools' warnings (stoat#91)

`wolverine scaffold --json` (wolverine#4928) and `bobcat import-event-model --json` (bobcat#454) each write what they
could not decide, with stable codes. A person pipes either into `stoat warnings push` (`Hosting/WarningsPush`, answered
before any host is built, like `gate exec`; it also prints the warnings as text) or curls it to the OPEN
`PUT /api/event-model-warnings[/{source}]`, beside the Event Model wire. `Stoat.Console/EventModel/ModelWarnings.cs`:
`ModelWarningParser` reads both shapes into one `ModelWarning` (told apart by `notices` vs `callouts`), keeping scaffold
kinds `Edit` / `UnknownTrigger` / `Skipped` / `Warning` and every import code except `spec-project-file-kept` and
`merged-*`; `ModelWarningStore` keeps the latest report per source as `model-warnings.{source}.json` in the console data
path. A push replaces its source, so fixing and re-running is what clears a warning (observed). A person's dismissal
(`POST /api/event-model-warnings/dismissals`, `DELETE …/dismissals/{key}`) is the one assertion. ⚠ Refused answers:
`a_rewording_never_turns_one_warning_into_a_new_one` (the key is tool, code, subject and where, never the message) and
`a_dismissal_never_outlives_the_warning_it_was_about` (a push drops its source's dismissals for warnings it no longer
reports). `model_warnings_changed` refreshes the Event Model page's "⚠ n warnings" drawer, the slice drill-down and a
plan's slice card badge (`NodeStatusView.Slice`, `?slice=` deep link).

## Not built yet

- **A warm snapshot behind `IObservationReader`.** Every request loads the documents today,
  which is fine for a localhost tool and honest about where the record lives; the subscription
  above could maintain a warm copy if it ever matters.
- **Full transcript capture.** Session memory is captured at metadata depth (below); the
  turn-by-turn transcript is a later opt-in, once a projection wants it.

## Naming conventions

Carried over from Bobcat, and they are load-bearing there:

- **Pascal casing for all public or internal members** — `SweepAsync()`, `LatestFor()`.
- **camel casing for all private or protected members** — `gateNode()`, `_gate`, `keyFor`.

Accessibility is visible at every call site: an uppercase call reaches outward, a lowercase one
stays inside the type. Private instance fields keep the `_` prefix. Types stay Pascal
regardless of accessibility.
