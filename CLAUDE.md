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
- **A person on this machine, on Stoat's own page** (`LocalPersonRequest`), for the two routes that start or shape a
  process here (`POST /api/plans/{slug}/runner-start`, `PUT /api/repositories/{owner}/{name}/runner-launch`):
  `LocalRequestGuard.IsLocal`, a loopback `Host` (DNS rebinding), the page's `X-Stoat-Person` header (a cross-origin
  page cannot send it without a CORS preflight, and Stoat configures no CORS) and, when the browser sends `Origin`,
  the server's own.

**Serving other machines is an explicit opt-in, in two steps**: an address they can reach (`ASPNETCORE_URLS`, or
a reverse proxy on the box) AND `Stoat:AllowRemoteRequests=true` (`Stoat__AllowRemoteRequests`). A wider address
alone serves nobody new, and startup says so (`ListenAddresses.Notice`); with both, startup warns that the server
is open with no authentication. ⚠️ Opting in never reaches `LocalPersonRequest`: starting a runner stays this
machine's (`a_server_told_to_serve_other_machines_never_lets_one_start_a_runner`).

A new route that starts a process, or does anything else only a person at this machine should, calls
`LocalPersonRequest.Refusal(context)` first and gets a test named for each refusal (`RunnerStartTests`,
`RunnerStartHttpSpecs`). Everything else is covered by the guard with no per-route code.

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
all, and `PullRequestView` (`NodeStatusView.Prs`) is the ONE shape the card's PR line, the strip, the MCP
payloads and the runner's follow-up read. Settled facts ride the stored observation (`ClosingPr` /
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
it is applied by `run-plan` (`publishesToStoat`, every agent, setup and verify command), `gate exec`
and `stoat runner` (receiver FIRST: a resident runner takes commands from the first URL only).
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
links to the PR itself; `merge-on-green` is left out, since the plan RUNNER merges it through the API,
never GitHub's native auto-merge), and a runner's `fix` callouts (stoat#129, #132).
`NodeStatusView.Merge` carries the policy. The link/unlink endpoints take the dependency in the
body/query — a slash in a path segment does not survive routing.

Node kinds: `issue`, `pr`, `publish`, `consume`, `test-run-gate`, `slice`, `review`, `person`. Publish/consume are
not NuGet-only (stoat#12): `feed: npmjs.org` makes a publish node read the npm registry through
the same `INuGetFeed` seam (`NpmRegistryFeed`, which unions what it has seen so a stale CDN read
never retracts a version), and a consume node's `manifest:` names the pin file — a `package.json`
pins the floor of its range, anything else is read as MSBuild XML.

**The chapter runner** (`stoat run-plan <slug> <projectDir>`, issue #24) builds a plan's slice
and test-run-gate nodes unattended (gates since stoat#97: the agent gets the gate's title, done is a
green run under its tag, and it is judged on its committed branch exactly like a slice): claim over the work-loop endpoints BEFORE spawning (the prompt names
the claim — an agent left to re-derive next work orphans the claim it holds), one git worktree
per agent, staggered spawns, per-attempt budget caps, bounded retry with a loud one-time
give-up, `.stoat-stop` halts new claims without touching in-flight work. **No auto-merge into
main**: a green gate proves the specs pass in the worktree, not that the merge composes — finishing
prints the merge command. The one exception is a plan's own **integration branch** (stoat#100,
decided 2026-10-14): with `branch:` in the plan header, each node's worktree is cut from that branch,
and a finished node lands on it, never on main. A missing branch is cut from the remote's default branch after a fetch, never the checkout's `HEAD` (stoat#106; `--base` overrides), since a shared checkout is often on someone else's branch. `IntegrationBranch` rebases and fast-forwards first,
falls back to a `--no-ff` merge commit only when the rebase conflicts, and parks the node when the
merge conflicts too (both aborted, nothing moved); the runner never resolves a conflict. It works in a
worktree it owns (`<project>-<plan>-integration`) and refuses to start if the branch is checked out
anywhere else. Whether a node landed is asked of git (`merge-base --is-ancestor`), never remembered,
and a node whose same-plan upstream is done but not landed is not launched (`RunnerConfig.Unintegrated`),
because its worktree would start without that work. ⚠️ **An issue node's work lands on the DEFAULT branch**
(a person merges its PR), never on the integration branch, so a done upstream issue would leave every
dependent starting without it (stoat#108, found when `core-mode` was built without the merged design
decisions). `UpstreamIssues.ToIntegrate` picks the done issues in this checkout's repository that a
not-done node still depends on; the runner asks GitHub for the closing PR's merge commit (GraphQL
`closedByPullRequestsReferences`, cached per node), fetches it if needed, and `IntegrationBranch.TakeUpstream`
fast-forwards to it or merges it (NEVER a rebase: the branch already carries landed nodes). Until it is
carried the issue sits in `Unintegrated`; a conflict holds its dependents with a callout. `main`/`master`/`trunk`/`develop`/`HEAD` are refused
as a plan branch. The PR from the integration branch to main stays a person's.
`IntegrationBranchTests` builds real repositories for each outcome.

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
`gateRunning` (`GateEvidence.StillRunning`), and the prompt's `GateWait` says to wait for the exit code in the foreground.
The finish carries the wrapper's duration and the last 1 KB of the command's output, BOTH streams
(`GateOutput`; MSBuild writes its errors to stdout, so a build that died before any test ran leaves
stderr empty), which `GateRun.DescribeExit` turns into `exited 1 after 7s: …error NETSDK1005…` on the
detail, the step chip and the Activity. Description, never evidence:
`GateEvidenceTests.the_output_tail_never_decides_a_gate`. A failed card whose claim is `held` reads
`failing` ("agent still on it") with no ready badge (`lib/cardMotion.ts`): presentation only.

**The resident plan runner** (stoat#102, `Coordination/PlanRunners/`, `Runner/PlanRunnerLink`,
`Runner/ResidentControl`). `run-plan --watch` registers as the plan's runner, holds a command stream
open and reports state; `--paused` waits for a person's Start. The plan page's panel sends `start` /
`pause` / `resume` and a node's `restart-node` (which stops a running agent, releases its claim and
clears its attempts). Plain typed JSON under `/api/plans/runners`, NOT the CloudEvents
runner wire: both ends are Stoat, and with no generic mapper there is no any-type hazard to allowlist.
`PlanRunnerRegistry` is in memory like the Bobcat one: an open stream IS a live runner, a command is
pending until acknowledged and resent to a replacement stream. ⚠️ Every `run-plan --watch` mints a new
runner id, so a crash or a swap leaves the old entry behind, frozen at its last report (stoat#112). A
runner with no open stream is judged when read: `gone` at once when its pid (and `ProcessStartedAt`) is
dead on THIS host (`PlanRunnerLiveness`, the gate-run probe), `disconnected` after `ReconnectGrace`
(30s; inside it a restart's reconnect is in progress, and the panel says "reconnecting…" rather than
telling anyone to start another), and either one reports no `Running` and no callouts, only a "was
running …" detail. A newer registration for the same plan, host and checkout drops a disconnected one
at once, `RetireAfter` (1h) drops the rest, and a command to an unreachable runner is refused (409),
never left pending. An open stream outranks all of it. A pause stops new claims and never ends
the loop. **Workers** (stoat#271, `PlanRunners/RunnerWorkers.cs`, pure): every status carries `Workers`, one `RunnerWorker` per agent
process the runner holds (the claim's session, worktree, launch attempt, model, log and `Kind`: `launch` / `fix-ci` / `rebase` / `fix-gate` /
`test-resolution` / `answer` / `continue` / `restart` / `resolve` / `base-fix`, from `RunningAgent.Kind` and `FollowUp.WorkerKind`). A
follow-up's own count is its `FixAttempt` of its cause's budget, never a launch (`a_fix_resume_is_reported_with_its_fix_attempt_never_as_a_new_launch`).
A gone or disconnected runner's view has `[]` like `Running`; null is a runner that predates it. No health on it: that is the probe's. `RunnerCallouts.For` recomputes what the run waits on a person for each poll (go-ahead,
review, give-up, unmergeable, limit), and the ready board's strip shows a connected runner's callouts
(its `review` is left to the statuses). A callout about a node an agent of the runner ran carries `AgentResume`
(stoat#113): the session it was launched with, its worktree and `cd <worktree> && claude --resume
<session>` (the profile's `ResumeArguments`; none for codex/gemini, which take no preset session), on
the runner panel, the card (an icon, since a failed gate's links row is full) and the strip, with a copy
button. In memory, like the give-ups, but rebuilt after a restart from the node's latest claim (its recorded session, when this
runner identity made it, and the node's worktree still on disk; stoat#230). ⚠️ A `go-ahead` or `limit` never carries one, even with an earlier
agent on record (`a_callout_for_a_node_whose_agent_never_ran_never_offers_a_resume`), and a stalled or
awaiting-input agent never does either: it is alive, and a second process on one session is two writers.
**A launched agent's last words are data** (stoat#115, `Runner/AgentFinalMessage`). The claude profile's
`ResultArguments` add `--output-format json`, so the runner keeps standard output back, parses Claude
Code's result (`result`, `total_cost_usd`, `num_turns`, `session_id`, checked against the real CLI) and
writes the final message to the log as text. When the attempt settles, the runner keeps on the plan whatever
the agent ASKED (a paragraph starting `Question for a person:`, the form the prompt gives it), or its closing words when
its node did not go done. ⚠️ **On the plan, not in the runner, since stoat#230** (`Plans/NodeQuestions.cs`): `POST
.../nodes/{id}/agent-question` appends `NodeQuestionRaised` (the words, asked or not, session, worktree, host and resume
command) to the plan stream, so a runner restart or a Stoat redeploy loses nothing, and the runner raises no `question`
callout (memory only when the server predates it). It rides `NodeStatusView.Question` like a claim's (`QuestionSource`
`runner`, `QuestionAsked`), so the card, the strip, the ⚑ queue, notifications, `PlanNeeds` and the lead's `await_questions`
(`QuestionRouting.Open`) read it unchanged; a claim's parked question comes first. An asked one holds the node
(`NodeQuestions.Holds`: not ready, and `ChapterRun.Decide` skips it as `AwaitingAnswer`) until a person answers or dismisses it
(`DELETE .../agent-question`, the chat's Dismiss, or a restart of the node); closing words never hold, and a newer claim retires
them. An answer (`NodeQuestionAnswered`, by a person, or the live lead for one marked `agent`) frees the node and waits on the
plan until the runner for its repository delivers it (`NodeAnswerDelivered`): it resumes the stored session in its worktree
when that is this machine's and the launcher can (`NodeQuestions.Delivery`), else the node's next attempt carries the question
and answer in its prompt (`PromptSection`); for a node gone done, neither: it is closed once as `node-done` (stoat#258,
`AnswerDelivery.None`; a done node takes no claim, and one answer was refused 3,677 times overnight,
`an_answer_for_a_done_node_is_never_redelivered_forever`). `a_question_an_agent_ended_on_is_never_lost_when_its_runner_restarts` and
`a_node_holding_an_unanswered_question_is_never_relaunched` are named for the refused answers. ⚠️ Refused answers: a node that
went done with nothing asked raises nothing
(`an_attempt_whose_node_went_done_with_nothing_asked_raises_no_question`), and a launcher with no JSON
result (codex, gemini) has nothing guessed from its text. People only, no MCP twin.

**Starting a runner from the page** (stoat#245, reversing "Stoat never launches a runner", 2026-10-14). A band with no runner shows
the command and **Start…**: `PlanRunnerStarter` (`PlanRunners/PlanRunnerStarter.cs`; the decision pure in `RunnerStarts.Decide`) runs
`stoat run-plan <plan> <checkout> --watch --url --parallel --launcher --agent-args` on THIS machine through `IRunnerProcessLauncher`
(`DetachedRunnerProcessLauncher`: `/bin/sh` with `setsid`, else `set -m`, under `nohup`, args via `"$@"`, output to
`~/.stoat/runners/{plan}-{owner}-{name}-{time}.log`, `Stoat:RunnerLogsPath`), records the pid in memory (`RunnerStartLog`), and the
runner wire takes over once it registers. Settings: the dialog's word, else `RepositoryRunnerLaunchSet` (a repository fact per host,
`PUT /api/repositories/{owner}/{name}/runner-launch`, people only), else the last registration for the repository on this host
(`PlanRunnerRegistry.LastRegistration`; registrations now carry `Launcher` / `AgentArgs`), else claude / 2. What a Start ran with is
stored. Refused with the reason: no or another repository's checkout, `.stoat-stop` in it (gotcha 28), a live runner on that
plan/host/checkout, a start not yet registered, no permission posture. `GET /api/plans/{slug}/runner-start` previews the exact command,
`POST` starts it, `GET .../runner-start/log` tails the log until `registered` or `exited`. ⚠️ **5526 is unauthenticated and any page in
the browser can post to it**, so the POST and the PUT pass `Security/LocalPersonRequest` first (403): `LocalRequestGuard.IsLocal`, a loopback
`Host` (DNS rebinding), the page's `X-Stoat-Person` header (needs a CORS preflight Stoat never answers: it configures no CORS), and
`Origin`, when sent, equal to the server's own (`RunnerStartTests` / `RunnerStartHttpSpecs`, named for each refusal). Vite's dev proxy
rewrites the page's own origin to the target's. `Stoat:RunnerStarts=false` turns it off, and the projected spec host sets it;
`Stoat.Tests` hands the starter a recording launcher, so no test launches. No MCP twin yet (#244 will call `PlanRunnerStarter.StartAsync`).

**What a plan needs from a person** (stoat#196, `Plans/PlanNeeds.cs`): every action a person owes a plan, grouped, on `PlanStatusView.Needs` and pure over the status, so it cannot disagree with the
cards and a lead agent reads the same answer. `Stalled` is work waiting and nothing running, a banner on the plan page and the ready board: a runner reading a calm `waiting` with nothing it can do hid exactly that on
`critterwatch-1-2`. A consume whose publish shipped carries `NodeStatusView.BumpDue` and says "has shipped: bump this pin" rather than "waiting for", which read as a healthy wait.

**Every card is in one of five classes, and a waiting card names its root blocker** (stoat#233, `Plans/NodeStances.cs`, pure, stamped LAST in
`PlanStatus.ForAll` over every per-plan rewrite): `NodeStatusView.Stance` is `you` / `broken` / `held` / `moving` / `waiting` with `StanceWhy` in a few
words, in that precedence after one exception: an agent on it with a healthy claim reads `moving` even with red CI (`lib/cardMotion.ts`'s "agent still on
it"). ⚠️ `you` is exactly `Needs` non-empty, on a done node too (a diamond on a done pin), so a card cannot disagree with the panel
(`a_cards_stance_never_disagrees_with_the_needs_panel`); review findings are a need (`NodeNeeds.Findings`) for that reason. A stalled or orphaned claim is
`broken`, as are a connected runner's give-up / fix / unmergeable / merge callouts and an `unknown` issue, pr or consume while the GitHub sweep fails.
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

**A node says its repository and what it needs** (stoat#210): `NodeStatusView.Repository` is `RepositoryAttribution.ForPlan`, spelled as its pill (`For` hands back the node's own spelling, and case never splits a repository), and `pills()` counts from it, so a card and a pill cannot disagree. `NodeStatusView.Needs` is `PlanNeeds.Of`: `For`'s own predicates, one node at a time, on borrowed nodes too. ⚠️ Filter on it, never on `PlanNeedsView`, whose `Items` stop at `MaxItems` (`a_node_keeps_its_need_past_the_panels_max_items`), and never on `merge:`, which is the default: the need is an open PR under it (`an_issue_with_no_open_pr_never_owes_a_merge_under_manual_review`). `start-runner` and `start-paused` are a repository's, so never on a node.

**One row per repository** (stoat#198, `PlanRunners/PlanRunnerRows.cs`): a multi-repo plan has a runner per repository, and `PlanStatusView.Runner` can only name one. `PlanStatusView.Runners`
is a row for every repository the plan touches, runner or not (`PlanRunnerRow`: state, ready here, awaiting go-ahead, working on, duplicates), pure over `PlanRunnerStateCache.All`, and `plan_status` carries it. ⚠️ A
node's `Launch` reads the runner in ITS repository (`PlanRunnerStateCache.For(plan, repository)`): reading the plan's one told a Polecat node to start a runner while a Polecat runner was up. The page's restart and resume
find the runner holding the node (`runnerOfNode`). `PlanRunnerRegistry.Register` refuses a second live runner on one plan, host and checkout (409, `run-plan` stops with the reason); a reconnect is the same id, so it is never refused.

**A ready node says why it is not launching** (stoat#176, `PlanRunners/RunnerLaunch.cs`). `PlanStatusView.Runner` is the plan's
runner (`PlanRunnerSummary`: `none`, the reported state, `Paused` who/when, `Parallel`, `SlotsInUse`), read once per load from
`PlanRunnerRegistry.ByPlan()` (connected first, then newest, the page's `runnerFor`), memory only. `NodeStatusView.Launch` is
`RunnerLaunch.For`, pure, stamped LAST in `PlanStatus.ForAll` over a ready node of a kind the runner launches with nobody on it:
`paused` / `no-runner` / `stopping` / `limited` / `held` / `resource` / `waiting-for-slot` / `go-ahead` / `next`. `plan_status`,
`next_ready_nodes` (which adds `runner` per entry), `/api/plans/ready`, the zoom's readiness sentence and the card's ⏸ badge all
read it. The runner reports `PlanRunnerStatus.Paused` (`ResidentState.PausedBy`, set by `ResidentControl` from the command's
by/at; `--paused` is `run-plan --paused` at its start) and registers its `--parallel`; a runner predating it falls back to the
last accepted pause command, then its paused registration (`PlanRunnerRegistry.pausedBy`). The status endpoint pulses the change
signal when a report changes what a launch reads, so the pushed status follows a pause. Found 2026-10-26: a ready gate under a
paused runner read "waiting · no run observed" for thirty minutes. `RunnerLaunchTests` holds the acceptance (paused → ready →
says paused → resume → launched).

**A runner can realize an approved unbound node** (stoat#193): `PlanRecord.RealizeIssues` (`PUT /api/plans/{slug}/realize-issues`, the header's button; a person's, MCP only as the lead's relay, never exported, off by default, since an
issue may be public). A go-ahead then goes on the unbound node (`GoAhead.WhyNot(..., realizable)`), the runner in that repository creates the issue from its title and brief (`ChapterRun.Decide`'s `Realize`, `RunPlanCommand.realizeIssue`) and
binds it with `NodeBound.Realized`, which keeps the go-ahead a plain bind would clear; `RealizeNode` refuses anything else, because it is a bind that skips that check. ⚠️ `RealizedIssues.Marker` in the body is what stops a duplicate
after a crash between create and bind, so it must never change. The title and brief are the plan author's, and an agent can write those, so turning this on lets the plan's words reach GitHub.

**A PR attaches to its node however its body is worded** (stoat#265, design #248 case 1.6): the sweep finds a node's PRs only through
GitHub's closing keywords, so wolverine#5475 ("Part of #n") sat green for two hours where merge-on-green could not see it. `report_node`'s
`pr` (MCP and REST, holder only, after the claim check) and the runner's `POST .../nodes/{id}/linked-pr` (no MCP twin; `PrLinks.ToLink`: every
PR the session journal says it opened in the node's repository, else a final result naming exactly ONE) send `LinkNodePr`, appending
`NodePrLinked` to the plan stream (`PlanRecord.LinkedPrs`, issue nodes only, the node's own repository, cleared by a rebind, never exported).
`GitHubPoller.CollectReferences` observes it like a pr node's and `PlanStatus.withLinkedPrs` adds it to `Prs` / `OpenPrs` (an open one makes an
open issue `pr-open`), so the card, follow-ups and merge-on-green read it like a closing PR. ⚠️ It never closes the node
(`a_linked_pr_never_closes_its_node`): the issue closing does, or `leftOut` holds it as partial.

**A partial is held** (stoat#200, `Claims/NodeClaim.cs` `ScopeReport`): `Fixes #n` closes an issue whatever a PR delivered, and three green PRs in one night closed issues they only partly did.
`report_node`'s `leftOut` (`ClaimScopeReported` on the claim stream, outliving the claim; `[]` clears) makes an issue node `partial` with no live claim, even with its issue closed: not ready, not done, so
its dependents wait and the runner neither relaunches it nor counts a failure (`ChapterRun.Succeeded`). ⚠️ A worker's word can only hold a node back, never finish one. A person accepts
(`POST .../nodes/{id}/accept-partial`, `NodePartialAccepted`, MCP only as the lead's relay, never exported): the node counts as done with the gap still said, and a report newer than the accept holds it
again. A person sends an acceptance back (stoat#229, `DELETE .../accept-partial`, `NodePartialAcceptWithdrawn`, the card's "send back" on
`NodeStatusView.PartialAccepted`): the node reads `partial` again (`a_withdrawn_acceptance_never_leaves_the_node_counting_as_done`). The prompt (`RunPlanCommand.Scope`) stops telling a worker to write `Fixes` regardless, and says a brief adds to an issue rather than shrinking it. The PR body is not parsed.

**Landing** (stoat#261, design #248 case 1.5, `Plans/Landing.cs`, pure): an issue node that reads done (issue closed some other way, or a partial accepted) while
a closing PR is still open carries `NodeStatusView.Landing = { Pr }`. Its own `Status` stays `done` (the card says `done · landing #790`); what its DEPENDENTS read
does not: `Landing.Done` is what `doneKeys` (readiness, `Unmet`), `NodeStances`' blocker walk and holds, `await_dependencies` and the zoom's readiness sentence take as
done, so a landing node is a frontier with a stance (`you` under manual review, else `moving` "landing #790") until the PR merges or a person closes it
(`a_node_with_an_open_pr_never_counts_as_done_for_its_dependents`, `an_accepted_partial_with_its_pr_open_never_releases_its_dependents`; gotcha 24). ⚠️
`MergeOnGreen.Decide` takes an issue in `done` with an open PR (`UpstreamIssues.IsLanding`), so a done node's PR is never nobody's
(`a_done_nodes_open_pr_is_never_nobodys`, gotcha 11), and `UpstreamIssues.ToIntegrate` skips it: asked now, `mergeCommitFor` finds no merge and caches "nothing to
carry" for good. `pills()` and the runner's `Succeeded` still count it done.

**Merge order** (stoat#267, design #248 case 1.5, `Plans/MergeOrder.cs`, pure, stamped in `PlanStatus.ForAll` after the stances): under manual review nothing stops a
person merging out of order on GitHub (weasel#792 merged ahead of weasel#790 and made the TFM move conflict), so Stoat says the order. Every node owing a `merge`
need carries `NodeStatusView.MergeOrder` (`Rank` in its plan, `After`, `Words`): `After` is the nearest upstream nodes, in any plan, with an open PR (`MergeOrder.OpenPr`:
not `Landing.Done`, so a landing node or a not-done one), walking through a not-done node with none and stopping at a done one. The rank is the depth under open PRs
(never graph depth: a merge with nothing open above it can go now), then `PlanRunnerRows.Order`, then `Holds`, then document order. `PlanNeeds` sorts the merge
group by it before `MaxItems` and carries `Words` as `PlanNeedItem.After` (`after #790 (weasel-tfm): this depends on it`; another repository's PR is named
`JasperFx/jasperfx#1157`). The SPA only renders it (`lib/mergeOrder.ts`): the panel's line, the card's detail lead (amber, no new row), the table's needs cell and
the strip (`needsHuman.ts` sorts a plan's reviews by the rank). Refused answers: `a_dependents_merge_is_never_offered_ahead_of_its_upstreams_open_pr`,
`a_merge_naming_no_open_upstream_carries_no_after_line`. The table keeps the board's reading order, which is upstream first by band and column.

**A node a person does** (stoat#199, `Plans/PersonControls.cs` `PersonNode`): `assignee: person` on a launchable node, or `kind: person` with no repository. No runner launches
it, `next_ready_nodes` and `/api/plans/ready` leave it out, `claim_node` refuses it, and it takes no go-ahead; `NodeStatusView.ForPerson` carries the answer. Ready, it is a `person`
item in the needs-a-human strip. ⚠️ Only a person's node can be marked done (`POST|DELETE .../nodes/{id}/done`, `NodeMarkedDone`, MCP only as the lead's relay, never exported):
`only_a_persons_node_can_be_marked_done`, because every other node is done by evidence. An agent's replace can't take `assignee: person` off (`PlanHandler.AgentTakesPersonNode`).

**Which skills a node's work uses** (stoat#185, `Runner/WorkerSkills`): `PlanNode.Skills` (YAML `skills:`, through `BuildNode` / `ToSpec`, MCP `skills`), else the plan's
`skills:`, else a default for the kind (only a slice has one, `critterstack-sdd-code-from-specs`). `PlanStatus` stamps the answer on `NodeStatusView.Skills`, so
`claim_node`, `next_ready_nodes`, `get_node` and the runner read one answer. Every launched prompt names the ones the worker can load
(`RunPlanCommand.skillsFor`: the user's skills, a lean worker's plugin, the repository's `.claude/skills`), one missing is said once, and `stoat setup` lists what plans
here use and this machine lacks (`GET /api/plans/skills`). A plan's `skills:` used to mean only what `--lean` keeps; that is merged in (decided 2026-10-30), and a lean
plugin is now the plan's whole union. ⚠️ **Workers are told, never forced** (decided): Claude Code can force one skill per launch (`claude -p "/skill args"`), by giving up
the prompt to it, or via a subagent's `skills:`, and `--agent` replaces the system prompt. The listing is no substitute either: its budget is about 1% of the context
window, and the least-used skills lose their descriptions first.

**The runner keeps a running agent's claim** (stoat#201, `Runner/ChapterRun.cs` `ClaimRenewals`): `report_node` was the only thing moving a lease, so a worker on a task over 30 minutes lost its claim
mid-work, `ask_person` refused it, another runner could take the node and the agent cap stopped counting it. The runner holds the process, so it renews every 10 minutes while the process lives; a dead agent's claim still lapses.

**Session limits** (stoat#197, `Claims/SessionLimits.cs`): how many sessions may work in a repository or on the machine, across every plan and runner; zero is the hold, so stopping work and tuning it are one
control. In the store (`limit/{scope}`), so a restart keeps it and a later runner obeys it. `PUT /api/plans/limits`, `stoat limit` (answered before any host, like `gate exec`), Hold on the plan header and on each runner row; a person's, MCP only as the lead's relay. A
fresh claim needs room in the plan's cap, its repository's limit and the machine's, enforced like the cap: `slots/machine` (`MachineSlots`) is the stream those claims collide on, and `ClaimNode.Repository` places a gate or slice naming no
repository. `Launch` says `session-limit`, and the runner's `--parallel` becomes a request (`planSlots`). ⚠️ It stops claims, not a hand-run `gate exec`: that is how a person runs their own gate while the rest is held. Automatic
holds for a declared resource are #191's.

**Exclusive nodes** (stoat#221, `Claims/MachineReservation.cs`, pure): `exclusive: machine` on a node the runner launches (YAML, `add_plan_node` / `change_plan_node`, exported) keeps the machine
to itself, for a memory stress test or a benchmark another agent would spoil. It reserves the machine while it holds a live claim, or while it is ready AND its launch is one a runner acts on
(`next`, a slot, a resource, the cap, a session limit), so a paused, runnerless, unapproved or given-up one reserves nothing and can never freeze the box. Reserved, every other claim in every plan is
refused as `Held` and its `Launch` says `exclusive`; the node itself says `draining` and its claim is refused until every other live claim (stalled included, orphaned not) and every running
`gate exec` on this host (hand-run included, gone not) has finished, and a claim by hand drains first too. `PlanStatusView.Reservation` carries it, the runner skips a reserved node with its
sentence (`RunnerNode.Reserved`), and while any exclusive node exists every fresh claim appends to `slots/machine`, so an exclusive claim and a rival cannot both count an empty machine
(`ExclusiveNodeRaceTests`). ⚠️ Running work is never stopped, and `gate exec` is never refused: its start answer carries `reserved`, which it says on stderr.

**CI off on purpose, per repository** (stoat#224, `RepositoryCiModeSet`, `Repositories/RepositoryEvents.cs` `CiOffView`): a person turns a repository's CI off (the runner row's CI column,
`POST|DELETE /api/repositories/{owner}/{name}/ci-off?reason=`; MCP only as the lead's relay, `CiModeTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_ci_off`), so the Actions queue gates only a release. `NodeStatusView.CiOff` (issue and pr
nodes) and `PlanRunnerRow.CiOff` carry it with the repository's commit gate and its `scope` hint (`declare_repository_gate`'s markdown for running only what a change needs). With it off,
`FollowUps.Watch` replaces `WatchItThrough`: the worker proves its change locally, scoped, says what it ran in a PR comment and stops at the open PR; `LocalGateLine` and `OwedGate` step
aside, since a scoped run is not the whole gate. ⚠️ **It removes the wait, never the review** (decided 2026-11-05): a manual-review card is a person's as ever
(`a_manual_review_card_is_never_merged_because_ci_is_off`); only a card a person put on merge-on-green merges without checks (`MergeOnGreen.Decide`), still held by a conflict, a behind
base or requested changes. The card's PR line says `CI off` where it would say nothing.
⚠️ **Except a conflict resolution** (stoat#268, design #248 case 1.4, decision 5; weasel#802's web-editor merge dropped a line only the gate caught): a head observed while
the PR's last stored `Mergeable` was `conflicting` is `ClosingPr.ResolvedAt` / `GitHubObservation.ResolvedAt`, worked out by `KeepingKnownFacts` from the previous observation
and STORED, never memory: it is a transition no single sweep sees, a restart must not forget it, and it moves only with a new head, which is news anyway. It carries through
later pushes. `PullRequestView.ResolvedUntested` is stamped in `PlanStatus` only under CI off, until `LocalGates.PassedOn` (the commit gate's latest run, exit 0, clean, on the
head, ANY command, so a scoped run counts); merge-on-green holds (waits while that gate runs; with no commit gate, a person's) and the PR line says
`resolved at 1a2b3c4, not tested`. CI on changes nothing. `a_conflict_resolution_is_never_merged_on_green_untested_with_ci_off`,
`a_resolution_with_a_passing_scoped_gate_merges_on_green_with_ci_off`.

**Local gates stand in for CI** (stoat#189, `Gates/LocalGates.cs`): a repository gate declared with a `role` (`commit` / `push`), optionally `checkout: primary` and a `timeout`, is run on a node's work
through `stoat gate run <plan>/<node>` (`--step` for one a worker doesn't owe), landing on the node's `gate/{plan}/{node}` stream as an exec run under the gate's name. `NodeStatusView.LocalGates` is pure over that evidence and the open PR's
head. ⚠️ A pass proves a commit, never a node: it is `passed` only on the head it ran on, on a clean tree, under the declared command, else `stale` or `mismatch`, so the worker's word moves nothing. `FollowUps.OwedGate` resumes a worker that left a commit gate unproven.
⚠️ **Only a person lets a gate stand in for CI** (`RepositoryGateStandIn`, `POST|DELETE /api/repositories/{owner}/{name}/gates/{gate}/stand-in`, the Repositories page; MCP only as the lead's relay): `MergeOnGreen.Decide` then reads those gates in place of `Checks`, and
an agent able to set it could merge on a gate that proves nothing. A new command or checkout clears it (`an_agent_changing_a_gates_command_takes_the_stand_in_back`). The gate-exec rules still apply, and Stoat still runs no gate itself: a worker or a person does. #190's landing runs `push` gates.

**The local package train** (stoat#217-#220, `Runner/PackageTrain.cs` pure, `RunPlanCommand.Packages.cs`, `NuGet/LocalPacks.cs`): a publish on a folder feed (`Stoat:Feeds:{name}:Path`)
is packed by the runner in the checkout of its repository (a publish may name `repo:`, else the one registered repository that publishes the package), from the repository's
branch in the plan's `repos:`, as `{release}-local.N` with N one past the feed's highest (`LocalPacks.Next`; a fresh N also keeps a stale `~/.nuget/packages` copy out). How a
repository packs is a repository fact, `RepositoryPackDeclared` (`declare_repository_pack`, in the worker profile; a command with `{version}` and `{feed}`): with one the runner
runs it in a throwaway detached worktree and no agent; with none it launches an agent (`packPrompt`) to work it out, pack, and record it. No person's OK is needed for a recorded
recipe (decided 2026-11-05). `NodeStatusView.Pack` carries the next version, the folder and the recipe. ⚠️ Done is the `.nupkg` on the feed, never the exit code
(`a_pack_command_that_wrote_nothing_never_makes_the_node_done`).
- **Promotion** (#218): a consume whose publish landed (`BumpDue`) is moved by the runner itself (`PinEdits.Apply`, in place, so the diff is one line; a `$(Property)` pin edits the
  property) and committed on its pin branch with `PinCommits.Commit`: in the worktree that has the branch out only when its manifest is clean, otherwise with plumbing (a throwaway
  index, `commit-tree`, a compare-and-swap `update-ref`), so no person's working copy moves. Never the default branch (`PackageTrain.NoBranch`). The feed must be visible to NuGet
  (`NuGetSources.WhyNot`: a `packageSourceMapping` is exhaustive and the nearest wins whole; a `<clear/>` hides the machine's sources), and `stoat setup` registers each folder
  feed machine-wide with a `*` mapping (`Hosting/Setup/NuGetSetup.cs`, by record in `{claude}/stoat/nuget-setup.json`, `GET /api/plans/feeds`), never a committed `nuget.config`.
- **Local pins** (#219): a `-local.N` pin is never pushed, so the runner reads each consume's pin from its checkout's COMMITTED branch (`git show refs/heads/b:path`, never the
  working copy) and reports it (`PlanRunnerStatus.Pins`, `LocalPin`), which `StoatObservationReader` lays over GitHub's for that branch, this host only. A branch only origin has stays GitHub's.
- **The replay** (#220): a local publish `rehearses:` the real publish (same package, another feed, same plan; validated in `PlanParser.validateRehearsals`, exported). The
  rehearsal is done by any local pack of the real release (`classifyRehearsal`: its own baseline means nothing on a folder feed). A real publish that a rehearsal rehearses is a
  person's (`NodeNeeds.Publish`, `NodeStatusView.RehearsedBy`); a rehearsed pin is no person's bump. `ConsumePinView.Replay` is `local` / `due` / `replayed`. Once EVERY rehearsed pin
  in the repository has its real release (decided: per repository), the runner moves them, commits and pushes the branch; ⚠️ never while a manifest on it still pins a local pack
  (`PinEdits.LocalVersionsIn`), and opting in with `rehearses:` is the only go-ahead (decided 2026-11-05).
  Not built: the restore before a pin commit (the runner checks the package is on a feed NuGet can see instead), and a person's view of the recipe on the Repositories page.
- **A real release on the default branch** (#226): the runner never commits there, so every real version due on a pin read from the default
  branch goes into ONE pin-bump PR per repository (`PackageTrainDecision.BumpPr`, `PinBumpPrs.Decide`, pure), on `stoat/bump-pins-{plan}` cut fresh
  from the default branch by plumbing and pushed with a lease; looked at every 2 minutes. An open PR on that branch is updated, never a second
  (`a_later_poll_never_opens_a_second_pin_bump_pr`); a merged or person-closed PR with the same title is left alone. The PR, opened or found, is
  recorded on each consume node it carries (`NodeBumpPrRecorded` on the plan stream, `POST .../nodes/{id}/bump-pr`, runner only, no MCP twin, never
  exported; the same PR appends nothing), the sweep observes it like a pr node's (`GitHubPoller.CollectReferences`), and the node carries it as
  `Prs` (the card's PR line) under its own `merge:` (a consume takes one now; manual review by default, the card's pill once a PR exists). Open, it
  is a `Merge` need under manual review and never a `Bump` (`a_pin_with_its_bump_pr_open_is_never_asked_of_a_person_as_a_bump`); closed unmerged, the
  `Bump` is back. Merge-on-green merges it once for every node riding it, and only when every one of them is merge-on-green
  (`a_merge_on_green_consume_merges_its_bump_pr_only_through_merge_on_green`). `PinBumpPrIntegrationTests` runs it against real git and a stub `gh`
  (`RunPlanCommand.GhExecutable`). `bumped_by: <node>` on a consume (YAML, MCP `bumpedBy`,
  exported) says another node moves the pin, e.g. the release PR: the runner leaves it alone, local pack or real, the card names that node and no
  person is asked to bump it (`a_pin_another_node_bumps_never_gets_a_second_pr`).

**A plan's agent cap** (stoat#181, `Plans/PersonControls.cs` `AgentCap`, `Claims/PlanAgentSlots.cs`): how many agents may hold claims on a plan at
once, across every runner and every agent working by hand. `PUT /api/plans/{slug}/agent-cap` (the plan header's pill) appends `PlanAgentCapSet`; a person's, MCP
only as the lead's relay (an agent could raise it), never exported. A live claim takes a slot, a stalled one and one parked on `ask_person` included; an orphaned one does not.
⚠️ **It is a guarantee, so the count alone is not enough**: a claim is a stream per node, so two agents on two nodes share no stream and both could count room.
A fresh claim on a capped plan also appends to `slots/{plan}`, so the store refuses the second, and `ClaimSender` (every claim goes through it) retries, which
counts again and refuses it. The count stays the plan's live claims, so a slot frees itself. `AgentCapRaceTests` lands a rival between the count and the commit:
a test that only fires claims at once passes with the guard deleted, because in-process handlers rarely overlap. The runner stops asking at the cap
(`RunnerConfig.PlanSlots`) and a refused claim burns no attempt; `NodeStatusView.Launch` says `agent-cap`.

**Node authoring on the plan page** (stoat#109, `components/NodeEditor.vue` over the pure
`lib/nodeAuthoring.ts`): **+ node** and a card's ✎ add, change, remove and rewire a plan's own nodes
through the existing REST twins, with no new backend. ⚠️ A change to a node's own fields is a full replace
(`NodeChanged`), which CLEARS its go-ahead and asserted grant, so `planEdits` sends a rewire as
link/unlink and a new number as bind, and the preview warns before a replace that would clear one.
A node's **brief** (stoat#123, `PlanNode.Brief`, YAML `brief:`, `add_plan_node` / `change_plan_node`, the
editor's textarea) is the author's markdown instructions on any kind, fenced into the runner's prompt under
the statement of the work; it never changes status. `PlanParser.NormalizeBrief` (and `normalizeBrief` in
the SPA, the same rule) stores `\n` endings with no trailing whitespace, so a `|` block's final newline or a
CRLF save is no change; the export writes it as a literal block. A new brief is a `NodeChanged` and clears
the go-ahead, on purpose. "Needed by" links OTHER nodes to this one (the motivating case: a new node four waiting gates must
depend on). Removal unlinks the plan's own dependents first (the handler refuses otherwise, on purpose)
after a confirm naming them. merge-on-green is never edited here, only carried through a replace. The
preview says what the save does to the run and warns before an upstream goes under a running or done
node. ⚠️ Element Plus's `ElSelect` recurses forever when rendered open in jsdom, so the tests stub it
and drive the draft; check the real selects in a browser.

**Notifications** (stoat#116, `PlanRunners/CalloutNotifications.cs`), opt-in: nothing leaves the
box unless `Stoat:Notifications` names a channel (a Mac's desktop notification for `question` is on by default, stoat#141) — `Desktop: true` (osascript / notify-send), `Webhook: <url>` (JSON
with a Slack-readable `text`, or `WebhookFormat: text` for ntfy), `Kinds` (default `question`, `give-up`), `BaseUrl`
for the plan link. `CalloutNotificationService` checks the runner registry every 5s. A runner restamps its callouts
every poll, so a callout is plan/node/kind: it notifies when it appears and again only after it went away and came
back. ⚠️ A disconnected runner's callouts never notify (`a_disconnected_runners_callouts_never_notify`). Since stoat#222: a `Discord:Webhook` channel (an embed per notification, `allowed_mentions` empty, a 429's `retry_after` honoured once, `DiscordNotification`); on macOS
`terminal-notifier` when installed (`TerminalNotifier.Find`, PATH then Homebrew's homes; `-open` the node's page, `-group` the key), since `osascript` posts as Script Editor, and `stoat setup`
says to install it; links go to the node's page (`LinkFor`). Kinds are `NotificationKinds` (default question, give-up, review, person, stalled, limit, main-red, drift; a callout's own name still
selects it), and `review`, `person` and `stalled` are read from `PlanStatus.ForAll` (`NodeStatusView.Needs`, `PlanNeedsView.Stalled`), re-read when the coordination signal moves, so a
notification never disagrees with a card. ⚠️ A runner's own `review` callout is skipped (the statuses say it per PR), and `Batch` caps a pass at `MaxAtOnce` (5) with a summary, since a restart
with forty PRs open must not be forty notifications.

**A person's note** (stoat#119): `POST /api/plans/{slug}/notes` and `/nodes/{id}/notes` (a person's, MCP
only as the lead's relay — `a_note_over_mcp_is_only_ever_a_persons_word_relayed_by_the_live_lead`; an agent's notes ride its claim) append an ASSERTED `PlanNoteAdded` to the plan stream,
kept on `PlanRecord.Notes`, never exported. The latest note on a node rides `NodeStatusView.PersonNote` (the card's ✍,
its tooltip marked as a person's word); every note is an Activity line of source `note`. Nothing derives from it:
`a_note_never_changes_a_nodes_status_or_readiness`. "+ note" sits on the plan's strip and in the node editor.

**A node zoomed in** (stoat#139, `Plans/NodeDetails.cs`, `GitHub/GitHubProse.cs`, `components/NodeDetailDialog.vue`): clicking a
card on the plan page or a ready-board row opens a modal, deep-linked as `/plans/{slug}/nodes/{id}` (route `plan-node`, the
same `PlanView`). `GET /api/plans/{slug}/nodes/{id}` and the `get_node` MCP tool serve one `NodeDetailView`: the card's own
`NodeStatusView` from `PlanStatus.ForAll` (so the zoom never disagrees with the card), a `readiness` sentence, the latest
claim, its questions, notes, gate runs, the plan runner's callouts and resume line (connected runners only), this node's
`PlanTimeline` lines, direct neighbours across plans, and a recall of repository notes and plan/repository memories.
`GET .../github` is separate on purpose so the modal opens fast: `NodeGitHubReader` reads the issue (body, labels, milestone,
last 10 comments) and its closing PRs (description, diff stat, checks with summaries and annotations, and a failing GitHub
Actions job's log tail via `IGitHubQueryClient.GetTextAsync`, a default member) through the sweep's token, cached a minute in
memory, never stored; a failure or no token is `unavailable`, never a throw. The modal renders Markdown only through
`MarkdownView` (no HTML injection), prefers the plans store's pushed card and refetches the detail when it changes. ⚠️ Its
dialog class is `bm-node-zoom`: `bm-node-detail` is already the card's detail line, and a test found the collision.
Not built: the runner's attempt and fix-attempt counts and an agent's transcript tail (runner memory, not reported), and a
PR's conflicting files (GraphQL does not serve them).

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
`PlanRunnerRows.Order`, pure, also the runner rows' order): edges are cards depending across repositories, weighted by count, plus repository facts (declared
dependencies, published/consumed packages); each pair is netted to its stronger direction, since a real release plan runs both ways (a JasperFx card waiting on a
Wolverine verification put ten of `critter-stack-net11`'s twelve repositories in one cycle), then Kahn's algorithm with more repositories downstream first, then
alphabetical, and a cycle that survives is broken at the one most upstream by weight (`a_downstream_verification_never_lifts_wolverine_above_jasperfx`). The band header is that repository's runner (state, "no runner" with its start command,
Start / Pause), CI on/off (one toggle, `row-ci`, since stoat#238), Hold or its session limit, its ready count and "approve all N in {repo}" (`cardApprovals`), and it is sticky on both edges inside its band, which
is now what `--bm-dag-columns-h` clears. Start all, Pause all and the agent cap sit in the sticky views row. `PlanRunnerRows` and the "Ready:" chips are gone. ⚠️ A runner with
callouts, a usage limit or a moved base still stands open above the board (`speakingRunners`), and a server with no runner rows keeps the lone, foldable `PlanRunnerPanel`:
nothing must ever hide a callout, since give-ups, drift and the rest are not in `PlanNeeds`.
**Compact bands** (stoat#238): a band lays out only the columns its own cards use (`BandCard.slot`, `Band.cols`), in the plan's column order, so a card's x is its band's
slot and the board is as wide as its widest band (`boardCols`; `critter-stack-net11` went from about 11,000 px to 4,608). An edge across bands can run right to left, so
`edgeCurve` draws an S. Under a lens, a band with no lit card (highlighted or traced) folds to its header (`collapsedBands`, "▸ N cards, none in this lens"; a person opens one
for the visit), never under All and never one whose runner has callouts; `bringIntoView` opens a folded band first. A person folds or opens any band
under any lens too (stoat#242): a ▼ / ▶ at the start of its line, and Expand all / Collapse all in the sticky views row (`collapsedBands`' `folded`
set; a calling band still never folds), for the visit only, cleared with the lens. Opening a page in a lens (the stalled default or `?lens=`)
lands on its first card once (`landsOnFirstCard`), in reading order (band, then slot, then row), and `bringIntoView` never scrolls the window sideways, only the board.

**Cards at a glance** (stoat#237): a title wraps to two lines (`cardHeight` adds a line past ~30 characters, still arithmetic), the merge policy is an icon (🔎 manual review,
🤖 merge-on-green, `mergePolicyIcon`; it was 👤, the person-step icon, until stoat#238), every needs item carries its node's `Repository` (`PlanNeedItem.Repository`, a chip on
`PlanNeedLine`), and the board's outline shows until the status lands. **The card's body is `components/NodeCardBody.vue`** (stoat#273, #246's
"one card, two pages"): head line, title, claim, detail, gate row and `PrLines`, several roots with no wrapper, drawn from the `NodeStatus` alone
(helpers in `lib/cardProgress.ts`; the live count, launch hold and model warnings come in as props). The board keeps the card element (position,
`data-*`, click) and passes its controls in the `head` and `controls` slots; `cardHeight` stays in `PlanView.vue`. ⚠️ Its scoped styles target the
body's own elements, so a rule for them belongs there; `PlanViewCards.test.ts` pins the board's card whole.

**The Agents page** (stoat#274-#276, pure in `lib/agentBoard.ts`, `views/AgentsView.vue`, `components/AgentCard.vue`, guide `people.md#watching-the-agents-work`):
`agentBoard(roster, runners, plans.statuses, now)` places every session ONCE, in the first group that claims it: a runner's worker (its `workers`, or for
an older runner `running` joined to the plan's live claims), a plan's lead (read off `PlanStatusView.Lead`, so the page loads every valid plan's status),
a session holding claims (an ended one too, as "gone, still holding" while its lease holds: claims on the roster are live ones), a live one holding
nothing, an ended one. Runner rows group by plan, then the plan's `repositoryOrder`; within a group, attention (a `you` / `broken` stance, a stalled or
orphaned claim) first, then `activeAt`. ⚠️ A card IS the plans store's own `NodeStatus` ("a card on the Agents page is the plan store's own node status"),
through `NodeCardBody` with the worker strip in its `controls` slot; the page fetches any claimed or runner plan the store lacks, and shows the
roster's one line until it lands. The strip: the runner's kind / attempt / model / time, `active Ns ago`, `quiet 47m` past ten minutes (not on an idle session holding nothing; a label,
never a health), a running gate step timed from `GateStepView.At` (an exec-only step says "exit code only", never an empty bar). Refused answers: a
resume command only for a session that is gone (stoat#113), `restart` only on a CONNECTED runner's own worker (the plan page's confirm and
`restart-node`), a runner's waiting-on-you nodes as lines opening `NodeDetailDialog` in place, never cards, and no "N ready" on an idle session.
Read-mostly: Pause / Resume, restart, `? answer`, copy a resume command, eject; nothing else. 10s polls of `/api/agents` and `/api/plans/runners`.
`AgentView.vue` draws its claims with the same cards (`cardsOf`).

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

**Controls read as controls** (stoat#236): the plan's toggles say on or off (`aria-pressed`; ⚙ runners create issues, 👥 the agent cap), and the machine is in the
app's top bar, not a plan's header (`components/MachineControls.vue`, pure in `lib/machineControls.ts`): "⟳ N" (the words in its tooltip since stoat#239, like ⏸ and
the limit's ∞, so the bar fits a 1,024px window; below 1280px the tabs and gaps tighten and the connection is a dot), the live claims whose agent is there across
active plans (`workingClaims`, from the roster's claims, polled every 30s; it counted live Claude sessions until stoat#238, this conversation included), the
machine's hold and its session limit as a number, read from any loaded plan's `limits`. A person's step carries `PersonIcon` (👤) on the card, "Ready for you" and the
⚑ menu and queue. A card of a kind the runner launches toggles ⛰ heavy (#191) and 🔒 exclusive (#221) through `POST .../nodes/{id}/machine-use`
(`SetNodeMachineUse` → `NodeMachineUseChanged`, `NodeStatusView.Heavy` / `Exclusive`): its own event because a replace clears the go-ahead, and how much of the
machine a node takes says nothing about whether an agent may start on it (`marking_a_card_heavy_or_exclusive_never_clears_its_go_ahead`). A person's REST, MCP
only as the lead's relay; agents still set both through `change_plan_node`. It writes `uses` in the parser's order, so the export of a toggled card imports back as no change.
The title's ✎ renames a plan (`lib/planRename.ts`, the existing `PATCH /api/plans/{slug}`, `PlanHeaderChanged` with by and at): the TITLE only, since the slug is the key of
the plan's stream, every claim, gate and cross-plan reference; an unchanged title sends nothing.

**A review node** (stoat#125, `Coordination/Reviews/`): kind `review`, launched by `run-plan` with a prompt to review
the integration branch as a whole and change nothing. Its agent (the claim holder) records findings with
`submit_review` (MCP) or `POST .../nodes/{id}/review` on `review/{plan}/{node}`; a resubmission replaces only undecided
findings. A PERSON accepts (`.../findings/{fid}/accept`: the fix node — a test-run gate by default, titled and briefed
by the finding, starting from the review's own dependencies — is added, and the review is linked to depend on it, so
the PR beyond waits), rejects (`.../reject`, with a reason) or signs off a review that found nothing
(`.../review/sign-off`). Status: `waiting` (no submission, launchable) → `findings` (a person decides; not ready) →
`fixing` (accepted fix nodes not done) → `done`. ⚠️ No MCP tool but the lead's relay (`decide_review`) decides a finding
(`a_reviewers_finding_never_becomes_plan_work_without_a_person_accepting_it`) and an empty review is not done until signed
off (`a_review_never_decides_its_own_completion`). The card's findings button opens `ReviewFindings.vue`.
**A red gate's findings** (stoat#270, #248 case 2.3-2.4, decisions 6 and 7) ride the same stream and tools: `submit_review` takes a
test-run gate's holder too (`refusalFor`; sign-off is refused, a gate's runs decide it). A gate finding needs a `cause`
(`FindingCauses`: product, test, environment, tooling, flaky, lane-clash; product names its `repository`), and may carry `fixKind`
and `evidence` (`FindingEvidence`: failing tests, step, framework, re-run). With an open finding a gate not done or running reads
`findings` (a need; not ready; `ChapterRun.Succeeded` counts the attempt, and a gate waiting on its own accepted findings' fixes, `ChapterRun.WaitsOnItsFixes`; never one merely past an unmet upstream, `a_red_gate_launched_past_its_dependencies_never_counts_as_a_success`). Accepting (`ProposedFix` → `gateFix`) adds an unbound `issue` in
the suggested repository (else the gate's), depending on nothing, its brief carrying the evidence (`GateFixBrief`), or a `person` node; the
gate is linked to depend on it, so the dependency check holds it ("waiting on its fixes"). When its done dependencies grow the runner resets
its attempts and give-up (`AttemptResets`, any node). The gate prompt (`GateDiagnosis`) says to stop re-running the whole gate, re-run
failing classes alone with no tag, compare frameworks, read `failing_tests` / `failing_spec` / `flaky_ledger` (now worker tools), and
submit one finding per cause; with no integration branch it changes NO code, with one it may fix what is plainly its own scope. Refused
answers: `a_gate_finding_never_becomes_plan_work_without_a_person_accepting_it`, `a_red_gate_with_findings_is_never_relaunched_until_its_fixes_are_done`,
`a_gate_whose_fixes_landed_is_never_left_given_up`, `a_gate_worker_without_an_integration_branch_is_never_told_to_fix_on_its_branch`.

**Shared resources** (stoat#101, v1 runner-only). A plan declares `resources: { postgres: { capacity: 1 } }`
(YAML, `declare_plan_resources`, `PUT /api/plans/{slug}/resources`; `PlanResourcesDeclared` replaces the map) and a node
`uses: [postgres]`, validated against it in the parser and in every planning command (a resource still used cannot go).
`ChapterRun.Decide` leases a node's resources all or nothing before spawning it, counting what running and verifying
nodes hold (`a_node_takes_all_its_resources_or_none`); a held-back ready node is reported on the runner's status and
reaches `NodeStatusView.WaitingOn` (memory only), so the card says "waiting on postgres" instead of "ready" while the
derived status stays as it is. ⚠️ An agent working over MCP takes no lease: only `run-plan` honours a plan's own capacity.
`--parallel` stays the cap for the machine.

**Machine resources** (stoat#191, `Claims/MachineResources.cs`, pure): `scope: machine` on a declared resource (`docker-fleet: { capacity: 1, scope:
machine }`, `PlanResourcesDeclared.Machine`, `declare_plan_resources`' `machine`, exported) makes it the whole machine's, and `heavy` is built in: a node with
`uses: [heavy]` needs no declaration and runs one at a time across every plan, runner and repository, while light work carries on (nov-5: the Polecat and
Wolverine local gates overloaded the box; `exclusive` would have stopped everything). Enforced by the SERVER, not the runner: a node HOLDS while it has a live
claim (orphaned not) or a `gate exec` of it is still running on this host, released claim or not (stoat#204,
`a_released_claim_never_releases_a_resource_its_running_gate_still_holds`). A claim is refused as `Held` ("waiting on heavy, held by polecat/pc-gate for 41
minutes"), a ready node's `Launch` says `machine-resource` and the runner skips it (`RunnerNode.Reserved`), and `PlanStatusView.MachineResources` lists holders.
Two plans declaring different capacities share the smaller. ⚠️ A `gate exec` start asks to wait (`GateRunStartRequest.Wait`): while another node holds the
resource it records nothing, says who holds it every 5 minutes, and asks again every 15s; `--no-wait` (and an older exec) records at once, since gate exec never
fails the command. Every claim and start on a machine resource appends to `slots/machine`, the #197/#221 race guard
(`MachineResourceRaceTests.two_heavy_gates_never_run_at_once_across_plans_and_repositories`).

**The base drifting** (stoat#118, `IntegrationBranch.Drift`). Every five minutes a resident runner with an
integration branch fetches the base (`--base`, else the remote default) and runs `rev-list --count` and
`git merge-tree --write-tree --name-only` — no worktree touched, nothing merged. Conflicts are a `drift` callout
naming the files and the base's commits that touch them (their subjects carry the PR); behind but clean is a line
on the runner panel only (`behindLine`), because catching up is a decision. No integration branch, no check.

**A verification gate re-arms** (stoat#124). `reverify: on-branch-change` on a test-run gate (YAML, MCP, the
editor's checkbox) makes a done gate `stale`, and so ready again while its dependents wait, once the integration
branch's TREE is not the tree at its `ProvenAt`. The resident runner decides it (`GateStaleness.For`, it owns the
branch) and reports it on its status (`PlanRunnerStatus.Stale`); `StoatObservationReader` reads it from connected
runners only, memory only. ⚠️ Comparing trees is what keeps a gate's own landing from re-arming it
(`a_gate_never_re_arms_on_a_branch_move_that_came_from_its_own_landing`): with nothing else landed the rebase is a
no-op and the branch fast-forwards to the commit it passed on. A gate without `reverify` never changes. The card's
**⟲ re-verify** on a done gate (a person's, MCP only as the lead's relay, `POST .../nodes/{id}/reverify`, `GateReverifyRequested` on the plan
stream, never exported) makes a pass from before the request stop counting; on a gate with steps every step reads `pending` until
a run that STARTED after the request decides it (stoat#257, `GateEvidence.Since`; the gate reads `stale` meanwhile and keeps its
old `ProvenAt`/`Proof`, the zoom and Activity keep the older runs), and `GateSteps` names the unproven steps in the prompt
(`a_reverified_gates_steps_never_read_passed_from_before_the_request`, `a_reverified_gate_worker_is_told_which_steps_are_unproven`). On a re-arm the runner resets the
node's attempts once and removes its worktree when it is clean and landed, so the next attempt is cut from the
branch as it is now. **With no integration branch** (stoat#228) the branch is the one the gate's repository releases
from: its `repos:` branch in the plan, else `--base`, else the remote default branch, fetched every five minutes. Stale
also needs that branch to have commits the proof lacks (`rev-list --count`), so a gate never re-arms on its own unmerged
fix (`a_gate_never_re_arms_on_its_own_unmerged_commit_while_its_release_branch_stands_still`).

**A gate says what it proved** (stoat#228, `GateProofView` on `NodeStatusView.Proof`): the commit its runs passed on and
whether the tree was dirty, from the evidence (a dirty pass keeps it, though it has no `ProvenAt`), and how far its release
branch has moved past it, measured by the runner that has the commit (`GateProofs.For`, `PlanRunnerStatus.Proofs`,
connected runners only, memory only). The card leads with `proven at 96b9202 · dirty · 22 behind main`, amber when dirty
or behind, and the detail says the branch moved. Found on `jfx-gate` (nov-5-releases), whose ✓ hid four PRs it never ran:
`a_gate_whose_proof_is_behind_its_release_branch_never_shows_a_bare_check`.
⚠️ **Since stoat#256 a dirty or behind proof is `stale`, not done** (`PlanStatus.rearmed`, `NodeStatusView.StalePass` `dirty` / `behind`;
its passed steps read `stale` so a relaunched worker reruns them): ready again, its dependents wait
(`a_gate_pass_on_a_dirty_tree_never_reads_done`, `a_gate_pass_behind_its_release_branch_never_unblocks_its_dependents`). Behind counts only
while a direct dependent is not done (`PlanStatus.settledGates`, derived ahead of the walk; a gate with no dependents is settled), or every
merge to main would re-run every finished gate for good (`a_behind_pass_nothing_waits_on_never_re_arms_its_gate`); dirty always counts. A
person accepts the pass as it stands (`POST|DELETE .../nodes/{id}/accept-stale`, `GateStalePassAccepted` / `...AcceptWithdrawn` on the plan
stream, `NodeStatusView.StalePassAccepted`, never exported; the lead relays it as `accept_stale_gate_pass`); it counts for a pass whose
`ObservedAt` is not after it, so a newer run replaces it (`a_person_accepted_stale_pass_reads_done_until_a_newer_run`). The runner re-arms a stale gate (fresh attempts) once per PASS
(`GateStaleness.RearmKey`: commit and the pass's `ObservedAt`; `ProvenAt` alone is null for every dirty pass, so only the first was ever re-armed). `StalePasses.ForAsync`
refuses one with nothing stale. A Bobcat-decided step or exact-tag run now carries the commit (and `ProvenAt`) of the GREEN exec run that
launched it, like #182's units (net11 gotcha 26: `a_run_backed_pass_still_carries_the_commit_its_exec_run_recorded`); none launched, no commit.

**`stoat gate run <plan>/<node> [--parallel N] [--step id]...`** (stoat#155, `GateRunCommand`, answered in `Program.cs` before
any host like `gate exec`). Reads the gate's declared steps from the plan's export (`PlanParser.Parse`, so every step field is what an
import reads) and runs each through `GateExec.RunAsync` itself, at most N at once (default 1), starting in declaration order; every
selected step runs, the exit code is the worst, a summary line per step closes it, and parallel output is `[step]`-prefixed a whole
line at a time. Steps run from the checkout ROOT (`GitRemotes.FindRoot`), and a gate naming a `repo:` other than this checkout's remote
is refused with `ChapterRun.NotThisCheckout`, the run-plan skip's own words. ⚠️ Parallel steps race on the ONE `gate/{plan}/{node}`
stream: `GateEndpoints` wraps every gate append in `GateAppendRetry` (a whole new handler invocation per attempt, bounded, jittered;
409 only when every attempt lost), and `GateAppendRetryTests` forces a real store conflict by landing another step's start from inside
the handler's `IPlanReader.LoadAsync`, between its fetch and its append.

**Gate steps and live progress** (stoat#99). A gate's `steps:` (`GateStep(Id, Title?, Run?, Cwd?, Env?, Timeout?)` on
`PlanNode`, through `BuildNode` / `ToSpec`, so `PlanExportTests` covers them) make exec evidence count
per step: done only when EVERY declared step has a passing `--step` run, and an undeclared step
stands in for none (`GateStepsTests`). `NodeStatusView.Steps` carries each step's state, and
`gatePrompt` gives each step's command already wrapped in `stoat gate exec --step`. A step's `cwd` / `env` /
`timeout` (stoat#154) ride that line as `--cwd` / `--env NAME=VALUE` / `--timeout` (`GateExec.Flags` writes exactly what
`GateExec.Parse` reads; `Durations` is the one duration grammar, `20m` or `00:20:00`, exported canonical). `GateExec`
applies them: the step's env first, then Stoat's own `BOBCAT_RUN_TAG` over it. A step's OWN tag (`--env BOBCAT_RUN_TAG=…`, or a
leading `BOBCAT_RUN_TAG=… cmd` assignment, which `GateExec.LeadingAssignments` peels off the shell's way) is replaced, said in one
line, and the step still runs (stoat#155: it used to exit 2, which broke a Nuke target that sets its own); the recorded command keeps
the assignment, so it still matches `run:`. The plan parser still refuses `BOBCAT_RUN_TAG` in a step's `env:` at authoring; past the timeout the process tree is killed, the exit
code is 124 and the finish carries `TimeoutSeconds`, so `GateRun.Timeout` / `DescribeExit` say `timed out (limit 20m)`
rather than a bare exit code. `GateStep` has value equality over `Env` on purpose: a record's reference equality on the
map would make every save a `NodeChanged` and every export a diff. A gate may also name its `repo:` (stoat#154): the
checkout its steps run in, which `ChapterRun.Decide` honours exactly like an issue's (skipped as `not this checkout`
from any other repository's run-plan; a gate naming none runs anywhere). The SPA's `nodeAuthoring.ts` carries the three
step fields and the gate's repo through a replace without inputs for them yet; `change_plan_node` replaces wholesale,
so dropping them there would have silently changed the gate. ⚠️ **The command is compared**
(stoat#122, `GateCommands`): a pass whose recorded command is not the step's `run:` word for word (shell
tokenized) is a `mismatch`, which never passes the step (`a_step_passed_under_another_command_than_declared_never_counts_silently`);
a person accepts it by editing the step to what ran, or the declared command is run. And a `dotnet test` step is
**checked when written** (`StepChecks`): project exists, is a test project, targets the `-f` framework, read from
the csproj and the `Directory.Build.props` above it in the checkout the author names (`checkout` on the MCP tools,
`Checkout` on the REST body, `?checkout=` on import) or, failing that, this plan's runner's on this machine.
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
diagnoses it into findings a person accepts as fix work (stoat#270, beside the review node above), rather than the runner retrying it to give-up.
A fresh claim on a gate with declared steps starts with them as its checklist (`ClaimStepsDeclared`, each step's
run tag `{plan}/{node}/{step}`), so the agent view shows it before the agent says a word; a renewal never re-seeds.

⚠️ **"Merge when ready" is checked, not assumed** (stoat#87). A slice gate cannot see WHICH tree
ran green (Bobcat stamps no commit), and a reverted probe and an untagged run in another checkout
have both turned a gate done with nothing on the branch. So `SliceBranch.Judge` decides before the
runner says "merge": not while the agent is still running, nothing to merge with no worktree of this
run, not with uncommitted changes, not with no commits beyond the base its worktree was cut from (`WorktreeStart.For`,
never the checkout's `HEAD` since stoat#255). ⚠️ A test-run gate with nothing new is `Verified` whether or not its
evidence names a commit (stoat#258, `BranchFacts.Gate`, `a_passing_gate_with_nothing_to_land_never_raises_an_unmergeable_callout`):
its job may be to change nothing, and whether the pass is of the current tree is its status's to say. For a slice the one
exception is evidence that names the tree (stoat#111): `stoat
gate exec` records the commit, so `GateVerdict.ProvenAt` / `NodeStatusView.ProvenAt` is the one clean
commit every deciding run passed on, and a node with nothing new whose branch tip IS that commit is
`Verified` — a verification gate that rightly changed nothing, done with nothing to land (a dirty pass has no
`ProvenAt`, though `NodeStatusView.Proof` still says its commit, stoat#228). A Bobcat run
stamps no commit, so a step it decided proves none unless the green exec run that launched it recorded one (stoat#256), and the #87 refusal stands for it. Committed work
is necessary and NOT sufficient — the branch can carry an earlier attempt's red commit — so
`--verify-command` re-runs the slice's specs on the committed tree under the node's tag (`{specs}`
expands to its identities), and that run is the gate's newest evidence. Slices done when the run
starts are left alone. **Scope** (stoat#88): `--node` / `--skip` (`RunnerConfig.Only` / `Skip`), and
`--ignore-dependencies` only together with `--node`; a mistyped id is refused
(`ChapterRun.ScopeErrors`). `--agent-args` is shell-tokenized by `AgentArguments` (stoat#89) — it was
`Split(' ')`, so a quoted `--allowedTools` value reached the agent with its quotes.

**Issue nodes, the go-ahead, limits and launchers** (stoat#68, #69). The runner launches slices
and **issue** nodes. An issue agent ends at a PR saying `Fixes #n`, and the node is done only when
GitHub observes the issue closed. Who merges is the node's `merge:` policy, per node: `manual-review`
(the default; the status now SAYS so rather than null, or "needs a human" missed default-policy
reviews) or `merge-on-green`, where the runner merges the PR itself once Stoat observes its CI green
(`MergeOnGreen.Decide`, pure; `gh pr merge` with the repo's allowed method). Decided from the observed
verdict, NOT GitHub's native auto-merge, so it means the same with or without required checks; no CI,
failing CI, two open PRs or a refusal hold it as a `merge` callout. A person flips it from the card's
pill (`NodeMergePolicyChanged`, `POST .../nodes/{id}/merge`), which keeps the go-ahead where a
`NodeChanged` would clear it. ⚠️ **Only a person turns it on**: the pill's MCP twin is the lead's relay alone,
and `add_plan_node` / `change_plan_node` / `import_plan` send `FromAgent`, which
`PlanHandler.AgentAutoMerge` refuses for any node MOVING to merge-on-green (an agent passing back a
person's setting while editing is fine, and back to manual review always is).
`PlanToolsTests.an_agent_that_is_not_the_plans_live_lead_can_never_turn_on_merge_on_green` is named for it. ⚠️ **Never GitHub's native
auto-merge** (`gh pr merge` without `--auto`): JasperFx/bobcat has `allow_auto_merge: false`. Since stoat#132
`MergeOnGreen.Decide` holds BEFORE merging on a conflict / `dirty` / `behind` (`MergeStep.Blocked`, a rebase for the
agent) and on a required or changes-requested review, and a merge is tried once per PR HEAD (`MergeStep.HeadSha`), so
an agent's rebase re-arms it with no restart; only a refusal `RefusalClearsOnPush` does not cover (a review, a rule)
holds until a restart. ⚠️ It also holds while any of the node's dependencies is not done (stoat#227, `NodeStatusView.Unmet`, same
plan or borrowed), so an edge added under an open PR holds it:
`a_merge_on_green_pr_is_never_merged_while_one_of_its_nodes_dependencies_is_not_done`. The second
checkpoint is the **go-ahead**: the loop claims no issue a person has not approved
(`NodeApprovedForAgents` on the plan stream, `POST /api/plans/{slug}/nodes/{id}/approve`, the plan
page's button). It is kept beside the nodes in `PlanRecord.Approvals`, never in the YAML, and is
cleared by a change to or rebinding of the node. ⚠️ Over MCP only the lead relays it: an
agent able to approve its own work is no checkpoint. A band's **approve all** (stoat#127 per column, per repository band since #235,
`POST /api/plans/{slug}/approve` `{nodes, by}`, `ApproveNodesForAgents`; `DELETE ...?node=` withdraws) records one
`NodeApprovedForAgents` per node with the same by/at, skipping (and naming) a card that went done, unbound or
approved since the confirm. ⚠️ **The go-ahead is read in ONE place**, `Plans/PersonControls.cs` (`GoAhead.Of`,
`GoAhead.WhyNot`), stamped by `PlanStatus.ForAll` as `ApprovedForAgents` and `Approvable`: plan_status,
next_ready_nodes, `/api/plans/ready`, the runner and the page's band header all read those fields
(`plan_status_and_next_ready_nodes_agree_on_every_go_ahead_and_expedite`; seen disagreeing 2026-10-16). **Expedite**
(stoat#131, `NodeExpedited` / `NodeExpediteWithdrawn`, `POST|DELETE .../nodes/{id}/expedite`, the card's ⇡) is the
same kind of person-only control: `PlanRecord.Expedited`, never exported, MCP only as the lead's relay
(`PersonControlsTests.a_worker_can_never_approve_or_expedite_its_own_node`), kept through a `NodeChanged` (its turn, not its content) but cleared by
a rebind or removal, and DERIVED away once the node is done (`Expedite.Of`; nothing appends when an issue closes).
`ChapterRun.Decide` sorts expedited first, then `unblocks`, then plan order, and logs `⇡ '<id>' is expedited by
<person> — launching next`; it never skips the go-ahead, a resource or a dependency. `--expedite-slot`
(`RunnerConfig.ExpediteSlot`, off) lets one expedited node take a slot past `--parallel`, never a second.
**Cloud agents** (stoat#140, `Plans/PersonControls.cs` `CloudAgent.Of`): a node is kept for a cloud agent by a person's ☁
(`NodeMarkedForCloud` / `NodeCloudMarkWithdrawn`, `POST|DELETE .../nodes/{id}/cloud`, `PlanRecord.CloudMarks`, never exported,
MCP only as the lead's relay, kept like an expedite) or the plan's own `agent: cloud` (`PlanNode.Agent`, through `BuildNode` / `ToSpec`, MCP
`placement`); `NodeStatusView.Cloud` says which. The runner never takes a local slot for one (`ChapterRun.MarkedForCloud`, a
`cloud` callout); `--cloud-launcher` names a `"cloud": true` launcher profile that `RunPlanCommand.launchCloud` runs after
claiming the node `where: cloud` with the longest lease, recording the URL it prints as the claim's `Link`
(`NodeClaimed.Where` / `Link`, `ClaimRenewed.Link`, `NodeStatusView.ClaimWhere` / `ClaimLink`). Issue nodes only, in any
repository; the cloud agent renews its own lease (`CloudPrompt`) and its attempt is judged when the claim goes. An issue is launchable only from a checkout
of its own repository (`RunnerConfig.ProjectRepository`). An exited attempt is judged after
`--settle-seconds`, since its PR or run is not observable at once. **An issue agent's job is not over at "PR
open"** (stoat#129, #132, `Runner/PullRequestFollowUp.cs`): its prompt says to watch CI, fix red, rebase on a
conflict (both sides' intent kept, generated files regenerated, never hand-merged) and otherwise ask a person
(`FollowUps.WatchItThrough`, pinned by `RunPlanPromptTests`). The runner backs it: `FollowUps.Decide` (pure) resumes
the SAME session (`LauncherProfiles.Render(..., resume: true)` → `claude -p … --resume <session>`) in its worktree,
re-claiming the node with that session, for a PR an agent of THIS run opened that conflicts (first) or is red; a landing node's
(stoat#261, done with its PR open) too (`FollowUps.Follows`). **Two budgets by cause** (stoat#262, `FollowUps.CauseOf`, pure): a conflict or
`behind` on the head the runner last saw mergeable (`_lastMergeable`, memory) with PRs merged to its base since (`FollowUps.MergedSince`)
is `base-moved` and spends `--max-rebases` (default 5), one per PR head AND base tip (the newest merge's commit, `FixKeys`); anything else
is `own`, `--max-fix-attempts` (default 2), once per head. A head never seen mergeable (a restart) is `own`: the smaller budget, never a
loop. Each resume appends `FixAttemptReported` to the node's CLAIM stream (`POST …/nodes/{id}/fix-attempt`, runner only, no MCP twin;
`DELETE` with `key` gives one back on a usage limit or a person's question, without clears it on a restart of the node), folded into
`NodeClaim.FixAttempts` across claims, read as `NodeStatusView.FixBudget` (the PR line's `rebase 1/5` / `fix 2/2`, `lib/prLine.ts`
`budgetParts`). A restarted runner takes the budgets and `LaunchedHere` back once per node (`FollowUps.Rebuild`: the node's latest claim is
this `--agent`'s, in this checkout's repository; `NodeStatusView.LastClaimAt` dates it), so restarting never buys more attempts
(`a_runner_restart_never_resets_a_nodes_fix_budget`, `a_runner_restart_never_forgets_a_pr_its_agent_opened`). Then, or when the
agent pushed nothing or the launcher cannot resume, a `fix` callout for a person. ⚠️ It never fixes, resolves, merges or edits a test itself.
**A reply on a `fix` callout is one more attempt** (stoat#263, decision 12): the chat takes it like a question (`NodeConversation.AnswerableCallout`,
`WaitingQuestion.Callout`, `lib/personAlerts.ts` `answerable`), sent as `answer-question`; the runner keeps it as `FixGrant` (memory) and
`FollowUps.Decide` lifts the spent budget (or a spent head) by one for it, `Max` = used + 1, the reply as the prompt's `<brief>`,
`FixAttemptReported.By` the person (a lead's relay names both). `WhyNotGrant` is the ack. Refused answer: `an_agent_can_never_grant_itself_another_fix_attempt`.
**A resolve worker** (stoat#266, decisions 2, 3): an agent that cannot be resumed (launcher, worktree gone) gets, for a REBASE only and only when the PR's head
(`gh pr view --json headRefName,isCrossRepository`, once per PR) is the runner's own `stoat/{plan}/{node}` (`FollowUpState.OnOwnBranch`), a fresh
claimed worker in the node's worktree on that branch, only ever fast-forwarded (`RunPlanCommand.FollowUps.cs`), with `FollowUps.Prompt`'s rebase brief and
"push only to that branch"; it spends the budget `CauseOf` picks (`the_runner_never_pushes_to_a_branch_it_did_not_name`).
**With CI off, an untested resolution** (`ResolvedUntested`, stoat#268) is `FollowUpKind.TestResolution`: its agent is resumed to run the commit gate on
that head and nothing else, under `own`; a running gate is in hand, no commit gate or no resume is the callout.
**Red main, stalls, merge races** (stoat#143): the sweep's query reads the default branch's CI (`defaultBranch:
defaultBranchRef`, `GitHubGraph.ParseDefaultBranch` → `CheckCountsCache.RecordBase`, memory, keeping the commit it went
red at) and each failing check run's annotations (by their own query since stoat#169; `PullRequestLive.FailingTests`, never warnings or "Process completed").
`PullRequestView.BaseRed` / `RedOnBase` (every failing check also fails on the red default branch): `FollowUps.Decide`
resumes nothing for it (`FollowUpDecision.BaseRed`, one `main-red` callout per base in `RunnerCallouts.For`) and, once
green, rebases a held PR (`FollowUpState.HeldForBase`). An alive agent with no push on the same head for
`--fix-stall-minutes` (default 20) is restarted once (`FollowUp.Restart`, no new attempt spent), then a person's.
`MergeRace.Decide`: merge-on-green merges only a head with `behind_by: 0` against its base (`gh api compare`), joins a
merge queue where the base has one, and otherwise hands the PR back to rebase (`FollowUpState.BehindBy`).
**Every worktree starts fresh** (stoat#255, `Runner/WorktreeStart.cs`): an issue from `IntegrationBranch.FreshBase` (fetched
`origin/<default>` or `--base`); any other kind from the integration branch, else the repository's `repos:` branch
(`IntegrationBranch.Freshest`: origin's copy unless the local one has commits origin lacks, the runner's pin commits), else
`FreshBase`; a pack likewise. ⚠️ Never the checkout's HEAD or a local branch nobody pulls
(`a_gate_worktree_is_never_cut_from_the_runner_checkouts_head`: `jfx-gate` ran 104 commits behind main). A re-claimed node's
worktree is fast-forwarded to it first when it has no commits or changes of its own (`WorktreeStart.Refresh`,
`a_reclaimed_worktree_with_no_commits_of_its_own_never_runs_on_a_stale_base`), and left and said otherwise
(`a_reclaimed_worktree_with_its_own_commits_is_never_reset`). The launch line names the base and its commit.
**The node whose merge turned main red** (stoat#259, design #248 3.1-3.2, `GitHub/BaseBreaks.cs`, pure): the sweep's `PrFacts`
reads `mergeCommit { oid }`, a scalar (dry run on JasperFx/bobcat: 16 points for 60 references with it and without;
`the_sweep_query_cost_never_moves_for_the_merge_commit` estimates by GitHub's rule). `ClosingPr` / `GitHubObservation.MergeCommit`
is kept for a MERGED PR only (an open one's is GitHub's test merge, which moves) and survives a read that leaves it out
(`KeepingKnownFacts`). `BaseBreaks.Of` / `For`: the node whose merged PR's merge commit is EXACTLY `BaseRedView.Since` (squash or
merge commit) gets `NodeStatusView.BrokeBase` (the card's amber lead `merged #819 · main red since 7c438f1 (NETSDK1045, build)`,
`lib/brokeBase.ts`) and the need `fix-base` (stance `you`) until the branch is green or any plan node's brief carries
`BaseBreaks.Marker` (`stoat-base-red:{repo}@{sha}`; never change it, #260's proposal writes it). ⚠️ Only a red the sweep saw
TURN (`BaseRedView.Turned`, green on its previous read): after a restart `Since` is only the latest commit
(`a_red_main_the_sweep_never_saw_turn_is_never_attributed_to_its_latest_merge`). Not covered: two merges between two sweeps
blame the later one, as the runner's "main is red since" line always has.
**The base fix as a node** (stoat#260, design #248 3.3-3.6, decisions 8-11, `Plans/BaseFixes.cs`, pure): the runner whose checkout is the
red repository (`BaseFixes.ToPropose`, once per `repo@commit`) posts `POST .../nodes/{broken}/base-fix` (`fromRunner`, by `runner:{agent}`);
the endpoint builds the node from the status (`BaseFixes.Propose`): `{node}-fix-{branch}` (unique), unbound issue, manual review, brief with
the failing checks and tests, the merge and PR, "fix it on {branch} in a new PR; do not revert unless a person says", the `workflow`-scope note
and `BaseBreaks.Marker` last. `ProposeBaseFix` (`BaseFixHandler`) appends `NodeAdded` + `BaseFixProposed` + a `DependencyAdded` for each node of
the plan in that repository whose OPEN PR is `RedOnBase` (`BaseFixes.Held`; nothing unstarted), appending nothing when any active plan's brief
has the marker (`the_runner_never_proposes_a_second_fix_for_the_same_red_commit`); `FromAgent` refuses merge-on-green. A red-on-base PR with
an unmet dependency is `waiting` (its `BlockedBy` names the fix), not `broken` (`NodeStances`). With no connected runner in the repository the
`fix-base` need carries "add the fix node" (`lib/brokeBase.ts` `offersBaseFix`; needs panel, card, zoom, `⌥↵` `base-fix` with no key), as a
person; the lead relays it (`propose_base_fix`). It launches like any unbound issue: a go-ahead, and `RealizeIssues` to file it
(`a_proposed_base_fix_is_never_launched_without_a_persons_go_ahead`). Its first launch resumes the breaking node's last claim session (`BaseFixes.ResumeOf`, decision 10, once) when
that claim was this runner identity's, the launcher resumes, nothing runs it, and the session's transcript is under its OWN worktree's
`~/.claude/projects/{encoded cwd}` (Claude Code finds a session by the directory it ran in). It resumes THERE, after moving that clean
worktree to `stoat/{plan}/{fix}-resumed` cut from the fresh base (`prepareResume`, before anything is claimed); any miss is a fresh worker
with no attempt spent (`a_resume_that_could_not_find_its_session_is_never_launched_so_never_counts_as_a_failed_attempt`). `PlanRecord.BaseFixes` / `NodeStatusView.BaseFix`: `Touched` once anyone
but its proposer changes, binds, approves, expedites, marks, links or notes it; `Resolved` when the sweep sees the branch green (or turned red
again at another commit). The runner withdraws ONLY its own (`BaseFixes.ToWithdraw`: resolved, untouched, unbound, unapproved, never claimed)
with `DELETE .../base-fix`, which re-checks all of it, unlinks, removes and leaves a plan note
(`the_runner_never_withdraws_a_base_fix_a_person_touched`). Stoat never reverts a merge.
**Usage limits** (stoat#144, `Runner/UsageLimits.cs`, pure): a limit in an agent's final result or its last output (`watch`,
both streams) is never a question or a failure. The node goes into `_limited` with `UsageLimits.ResumeAt` (the reset it read,
else 30 min, plus 2), its attempt (or fix attempt and resumed head) given back; while one has not reset the run reports
`limited`, launches and fix-resumes nothing (`RunnerCallouts.UsageLimit`: ONE `usage-limit` callout, information in the SPA,
never counted); at the reset `continueAgent` resumes each in its own session with `UsageLimits.ContinuePrompt`. An agent alive
on a limit message for 2 minutes is killed (`_hungOnLimit`) and treated the same. ⚠️ Recognised only in the forms the tools
print (`ordinary_words_about_limits_are_never_a_usage_limit`). The agent
sessions are runner memory, so a PR from before a runner restart is shown red on its card and never resumed.
**Every launched agent gets the Stoat MCP server** (`--mcp-config` from the profile's `McpArguments`, inline JSON naming
`{--url}/api/mcp?profile=worker` since stoat#178, `LauncherProfiles.StoatMcpConfig`) and its prompt names the claim's identity for `ask_person`
(`RunPlanCommand.PersonChannel`); before #129 a launched agent had NO Stoat tools. A profile with no `McpArguments` is
told the REST twin and the final-message form instead. `LoopStop` adds
`--max-total-usd` (budgets LAUNCHED with `--budget-usd`, else the agents' REPORTED cost since stoat#178), `--max-minutes` and
`--max-consecutive-failures`, and `--watch` keeps the loop resident. **Launchers** are
`LauncherProfiles`: claude (verified, with a preset `--session-id` so the claim and the runs link
exactly), codex and gemini (unverified, from their documented flags), and
`~/.stoat/launchers.json` on top. A placeholder a tool cannot take is refused, never dropped (an
unenforced spend cap is not a cap), and the posture check uses each profile's own flags.

**What a worker starts with** (stoat#178, `Runner/WorkerLaunch.cs`, `McpProfiles.cs`). Measured on a 2026-10-26 plan: eight attempts,
~$95, each first call 107K-114K tokens, all on the user's interactive model. (1) `WorkerModel.Resolve`: node `model:` > `--model` >
plan `model:` > the profile's `DefaultModel` (`claude-sonnet-5-5` for claude; codex/gemini have none, so the tool decides), printed
on the banner and every launch line (`→ attempt 1 on 'x' · claude-sonnet-5-5 · in … · log: …`). Node `model` rides `PlanNode` (through
`BuildNode` / `ToSpec` / `SameNode`, so `PlanExportTests` covers it); the plan's `model:` / `skills:` are their own event,
`PlanWorkersDeclared`, like the resources, never on `PlanCreated` / `PlanHeaderChanged`. (2) `McpProfiles`: `/api/mcp?profile=worker`
narrows each stateless request's tool collection in `ConfigureSessionOptions` (a NEW collection, never the shared one trimmed); an
unknown profile is a 400 from `RefuseUnknown`, never the full surface. `StoatMcpConfig` asks for it, and a `--mcp-config` server named
`stoat` wins over a repository `.mcp.json` one (probed). `McpProfileHttpSpecs` pins the list, the refusal and the size (<1/4 of the
full `tools/list`). The runner declares each worker on launch and resume (`declare`, max lease), so `report_activity` is not refused
(lessons item 27). (3) `--lean`: the profile's `LeanArguments` (`--strict-mcp-config --setting-sources project,local`, measured on
Claude Code 2.1.310: 197 tools / 161 skills / 5 plugins → 28 / 22) plus `LeanWorkers.Prepare`'s generated plugin of kept skills (every
skill the plan's nodes use, installed ones only, symlinked under `~/.stoat/worker-skills/<plan>/`, `--plugin-dir`). (4)
`AttemptCostReported` on the node's CLAIM stream (`POST …/nodes/{id}/cost`, runner only, no MCP twin; not live-only, since the claim is
released by the time the agent exits), folded into `NodeClaim.SpentUsd` across claims; `NodeStatusView.SpentUsd`,
`PlanStatusView.SpentUsd` / `CostedAttempts`, the plan header's pill. `--max-total-usd` without `--budget-usd` counts reported cost
(`LoopProgress.SpentUsd`), which lags.

**Permissions and the shared machine** (issue #28). The runner still sets no permission flags
itself — that posture is the operator's call — but it **refuses to start** when `--agent-args`
names none (`--allow-prompting` overrides), because an agent that must ask before every write
cannot build a slice unattended and the failure presents as a hung agent, not a missing flag.
In practice the working invocation is
`--agent-args "--dangerously-skip-permissions"`, and that is precisely why the prompt carries a
shared-machine fence: **the worktree bounds file edits and nothing else.** A slice agent doing
routine cleanup — `pkill -f testhost`, `docker compose down`, `dotnet build-server shutdown` —
reaches into every other session on the box; an unscoped `pkill` already cost another session
~23 minutes of clean test lanes. `RunPlanPromptTests` pins the fence.

⚠️ **The target repository owns its own isolation.** Stoat can fence processes through the
prompt; it cannot make a repo's shared infrastructure per-worktree. If the spec suite resets a
database, every parallel agent resets the *same* one, and the failure presents as another slice's
scenarios failing for no visible reason. CritterCrush once gave each working copy its own schema and
dropped it on purpose (specs now use the app's own schema, so a failed spec's data is inspectable),
which is why `--agent-env KEY=VALUE` exists (stoat#90, `AgentEnvironment`): filled per node with
`{plan}` `{node}` `{worktree}` and `{ident}` (a ≤63-char SQL identifier, hashed rather than truncated
so `propose-*-appointment` never collide), printed on the spawn line and named in the prompt as the
agent's own. `--agent-setup` runs once per new worktree with that environment, e.g. to create the
schema.

The prompt is otherwise deliberately thin: the HOW lives in the installed
critterstack-sdd skills. Decisions are pure in `Runner/ChapterRun` (tested); the command is
orchestration only. A slice node is an
Event Modeling slice as a work item: `pattern` (command|view|automation|translation|query) is required,
`slice` defaults to the id, and `specs` holds the bound `{Feature}/{Scenario}` identities whose
green evidence IS the node's done — folded latest-per-identity across every Bobcat run by the
same sweep that feeds test-run-gates (a second observation stream, `bobcat/specs`). Empty specs
derive as `unrealized`: an unprovable slice never quietly counts as done. Nothing correlates by
run tag and nothing is asserted — an agent saying "built it" moves no status; green specs do. Edges are depends-on.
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

### Resident runners: running a spec from Stoat (stoat#77, design in #79)

A Bobcat suite in resident mode (JasperFx/bobcat#390) asks Stoat for work. The runner is always
the client: it registers, holds a server-sent-events stream open, and acknowledges what it is
sent. Stoat never connects out. `Coordination/Runners/`:

- **The wire is CloudEvents** (`RunnerWire.cs`; settled by the spike, #84), each message's
  `[MessageIdentity]` its `type`: `bobcat.runner.registered`, `bobcat.runner.command.acknowledged`
  and `stoat.runner.status` in on `POST /api/runners/events`; `stoat.runner.command.run` and
  `stoat.runner.command.restart` out on `GET /api/runners/{id}/commands`. That stream is an
  ordinary `[WolverineGet]` returning `IResult` (`TypedResults.ServerSentEvents`). Bobcat mirrors
  the names by hand, so renaming one is a wire break; `CloudEventsWireSpikeTests` pins the shapes
  against the real types. Wolverine refuses a second type with the same alias, so two types can
  never claim one CloudEvents `type`.
- ⚠️ **Inbound events pass `RunnerWire.Inbound` before anything maps them.** Wolverine's
  `CloudEventsMapper` resolves a `type` against EVERY message type the host handles, so mapping
  first, or mounting `MapWolverineHttpTransportEndpoints`, would let any local page invoke any
  Stoat command on an unauthenticated port.
  `CloudEventsWireSpikeTests.the_generic_transport_route_would_let_any_cloudevent_invoke_any_stoat_command`
  and `RunnerWireHttpSpecs.A_cloudevent_that_is_not_a_runner_event_is_refused_and_invokes_nothing`
  are named for it.
- **`RunnerRegistry` is in memory.** A runner re-registers on every start, so a Stoat restart loses
  only queued commands. An open stream IS a live runner (no lease). A command is pending until
  acknowledged: every stream sends every unacknowledged command it has not sent, so a replacement
  process gets it again, and `Last-Event-ID` stops a reconnecting stream from repeating what it
  already received.
- A slice expands to its
  bound specs on Stoat's side, every spec must be one the runner registered, and `warm` only goes
  to a runner that offered it.
- A command finds its run through `run_started.command` (JasperFx/bobcat#392 stamps it), folded
  onto `RunProjection.Command`.
- **The run buttons** (stoat#78, `components/RunButton.vue`, `lib/runners.ts`): "Run again" and
  "Run {feature}" on the spec page, "Re-run failed (n)" and a per-scenario "Re-run" on the run page,
  "Run this slice" in the Event Model drill-down. A press asks `GET /api/runners/for` (`?spec=`
  repeated, or `?feature=`) which runners registered every spec, and shows each with repository,
  branch and path — running in the wrong worktree tests the wrong code — plus why one is not there
  (rebuilding / build failed / exited). Cold/warm is remembered per browser, warm only for a runner
  that offers it. The command is followed by polling the runner until its `runId` appears. No runner
  is said plainly, with `stoat runner <projectDir>`. People only: no MCP twin.

**`stoat runner <projectDir>`** (stoat#85, `docs/guide/runner.md`) keeps a suite resident, rebuilt
and relaunched on every change, reporting `rebuilding` / `build-failed` / `exited` on its behalf. It
owns the loop rather than driving `dotnet watch`. Decisions are pure in `RunnerSupervisor` and
`RunnerCheckout`. Since Bobcat 0.30.0 every kind of suite can be resident, and
`RunnerCheckout.HostFor` picks how from the project's package references:

- **In process** (a Gherkin suite, on `BobcatRunner.Run` or `Bobcat.Mtp`): `dotnet run --no-build
  -- --resident` plus `BOBCAT_RESIDENT=1`. Cold and warm.
- **Out of process** (a projected suite, whose test framework owns the entry point): `bobcat
  resident <test host> --url --id`, the host being MSBuild's `RunCommand`. Cold and warm since
  Bobcat 0.31.0 (bobcat#402 made a projected run's bracket per request; warm is a test host held
  open in MTP server mode, so it keeps the CLR warm, not the suite's fixtures). Needs the `bobcat`
  tool at 0.30+, 0.31+ for warm (`--bobcat` overrides the path). Nothing in Stoat names a mode per
  host: it offers whatever the runner registers.

Both launch FROM THE CHECKOUT'S ROOT (Bobcat registers the repository of its working directory)
with `BOBCAT_RUNNER_ID` = `RunnerCheckout.RunnerIdFor(checkout, project)`. ⚠️ Per PROJECT, not per
checkout: two spec projects live in one repository (Stoat.Specs and Stoat.ProjectedSpecs then), and a checkout-only id gave
both the same one (found live the day 0.30.0 began honouring it). A restart exits 75; 0 relaunches
only when the launch registered (a 0.29 runner's restart; a never-resident host also exits 0 after
running its whole suite, and relaunching that loops forever). `CLAUDE_CODE_SESSION_ID` is removed
from the child. `RunnerRegistry` still folds a disconnected runner from the same checkout and suite
into a new registration, which only matters now for a runner that mints its own id. Stops on
SIGINT, SIGTERM and SIGHUP. The Stoat server never launches a runner.

**Stoat owns the queue** (`RunnerRegistry`): a resident runner takes one command at a time and
refuses a second as busy, so one command is in flight, the next waits for its answer, and a busy
refusal (the ordinary answer to a command sent the instant `run_finished` arrives) requeues it two
seconds out (`IsBusy` reads the acknowledgement's `refusal` kind, Bobcat 0.30.0, and falls back to
the reason text only for a runner that predates it). ⚠️ An
acceptance is final: a resent command the runner already accepted is refused as busy, and that
must not mark a running command rejected.

Verified end to end against real runners: 0.29.0 (cold, warm 4.6s→1.5s, busy resend, restart, a
press during a rebuild, the run buttons; evidence on bobcat#390) and 0.30.0 (Stoat.Specs resident
on `BobcatRunner.Run`, cold 1.0s → warm 0.1s, restart under the same id; Stoat.ProjectedSpecs
through `bobcat resident`, a feature's 7 scenarios exactly), and 0.37.0 for warm projected runs
(stoat#86: Stoat.ProjectedSpecs registered `cold/warm`; three warm commands, two of them the same
feature, made three runs with their own ids and their own `run_finished`, 6 / 2 / 6 scenarios with
nothing appended across them, and the same feature 0.69s → 0.12s).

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
anything (decided 2026-10-30), and `-f` plus `|| true` keep a refused or absent server silent. A nudge, and the text says so. A `--lean` worker never gets here,
since lean drops user hooks; workers hear through their prompt. The zoom view's copy-to-start line (`lib/startCommand.ts`) opens a session on a ready node; Stoat still launches nothing.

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
Recorded by `declare_repository_gate`, replaced by name, and **never run by the server** — a gate Stoat
launched on a shared box is the hazard the chapter runner's prompt fences (a person's or a worker's `stoat gate run` is what runs one, stoat#189). Not a node kind either:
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
`NodeStatusView.Question` feeds the card and the strip; the run-plan prompt tells agents to call it before falling back
to a final-message question (#115). Since stoat#141 a question carries the agent's `Recommended` default, `ask_person` parks
for up to 4h and a timeout appends `QuestionWaitTimedOut` (the question stays open; `questionId` re-parks it,
`QuestionWaitResumed`), so a question nobody is listening for says so. ⚠️ **One call parks at most 240s** (stoat#264,
`AskPersonWait`, `Stoat:AskPersonParkSeconds`): a client cuts a tool call off at its own timeout (300s is common) and the
worker then guessed, so past the limit it answers `pending: true` with the `questionId` and records nothing
(`ask_person_never_outlasts_the_clients_tool_timeout`); the prompt says not to carry on with the recommendation while it
is pending (`AgentFinalMessage.PendingInstruction`). An attempt that ends with a person-routed question open is given back
like a usage limit's (`QuestionAttempts.Judge`, `an_attempt_that_ended_on_a_persons_question_is_never_counted_as_failed`):
the runner carries an open claim question to the plan (`RaiseAgentQuestionRequest.Needs` keeps its marking) before it
releases the claim, so the node waits and the answer resumes the session.

**Answering an agent from Stoat** (stoat#141, `Plans/NodeConversation.cs`): one conversation per node, `GET|POST
/api/plans/{slug}/nodes/{id}/conversation`, built from the claim stream's questions, the plan stream's `AgentAnswerRelayed`
and node-question events (stoat#230) and the runner's `AgentConversation`s (memory). A reply goes to the claim's parked question,
else to the node's question kept on the plan (answered there, delivered by a runner whenever one is up; the card's `? answer`
endpoint takes a kept question's id too), else to the connected runner
holding an exited agent's `question` callout as the `answer-question` runner command (`AnswerForAgent`), which resumes that
session with `AgentFinalMessage.AnswerPrompt` in its worktree under its claim and reports its log tail and final reply. The
lead's `answer_question` relays a person's answer the same way (no `questionId`, `relayFor`), never a claim question marked
for a person. The SPA's top bar (`NeedsHumanAlert.vue`, `lib/personAlerts.ts`) counts `buildNeedsHuman` on every page,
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
`CalloutNotifier.Due` takes person-routed questions as a second source, re-read when the coordination signal moves.
⚠️ Refused answers: `a_question_marked_person_is_never_answerable_over_mcp` and
`a_lead_whose_session_is_gone_never_leaves_a_question_unrouted`; #114's `an_answer_is_never_accepted_from_an_agent` is now
`..._that_is_not_the_plans_live_lead` and pins `answer_question` as the only answering tool. The lead holds none of the
person-only checkpoints of its own (`a_lead_holds_no_persons_checkpoint_of_its_own`), and Stoat still never launches it.

**The lead relays a person's controls** (stoat#244, decided 2026-11-09, reversing #120's "no MCP twin" on purpose; `Leads/LeadRelay.cs`,
`Leads/LeadRelayTools.cs`): every person-only control above has an MCP twin (`approve_for_agents`, `set_merge_policy`, `accept_partial`,
`mark_person_node_done`, `expedite_node`, `set_machine_use`, `mark_for_cloud`, `reverify_gate`, `accept_stale_gate_pass`, `allow_asserted_results`, `set_agent_cap`,
`set_realize_issues`, `add_person_note`, `decide_review`, `set_repository_ci`, `set_gate_stand_in`, `set_session_limit`) that ONLY the plan's
declared lead may call, while `QuestionRouting.IsLive` sees its session, sending the endpoint's own command. Each takes `relayFor` (the
person) and stores it as `By`, the lead as `RelayedBy` (`IRelayedDecision`, an optional field, so old streams fold), and the Activity reads
"approved for agents, relayed by net11-lead" by the person. `LeadRelay.WhyNot` is the one gate: refused for a non-lead
(`an_agent_that_is_not_the_plans_live_lead_can_never_relay_a_decision`), a gone lead (`a_lead_whose_session_is_gone_can_never_relay_a_decision`),
an empty or self-naming `relayFor`, a node the lead holds a live claim on (`a_lead_never_relays_a_decision_on_a_node_it_holds_itself`: a worker
still cannot approve or merge its own node), and a repository no node of the plan names. None is in the worker profile. Still a person's
alone: a purge, clearing a lead, dismissing a question and the runner's commands. The old "no twin" tests now pin this rule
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
  and hosts 61 MCP tools. That is an application, not a module.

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
