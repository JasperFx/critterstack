# Command-line reference

<!-- Jeremy to review: the whole page is new for 1.0. The usage blocks are the commands' own `Usage` text and flags
(CliHelpTests keeps them in step with the code); the sentences around them are mine. -->

Every `critterstack` command, with its usage as the command itself prints it. `critterstack help` lists them, and
`critterstack help <command>` (or `<command> --help`) prints one's usage.

| Command | |
|---|---|
| [`critterstack`](#critterstack-run) | Start the server: the web UI, the API, MCP and the run console on one port |
| [`critterstack setup`](#critterstack-setup) | Wire this machine and the repository you are in |
| [`critterstack service`](#critterstack-service) | Keep the server running at login |
| [`critterstack db-compact`](#critterstack-db-compact) | Compact the store, with the server stopped |
| [`critterstack plan`](#critterstack-plan) | List, create, import, export and edit plans |
| [`critterstack gate exec`](#critterstack-gate-exec) | Run one command as a gate step, and record it |
| [`critterstack gate run`](#critterstack-gate-run) | Run a gate's declared steps |
| [`critterstack progress`](#critterstack-progress) | Report a script's named steps |
| [`critterstack lock`](#critterstack-lock) | Take, release, renew, read or wait on the machine lock |
| [`critterstack events`](#critterstack-events) | Read the supervisor event stream, or wait on it |
| [`critterstack mcp`](#critterstack-mcp) | List the MCP tools, or call one |
| [`critterstack voice`](#critterstack-voice) | Switch the machine's spoken updates |
| [`critterstack warnings push`](#critterstack-warnings-push) | Hand critterstack a tool's `--json` warnings |
| [`critterstack import-event-model`](#critterstack-import-event-model) | Turn a board export into C# |
| [`critterstack model import`](#critterstack-model-import) | Import a board, then run write-specs and scaffold |
| [`critterstack model plan`](#critterstack-model-plan) | Make or update a plan from the Event Model |

**Finding the server.** `plan`, `gate exec`, `gate run`, `progress`, `lock`, `events`, `mcp`, `voice`, `warnings push` and
`model plan` are clients of a running critterstack. Each talks to `--url` when given, else `CRITTERSTACK_URL`, else
`http://localhost:5525`. None of them starts a server, and none builds the host, so they answer at once.

**Exit codes.** Unless a command says otherwise below: 0 when it did what it was asked, 1 when the server refused it or
no server answered, 2 for a command line it could not read (with the usage on standard error).

**The host's own commands.** critterstack is a JasperFx and Wolverine application, so it also carries their commands
(`db-apply`, `resources`, `codegen`, `describe` and others). They act on critterstack's own store, and nothing on this
page needs them. `critterstack help host` lists them, and `critterstack help <name>` describes one.

## The server

### `critterstack` {#critterstack-run}

```text
usage: critterstack [run]
  Serves the web UI, the API, MCP and the run console on http://localhost:5525 (ASPNETCORE_URLS moves it).
```

A bare `critterstack` (or `critterstack run`) starts the server. When something already holds 5525 it says what and
exits 1, and stops nothing. Its settings are on [Configuration](/guide/configuration); its address is set with
`ASPNETCORE_URLS`, never `--urls`.

### `critterstack setup` {#critterstack-setup}

```text
critterstack setup [--dry-run] [--uninstall] [--repo <repo>] [--no-repo] [--claude-dir <claudedir>] [--url <url>]
```

| Flag | |
|---|---|
| `-d`, `--dry-run` | Print what setup would change, and write nothing. |
| `--uninstall` | Remove exactly what setup added: its hooks in `settings.json` and its server in every `.mcp.json` it wrote. Long form only. |
| `-r`, `--repo <repo>` | The repository whose `.mcp.json` gets the critterstack server; the git root above the current folder by default. |
| `-n`, `--no-repo` | Wire the machine only (its NuGet feeds and the session hooks), and leave every `.mcp.json` alone. |
| `-c`, `--claude-dir <claudedir>` | Claude Code's config folder; `CLAUDE_CONFIG_DIR`, else `~/.claude`, by default. |
| `-u`, `--url <url>` | critterstack's address, for the MCP entry, the journal hooks and the server check; `http://localhost:5525` by default. |

It never starts a server. See [What `critterstack setup` writes](/guide/installation#what-critterstack-setup-writes).

### `critterstack service` {#critterstack-service}

```text
usage: critterstack service install   [--dry-run] [--command <path to critterstack>]
       critterstack service uninstall [--dry-run]
       critterstack service status
```

A launchd agent on macOS, a systemd user unit on Linux, a scheduled task on Windows, each running as you and logging to
`~/.critterstack/logs/server.log`. `--dry-run` prints the file and the commands and changes nothing. See
[Keep it running at login](/guide/installation#keep-it-running-at-login).

### `critterstack db-compact` {#critterstack-db-compact}

```text
critterstack db-compact [--keep <keep>] [--batch <batch>] [--no-vacuum] [--adopt-rebuilt] [--url <url>]
```

| Flag | |
|---|---|
| `-k`, `--keep <keep>` | Newest events to keep on each observation stream, beside its snapshot. Default 0. |
| `-b`, `--batch <batch>` | Events replaced per compaction step. Each step loads this many, so keep it small. Default 25. |
| `-n`, `--no-vacuum` | Skip the `VACUUM` that gives the freed space back to the filesystem. |
| `--adopt-rebuilt` | Where a stream no longer rebuilds to its snapshot, store what it rebuilds to (what a projection rebuild would do). Long form only: `-a` is the host's. |
| `-u`, `--url <url>` | The critterstack server to check for. db-compact refuses while one answers there. |

It also takes the host's options (`--environment`, `--config:<key> <value>` …). See
[Compacting the store](/guide/installation#compacting-the-store).

## Clients of the running server

### `critterstack plan` {#critterstack-plan}

```text
usage: critterstack plan <verb> ... [--url <critterstack url>] [--by <who>] [--json]
  list                                         the active plans
  create <slug> [--title <t>] [--anchor <org/repo#n>] [--repo <alias>=<org/name>]... [--branch <b>]
  import <file>... [--checkout <dir>]          create or diff each plan document in; an unchanged one records nothing
  export <slug> [--output <file>]              the plan as a YAML document
  add-node <slug> (<node yaml> | --file <f> | -) [--checkout <dir>]
  change-node <slug> <id> (<node yaml> | --file <f> | -) [--checkout <dir>]   replaces the node whole
  remove-node <slug> <id>
  link <slug> <node> <depends-on>              <depends-on> may be <plan>/<node> in another plan
  unlink <slug> <node> <depends-on>
  bind <slug> <node> (--issue <n> | --pr <n>) [--repo <alias or org/name>]
  archive <slug>
```

`--by` is who is writing, your user name by default; `--json` prints the server's own JSON. See
[Authoring](/guide/plans#authoring).

### `critterstack gate exec` {#critterstack-gate-exec}

```text
usage: critterstack gate exec [<plan>/<node>] [--step <id>] [--cwd <dir>] [--env NAME=VALUE]... [--timeout <duration>] [--no-wait] [--url <critterstack url>] -- <command> [args...]
```

Exits with the command's own exit code, 124 when `--timeout` killed it. The gate defaults to `BOBCAT_RUN_TAG`. See
[`critterstack gate exec`](/guide/gates#critterstack-gate-exec).

### `critterstack gate run` {#critterstack-gate-run}

```text
usage: critterstack gate run [<plan>/<node>] [--parallel <n>] [--step <id>]... [--no-wait] [--url <critterstack url>]
```

Exits with the worst step's exit code (0 only when every step that ran passed), and 2 for a gate that is not this
checkout's to run. See [`critterstack gate run`](/guide/gates#critterstack-gate-run-every-step).

### `critterstack progress` {#critterstack-progress}

```text
usage: critterstack progress start <name> [--id <id>] [--plan <slug> --node <id>] [--repository <owner/name>] [--by <who>]
                                        [--step <id>[:<title>]]... [--run-tag <tag>] [--url <critterstack url>]
       critterstack progress add    [--id <id>] [--parent <step>] --step <id>[:<title>]... [--run-tag <tag>]
       critterstack progress report [--id <id>] [--step <id>] [--state queued|running|done|failed|skipped]
                                        [--done <n>] [--total <n>|unknown] [--unit <word>] [--note <text>] [--exit-code <n>]
                                        [--message <text>] [--speak] [--title <text>] [--parent <step>] [--run-tag <tag>]
       critterstack progress finish [--id <id>] [--state done|failed|cancelled] [--message <text>] [--exit-code <n>]
```

`start` prints the progress id; every later call reads it from `--id`, else `CRITTERSTACK_PROGRESS`. A start inside a
Claude Code session carries `CLAUDE_CODE_SESSION_ID`. It **always exits 0**: with no server answering it says so on
standard error, and `start` still prints an id. See [Reporting progress](/guide/progress#from-a-shell-script).

### `critterstack lock` {#critterstack-lock}

```text
usage: critterstack lock acquire [--holder <id>] [--reason <text>] [--reserved-for <owner/name|tag>]... [--lease <duration>] [--wait]
                                 [--no-wait] [--url <critterstack url>] [-- <command> [args...]]
       critterstack lock release [--holder <id>] [--url <critterstack url>]
       critterstack lock renew   [--holder <id>] [--lease <duration>] [--url <critterstack url>]
       critterstack lock status  [--json] [--url <critterstack url>]
       critterstack lock wait    [--repository <owner/name>] [--tag <tag>] [--holder <id>] [--timeout <duration>] [--url <critterstack url>]
```

The machine lock from a script: one lock for the box's heavy work, the same one the
[machine lock tools](/reference/mcp-tools#machine-lock) take. The holder is `--holder`, else `CLAUDE_CODE_SESSION_ID`, else
`user@machine`, so a session's `acquire` and `release` match without naming it.

- `acquire` takes it and prints the acquisition id on standard output (`export CRITTERSTACK_MACHINE_LOCK=$(critterstack lock acquire …)`).
  Held by someone else, it exits 1 and says who; with `--wait` it queues, first come first served, and waits its turn. A waiting
  `acquire` keeps a 30-second place by asking every five seconds; interrupted or terminated while it waits (SIGINT, SIGTERM, SIGHUP,
  SIGQUIT), it leaves the queue and exits 128 plus the signal, and killed outright its place lapses within 30 seconds.
  `--reserved-for` (repeatable) names repositories (`owner/name`) and tags whose agents may still run heavy work while it is held;
  `--lease` defaults to 30 minutes.
- `acquire … -- <command>` holds the lock while the command runs: it waits its turn (`--no-wait` exits 1 instead), runs the command with
  `CRITTERSTACK_MACHINE_LOCK` set (a `critterstack gate exec` inside it is never held up by its own lock), renews the lease as it runs,
  and releases it when the command exits. The exit code is the command's. Interrupted or terminated while the command runs (SIGINT,
  SIGTERM, SIGHUP, SIGQUIT), it passes the signal on to the command and releases the lock once the command exits, so a stopped holder
  never leaves the lock held until its lease runs out; the exit code is still the command's (128 plus the signal when the signal ended
  it). Like `gate exec`, it never stops the command because no critterstack answered: it says so and runs it without the lock.
- `release` and `renew` exit 1 when this holder does not hold it.
- `status` prints the holder, reason, reservation, lease and waiters (`--json` for the whole answer).
- `wait` waits until heavy work is allowed for `--repository` or `--tag` (free, or reserved for it, or held by `--holder`), and exits 1
  at `--timeout`.

While the lock is held, `~/.critter-gate/LOCK` carries one line saying so, and it is deleted on release or expiry. A LOCK written by
hand is never deleted, and holds the machine until it is gone. See [The machine lock](/guide/gates#the-machine-lock).

### `critterstack events` {#critterstack-events}

```text
usage: critterstack events [--plan <slug>] [--type activity|need] [--since <cursor>] [--kinds <kind>[,<kind>...]]
                           [--until '<kind>[|<kind>...] [field=value...]'] [--pr <owner/name#n>] [--node <id>]
                           [--timeout <20m>] [--json] [--url <critterstack url>]
```

`--until` exits 0 at the first matching event; `--timeout` exits 1 when `--until` was still waiting. See
[From a script](/reference/events#cli).

### `critterstack mcp` {#critterstack-mcp}

```text
usage: critterstack mcp list [--json] [--url <critterstack url>]
       critterstack mcp call <tool> ['<json arguments>' | -] [--url <critterstack url>]
```

`call` exits 1 when the tool refused or no server answered, and 2 when the arguments are not a JSON object. See
[From a script](/reference/mcp-tools#cli).

### `critterstack voice` {#critterstack-voice}

```text
usage: critterstack voice on|off|unmute|status [--url <critterstack url>] [--by <your name>]
       critterstack voice mute [<duration>, e.g. 1h or 30m; default 1h] [--url <critterstack url>] [--by <your name>]
```

The voice is a person's switch: no MCP tool turns it on. See [Spoken updates](/guide/progress#spoken-updates).

### `critterstack warnings push` {#critterstack-warnings-push}

```text
usage: wolverine scaffold --json | critterstack warnings push [--source <name>] [--url <critterstack url>] [<file>]
```

Prints each warning as text and sends the report to critterstack; `--source` keeps two applications' reports apart. See
[What the tools could not decide](/guide/event-model#what-the-tools-could-not-decide).

## The Event Model

### `critterstack import-event-model` {#critterstack-import-event-model}

```text
critterstack import-event-model <filepath> [--model <model>] [--namespace <namespace>] [--out <out>] [--single-definition]
    [--strong-typed-ids] [--aggregate <Slice=Type> ...] [--starts-stream <Slice=Type> ...] [--chapter <chapter> ...]
    [--json] [--force] [--url <url>] [--source <source>]
```

The flags and their short forms are on [`critterstack import-event-model`](/guide/event-model#critterstack-import-event-model).
Exits 0 when the import wrote its files (and a `--url` push was taken), 1 otherwise. `--url` is a run console to push the
model to, given outright: this command does not read `CRITTERSTACK_URL`.

### `critterstack model import` {#critterstack-model-import}

```text
critterstack model import <filepath> --project <project> [--store <store>] [--acts <acts>] [--dry-run] [--json]
    [any import-event-model flag]
```

Runs `import-event-model`, then the application's own `write-specs` and `scaffold`. Exits 0 when all three passed, else
with the failing step's own code. See [`critterstack model import`](/guide/event-model#critterstack-model-import).

### `critterstack model plan` {#critterstack-model-plan}

```text
critterstack model plan [<model.json>] [--model <model>] [--slug <slug>] [--title <title>] [--branch <branch>]
    [--gates <gates>] [--repo <repo>] [--by <by>] [--include-derived] [--dry-run] [--json] [--url <url>]
```

Makes or updates a plan from the Event Model the server holds. Exits 0, or 1 when nothing was imported. The flags are on
[A plan from the model](/guide/event-model#flags).

<!-- /Jeremy to review -->
