# Configuration

critterstack is an ASP.NET Core application, so everything below is ordinary .NET configuration: an
`appsettings.json` in the folder you start it from, environment variables (`CritterStack__DataPath`, with a
double underscore for each `:`), or command-line configuration. Every key has a working default, so
nothing needs to be set to get started.

## The store

| Key | Default | What it does |
|---|---|---|
| `CritterStack:Home` | `~/.critterstack` | The folder every path below defaults into: the store, repository icons and purged plans. Set, it is used as it is. |
| `CritterStack:ConnectionString` | — | A SQLite connection string. Wins over `CritterStack:DataPath` when set. |
| `CritterStack:DataPath` | `~/.critterstack/coordination` | Directory for `critterstack.db` when no connection string is given. |
| `CritterStack:LiveUpdates` | `true` | Lets the `await_*` tools wake the moment a fact changes, and pushes changes to the web UI. Leave it on: with it off, waiting agents and open pages no longer hear about changes as they happen. Plan status stays correct either way. |

The store is one SQLite file, created on first run. There is no database server to install.

## Ports

| Key | Default |
|---|---|
| `ASPNETCORE_URLS` | unset: critterstack binds `http://localhost:5525`, for its pages, API and MCP and the run console alike |

5525 is the address every Bobcat publisher sends to, so runs arrive with no configuration. If something already holds it
(a `bobcat ui`, another critterstack), critterstack says what and does not start; it never stops it. See
[critterstack and `bobcat ui`](/reference/ports#critterstack-and-bobcat-ui).

To move critterstack, set `ASPNETCORE_URLS` (`http://localhost:6525`). Use the environment variable: a `--urls`
argument on the command line has no effect. Runs then reach it only where `BOBCAT_MONITOR_URL` names it. Earlier
versions bound 5526 and a run receiver on 5527 (`CritterStack:RunReceiverUrl`); both are retired.

### Who can reach the server

The port has no authentication, so by default critterstack serves **this machine only**:

- It listens on `localhost`, so no other machine can connect.
- It refuses, with **403**, any request that is not local: one from an address that is not loopback, or
  one carrying an `X-Forwarded-For` or `Forwarded` header, which is what a reverse proxy on the same
  machine sends when it forwards for someone else.
- A web page open in a browser on this machine is on loopback too, so every route, `/api/mcp` and the live-update hub
  included, also refuses a request whose `Origin` is not critterstack's own page, and one whose `Host` is not a loopback
  name (`localhost`, `*.localhost` or a loopback address), which is how a page that renamed itself would arrive.
  A request with no `Origin` (an MCP client, `curl`, the `critterstack` commands) is unaffected.

To serve other machines, do **both**:

| Step | How |
|---|---|
| Listen where they can reach it | `ASPNETCORE_URLS` with a wider address (`http://0.0.0.0:5525`), or a reverse proxy on this machine |
| Accept their requests | `CritterStack:AllowRemoteRequests` set to `true` (`CritterStack__AllowRemoteRequests=true`) |

A wider address alone changes nothing for another machine: its requests are still refused, and the
startup log says so. With both, the `Host` rule above no longer applies (other machines reach the server by its
name), and a foreign `Origin` is still refused. With both, the startup log warns that the server is open. There are no accounts,
so **anyone who can reach the address can read and change every plan, claim and memory**: put such a
server on a network only the team can reach.

## Observation

critterstack watches GitHub, nuget.org, npmjs.org and the runs it receives, and records something only when
what it sees differs from what it last saw.

| Key | Default | What it does |
|---|---|---|
| `CritterStack:GitHubToken` | `GITHUB_TOKEN`, else `GH_TOKEN`, else `gh auth token` | Token for issue and PR observation, and for the GitHub text a zoomed-in node shows. With none of these, GitHub is not observed at all, issue and PR nodes read `unknown`, and the startup log says so. |
| `CritterStack:GitHubTokenFromGh` | `true` | `false` stops critterstack from asking a signed-in GitHub CLI for its token. |
| `CritterStack:GitHubPollSeconds` | `60` | How often GitHub is swept: one GraphQL query per repository a plan references. Open issues and pull requests are read on every sweep; closed and merged ones every 15 minutes, so a reopened issue can take that long to show. When GitHub's rate limit is spent, sweeps pause until it resets, and the plan page says so. |
| `CritterStack:NuGetPollSeconds` | `60` | How often the package feeds — nuget.org, npmjs.org and any configured feed — are polled. |
| `CritterStack:Feeds:{name}:Url` / `:Path` / `:Registry` | | A named feed a publish node can reference: a NuGet V3 service index, a local folder of `.nupkg` files, or an npm registry. `Username`/`Password` authenticate it; for npm, `Password` is the auth token. `nuget.org` and `npmjs.org` need no configuration. |
| `CritterStack:RunObservationWindowSeconds` | `3` | Runs are observed as they arrive, at most once per this many seconds while batches keep arriving; the first batch after a quiet spell, and any batch that finishes a run or leaves one orphaned, are observed at once. Live progress does not wait on it. |
| `CritterStack:RunObservationBackstopSeconds` | `300` | With nothing arriving, runs are observed again after this long anyway: a safety net for anything an arrival did not announce. |
| `CritterStack:BobcatUrl` | — | Read runs from a run console on another server instead of this process's own. Leave it unset unless runs are received somewhere else. |
| `CritterStack:BobcatPollSeconds` | `15` | How often that remote console is polled. |
| `CritterStack:RepositoryIconRefreshHours` | `24` | How often each repository critterstack knows is looked at for an [icon of its own](/guide/plans#repository-icons): one REST tree read per repository through the GitHub token, and the file only when it changed. No GitHub token, no icons. |
| `CritterStack:IconsPath` | `~/.critterstack/icons` | Where the repository icons are kept, with an index of what each look found, so a restart asks GitHub nothing until an entry is due. |
| `CritterStack:Pollers` | `true` | `false` runs no pollers at all: nothing is observed, which is only useful for a test host. |
| `CritterStack:ObservationHistoryEvents` | `100` | How many recent observations critterstack keeps for each observed thing (an issue, a feed, a session) beside its latest state. Once a day older ones are compacted away; nothing reads them. A negative value turns compaction off. |
| `CritterStack:ObservationRetentionHours` | `24` | How often that compaction runs. The first run is `CritterStack:ObservationRetentionDelaySeconds` (`600`) after startup. |

## Plans and sessions

| Key | Default | What it does |
|---|---|---|
| `CritterStack:PurgedPath` | `~/.critterstack/purged` | Where a purged plan's YAML is written before it is deleted. |
| `CritterStack:ClaudeConfigPath` | `CLAUDE_CONFIG_DIR`, else `~/.claude` | Claude Code's directory, read for session observation (and where the hooks leave their sidecars, under `critterstack/hooks`). |
| `CritterStack:SessionPollSeconds` | `5` | How often sessions are read. |
| `CritterStack:SessionActivitySeconds` | `90` | How recently a transcript must have changed to read as activity. |
| `CritterStack:AskPersonParkSeconds` | `240` | The longest one `ask_person` call parks before it answers `pending` with the question's id. Kept under the 300 seconds an MCP client commonly allows a tool call, so the client never cuts the call off; the question stays open either way. |
| `CritterStack:AwaitEventsSeconds` | `240` | The longest one `await_events` call, or one `GET /api/events?wait=`, waits for an event before it answers empty with its cursor. Kept under the 300 seconds an MCP client commonly allows a tool call. |
| `CritterStack:EventRetentionDays` | `7` | How long the [supervisor event stream](/reference/events) keeps its stored events. Trimmed once an hour; a reader behind the floor is told. |
| `CritterStack:EventRetentionCount` | `20000` | The most stored events the stream keeps. Whichever of the two keeps fewer wins. |
| `CritterStack:AssertedGitHubGraceSeconds` | `30` | How long after an [asserted observation](/reference/events#asserted) about a PR or an issue a GitHub sweep that does not see the fact contradicts it. |
| `CritterStack:AssertedPackageGraceMinutes` | `15` | The same for an asserted package version, since a feed can take that long to list one. |
| `CritterStack:ProgressRetentionDays` | `7` | <!-- Jeremy to review -->How long a [progress](/guide/progress) is kept once it finished, or went silent. Removed once an hour.<!-- /Jeremy to review --> |


<!-- Jeremy to review -->
## Spoken updates

| Key | Default | What it does |
|---|---|---|
| `CritterStack:Voice:Enabled` | `false` | Whether the voice starts on. A person's switch (the top bar, `critterstack voice`) overrides it until the server restarts. |
| `CritterStack:Voice:Command` | `say {text}` on macOS; Windows' own voice (`System.Speech`, in process) on Windows; none on Linux | The command that says a message, `{text}` standing for it as one argument, run with no shell: `spd-say {text}`, `espeak-ng {text}`. `none` means no voice. With none, the page and `critterstack voice status` say so. |
| `CritterStack:Voice:MaxWaitSeconds` | `120` | A message that waited longer is dropped rather than read out late. |
| `CritterStack:Voice:MaxLength` | `200` | The most characters of one message read out; a longer one is cut at a word. |
| `CritterStack:Voice:PerAgentSeconds` | `20` | At most one message per agent in this long. A question or a failure is never held back. |
| `CritterStack:Voice:Events` | none | The event stream's events said with no agent asking, a comma-separated list of `question`, `failure`, `ci`, `published`. A person changes it from the page until the server restarts. |
| `CritterStack:Voice:Voices` | none | A voice per agent: the voices to give agents (`Samantha,Daniel,Karen`), used through `{voice}` in the command and by the browser. |
| `CritterStack:Voice:QuietHours` | none | `22:00-07:00`: nothing is said between, in this machine's local time. |
<!-- /Jeremy to review -->

## Runs and the Event Model

The run console is Bobcat's own (`Bobcat.Ui`), so it reads the same `Monitor:` / `BOBCAT_MONITOR_*` names as
`bobcat ui`.

| Key | Environment variable | Default | What it does |
|---|---|---|---|
| `Monitor:DataPath` | `BOBCAT_MONITOR_DATA` | `~/.bobcat/monitor/runs` | Run archives and the Event Model store. |
| `Monitor:RetentionDays` | `BOBCAT_MONITOR_RETENTION_DAYS` | `14` | Ages out run archives that have not changed for this many days. **The only setting that ever deletes an archive file.** `0` turns aging off. |
| `Monitor:RetentionRuns` | `BOBCAT_MONITOR_RETENTION_RUNS` | `5` | How many runs the board lists **per job** (a repository plus a suite), so a busy repository cannot push a quiet one's runs out. Older runs are *ejected*: their archive moves to `ejected/` and is not deleted. |
| `Monitor:OrphanSeconds` | `BOBCAT_MONITOR_ORPHAN_SECONDS` | `30` | How long a live run may go silent before the board calls it orphaned. `0` turns live detection off. |
| `Monitor:SettleSeconds` | `BOBCAT_MONITOR_SETTLE_SECONDS` | `30` | How long a finished run stays quiet before only its counts and verdicts stay in memory and its detail is read back from its archive. `0` keeps every run's detail in memory. |
| `CritterStack:EventModelStaleAfterDays` | | `7` | How far a producer's Event Model half may trail the newest half of its model before it is flagged stale. Flagged, never dropped. |

## The command-line tools

<!-- Jeremy to review -->
`critterstack plan`, `gate exec`, `gate run`, `progress`, `events`, `mcp`, `voice`, `warnings push` and `model plan` are
clients of a running critterstack, and find it from the environment. Every command is on the
[command-line reference](/reference/cli).

| Variable | Default | Read by |
|---|---|---|
| `CRITTERSTACK_URL` | `http://localhost:5525` | Every client above, unless `--url` is given |
| `CRITTERSTACK_PROGRESS` | — | `critterstack progress add`, `report` and `finish`: the progress to report to, unless `--id` is given. `start` prints the id to put in it: `export CRITTERSTACK_PROGRESS=$(critterstack progress start …)` |
| `BOBCAT_RUN_TAG` | — | `critterstack gate exec` and `critterstack gate run`: the gate to report for, `{plan}/{node}`, when none is named |
| `CLAUDE_CODE_SESSION_ID` | — | `critterstack progress start`: the Claude Code session the progress belongs to, set by Claude Code itself |
<!-- /Jeremy to review -->

## Memory recall

`recall` is a full-text search over each memory's title, tags and body, matching whole words and
the start of longer ones (`wolverine` finds `WolverineFx`), best match first. The `critterstack` tool ships
without an embedding model, so there is no semantic search and nothing to configure.
