# Progress wire contract


A script or an agent declares the steps of what it is doing and reports through them, so a person and a supervising
agent see "PushGate 6/19 · EventStoreExplorerTests 37/120" while it runs, not only when it ends. Nothing here is
specific to a build tool: a shell script, a Nuke target, an npm script, Bobcat's Supervisor and an agent use the same
calls. This page is the contract other tools build clients against.

A progress **describes**: it never decides a node's status, a gate or a merge, the way a claim's steps never do.

Three ways to report, one model:

| Reporter | How |
|---|---|
| A program | HTTP, below |
| A shell or build script | `critterstack progress start \| add \| report \| finish`, which never fails the script |
| An agent | MCP: `start_progress`, `add_progress_steps`, `report_progress`, `finish_progress`, `get_progress` |

## Versioning {#version}

This is contract version **1**. Every response carries `"v": 1`; a request may send `"v": 1` and need not. A field or
a state is added, never renamed, removed or retyped, and a client ignores a field it does not know. A change that
cannot keep to that is version 2, served beside version 1.

## The model {#model}

A **progress** is a name (`PushGate`) with an ordered list of steps, started by one reporter. It may name the agent
session it belongs to (`session`, the reporter's `CLAUDE_CODE_SESSION_ID`), a plan node (`plan` and `node`) and a
repository (`owner/name`).

A **step** has an `id`, a `title` and a `state`:

| State | |
|---|---|
| `queued` | Declared, not started. The state of every declared step until it is reported. |
| `running` | Under way. |
| `done` | Finished well. |
| `failed` | Finished badly. |
| `skipped` | Will not run. Counts as finished. |

A step may also carry progress inside it (`done`, `total`, `unit`: "37 of 120 tests"; a `total` of `null` is unknown
and drawn as a moving bar), a `note`, an `exitCode`, and child steps, nested as deep as needed.

It is **open-ended**: steps may be added after the start, a report may name a step never declared (it is added), and
a bare message is a report.

A step with a **`runTag`** is linked to the Bobcat run published under that `BOBCAT_RUN_TAG`. While the script
reports nothing for it, its state and its inner progress follow that run live, from the run console critterstack
composes: running while the run is, done or failed as it ends, its `done` / `total` the run's finished and total
counts. What the script reports for the step wins over the run.

Step ids are unique within a progress, whatever their depth: letters, digits, `.`, `_` and `-`, at most 100
characters. A step with children takes its state from them unless it was reported itself: `failed` when any child
failed, `running` when any child is running or some are finished and some are not, `done` when every child is done or
skipped, else `queued`.

## Start {#start}

`POST /api/progress`

```json
{
  "name": "PushGate",
  "id": "critterwatch-pushgate-4f1c",
  "session": "8c3e1f0a-5d2b-4a7e-9f61-2b7c0e4d9a13",
  "plan": "critterwatch-1-2",
  "node": "push-gate",
  "repository": "JasperFx/critterwatch",
  "by": "build/push-gate.sh",
  "steps": [
    { "id": "frontend", "title": "Frontend checks" },
    { "id": "suites", "title": "Gate suites", "steps": [
      { "id": "core", "title": "CoreTests", "runTag": "critterwatch-1-2/push-gate/core" },
      { "id": "explorer", "title": "EventStoreExplorerTests", "runTag": "critterwatch-1-2/push-gate/explorer" }
    ] },
    { "id": "docker", "title": "Docker reset" },
    { "id": "heavy", "title": "Heavy suites" }
  ]
}
```

| Field | |
|---|---|
| `name` | Required. What a person reads: the script, target or task. |
| `id` | Optional. Lower-case letters, digits, `.`, `_` and `-`, at most 100. Given, a client can report before it has an answer, and starting again with the same id is safe. Left out, the server mints one from the name. |
| `session` | Optional. The agent session it belongs to; the CLI sends `CLAUDE_CODE_SESSION_ID` when it is set. |
| `plan`, `node` | Optional, together. The plan node it is for. A node a plan does not have is refused. |
| `repository` | Optional. `owner/name`. |
| `by` | Optional. Who reports: a script's name, an agent's identity. |
| `steps` | Optional. The steps, in order, each `{ id, title?, runTag?, steps? }`. A step with no title is titled by its id. |

Starting an id that is already open with the same `name` records nothing new but any steps it does not have yet
(`started: false`); starting an id that finished, or is open under another name, is a **409**.

## Add steps {#add}

`POST /api/progress/{id}/steps`

```json
{ "parent": "heavy", "steps": [ { "id": "marten-heavy", "title": "Marten heavy" }, { "id": "polecat-heavy", "title": "Polecat heavy" } ] }
```

Adds the steps after the existing ones under `parent` (left out: at the top level). A step id the progress already
has is left as it is and listed in `ignored`.

## Report {#report}

`POST /api/progress/{id}/report`

```json
{ "step": "explorer", "state": "running", "done": 37, "total": 120, "unit": "tests" }
```

```json
{ "step": "docker", "state": "done", "exitCode": 0, "note": "reset 4 containers" }
```

```json
{ "message": "Waiting for the database to accept connections", "speak": true }
```

| Field | |
|---|---|
| `step` | The step reported. A step the progress does not have is added: under `parent`, else at the top level, titled by `title`, else its id. Left out, the report is about the progress as a whole. |
| `state` | The step's new state. |
| `done`, `total`, `unit` | Progress inside the step. `total: null` makes it unknown; `0 <= done`, and `done <= total` when `total` is known. |
| `note` | The reporter's word on the step: what it is doing, why it failed. |
| `exitCode` | The step's command's exit code. |
| `message` | A line for the progress, a step's or the whole progress's: kept as its latest message and as a line in its history. |
| `speak` | <!-- Jeremy to review -->`true` asks that the report be read aloud by the machine's one voice queue: its `message`, else its `note`, else its step's title and state, after the agent's short name: the first three words of the progress's session's title, else the agent name declared for that session, else the progress's `by`, else its name. Read out only while a person has the voice on and not muted ([Spoken updates](/guide/progress#spoken-updates)); otherwise recorded and not spoken. Never run `say` yourself. It decides nothing.<!-- /Jeremy to review --> |
| `title`, `parent`, `runTag` | For a step the report adds, or to set them on one it names. |

At least one of `step` and `message` is required. A field left out keeps its value. Reports are applied in the order
they arrive; a report that changes nothing records nothing (`recorded: false`).

## Finish {#finish}

`POST /api/progress/{id}/finish`

```json
{ "state": "failed", "message": "EventStoreExplorerTests failed: 3 tests", "exitCode": 1 }
```

`state` is `done`, `failed` or `cancelled`; left out, it is `failed` when any step failed, else `done`. Steps are left
as they were reported: a step still `running` or `queued` in a finished progress reads as never finished. A finished
progress takes no more reports (**409**); finishing it again with the same state records nothing.

## Read {#read}

`GET /api/progress/{id}` answers one progress. `GET /api/progress` lists them, newest report first, filtered by any of
`session`, `plan` and `node` (together), `repository` and `state` (`open`, `finished` or `all`; the default is `open`
and those finished within the last hour).

```json
{
  "v": 1,
  "id": "critterwatch-pushgate-4f1c",
  "name": "PushGate",
  "state": "running",
  "session": "8c3e1f0a-5d2b-4a7e-9f61-2b7c0e4d9a13",
  "plan": "critterwatch-1-2",
  "node": "push-gate",
  "repository": "JasperFx/critterwatch",
  "by": "build/push-gate.sh",
  "startedAt": "2026-12-03T14:02:11Z",
  "reportedAt": "2026-12-03T14:19:40Z",
  "finishedAt": null,
  "message": "Waiting for the database to accept connections",
  "stalled": false,
  "counts": { "total": 19, "done": 6, "running": 1, "failed": 0, "skipped": 0, "queued": 12 },
  "current": ["explorer"],
  "steps": [
    { "id": "frontend", "title": "Frontend checks", "state": "done", "startedAt": "…", "finishedAt": "…", "exitCode": 0 },
    { "id": "suites", "title": "Gate suites", "state": "running", "steps": [
      { "id": "core", "title": "CoreTests", "state": "done", "runTag": "critterwatch-1-2/push-gate/core",
        "run": { "runId": "5b0d…", "verdict": "passed", "done": 412, "total": 412, "url": "/runs/5b0d…" } },
      { "id": "explorer", "title": "EventStoreExplorerTests", "state": "running", "done": 37, "total": 120, "unit": "tests",
        "runTag": "critterwatch-1-2/push-gate/explorer" }
    ] }
  ]
}
```

| Field | |
|---|---|
| `state` | `running` until finished, then `done`, `failed` or `cancelled`. |
| `reportedAt` | The latest report of any kind. |
| `stalled` | `true` when it is running and nothing was reported for 30 minutes (a fixed time, not a setting) while no step follows a run still in flight. A label: nothing acts on it. |
| `counts` | Over the leaf steps (a step with children counts as its children). `total` is how many there are. |
| `current` | The running leaf steps, in order. |
| `lines` | The progress's messages, oldest first, at most 100: each `{ step, message, speak, at }`. |
| `steps[].run` | A linked step's run: the latest run under its `runTag`, with its verdict and counts, and its page. Memory only: present while the run console holds the run. |

A step's fields are left out when they have no value.

## Answers {#answers}

| | |
|---|---|
| **200** | `{ v, id, recorded, progress }`: `recorded` is false when nothing new was recorded. A start also answers `started`, an add `ignored`. |
| **400** | A ProblemDetails with `errors` and `v` (the [one error body](/reference/rest-api#refusals)): no name, an id or step id out of shape, an unknown state, `done` above `total`, a `plan` without a `node`, a node the plan does not have, a report naming neither a step nor a message. |
| **404** | The same shape: no progress with that id. |
| **409** | The same shape: a report to a finished progress, or a start that reuses a finished id or an open one under another name. |

The routes take requests with no `Origin` (scripts, the CLI, MCP clients) and from critterstack's own page, like every
route; see [Who can reach the server](/guide/configuration#who-can-reach-the-server).

## On the event stream {#events}

A supervisor reading the [event stream](/reference/events) sees its workers' progress: `progress-started`,
`progress-step` (a step's state changed) and `progress-finished` are stored events, made by the stream's next pass (within 30
seconds); a step's inner count moving is an ephemeral `progress-tick`, published as the report lands, at most one per step every
5 seconds. Each carries `progress` (the id), `name`, `step` and
`state` where they apply, and the plan node in `nodes` when the progress is tied to one.

## The command line {#cli}

```bash
export CRITTERSTACK_PROGRESS=$(critterstack progress start PushGate --step frontend:"Frontend checks" --step suites:"Gate suites")
critterstack progress report --step frontend --state running
npm run check && critterstack progress report --step frontend --state done || critterstack progress report --step frontend --state failed
critterstack progress add --parent suites --step core:CoreTests --run-tag critterwatch-1-2/push-gate/core
critterstack progress report --message "Resetting Docker" --speak
critterstack progress finish
```

`start` prints the progress id, and every other verb reads it from `--id`, else `CRITTERSTACK_PROGRESS`. `start` sends
`CLAUDE_CODE_SESSION_ID` as the session, and `--plan` / `--node` tie it to a node. The commands are answered before any
server host is built, so each is one HTTP call. ⚠️ They never fail the script: with no server answering, or a refusal,
they say so on stderr and exit 0 (`start` then prints an id of its own, so the script's later calls still have one).

## Storage and retention {#storage}

Each progress is a stream of asserted events in critterstack's store, folded into a snapshot that the reads serve. A
progress finished, or reported nothing, for more than 7 days (`CritterStack:ProgressRetentionDays`) is removed.
Nothing derives from a finished progress's history.

## See also

- [Supervisor event stream](/reference/events)
- [REST API](/reference/rest-api)
