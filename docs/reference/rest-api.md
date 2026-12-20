# REST API

Coordination's HTTP surface, on **5525**. It is the twin of the [MCP tools](/reference/mcp-tools) —
same commands and the same rules. One naming difference: where an MCP tool takes `agent` (who is
asserting), a route takes **`by`**, in the body or as `?by=`, because the person behind a button and
an agent both write through it.

## Refusals: one error body {#refusals}

Every refusal, from every route, is a [ProblemDetails](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`)
whose **`errors`** member lists the reasons, one string each (critterstack#90):

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10", "title": "Conflict", "status": 409,
  "detail": "held by 'agent-a' until 2026-12-14T15:00:00+00:00",
  "errors": ["held by 'agent-a' until 2026-12-14T15:00:00+00:00"],
  "claimed": false, "heldBy": "agent-a", "heldUntil": "2026-12-14T15:00:00+00:00" }
```

`detail` is the reasons joined; a refusal that says more (a claim's holder, a progress route's contract version `v`) carries
it as further members beside `errors`. The same shape comes from Wolverine itself: a body that is not JSON, a query value
that does not parse (`?limit=abc`, `?archived=maybe`), and a missing resource (a route that answers 404 for a name it does
not know) are each a ProblemDetails with `errors`. Read `errors`; `detail` is there for a client that knows only
ProblemDetails.

For the run console's routes on the same port (Bobcat's: ingestion, runs, exports, runners, the Event Model wire) and
what critterstack adds beside them (the Event Model's halves and the tools' warnings), see
[Ports and wire contracts](/reference/ports).

## Who is served

No route has authentication. By default every route answers **this machine only**: a request that is
not local (an address that is not loopback, or one a proxy forwarded) gets **403** with
a [refusal](#refusals) naming the setting that serves other machines. See
[Who can reach the server](/guide/configuration#who-can-reach-the-server).

**A person's routes ask for a person at this machine** (critterstack#91). Every route that makes a decision only a person may
make (the ones a plan's lead relays over MCP: allow-asserted, the merge policy, accept-partial, done, re-verify, accept-stale,
CI off, a stand-in, may-cancel, may-fail, a review's accept, reject and sign-off, clearing a lead; and the voice's switches) also
needs the `X-CritterStack-Person` header critterstack's own page sends, from this machine, with no foreign `Origin`. Anything
else gets **403** with `{ "errors": ["…"] }` saying why, before the route reads its body. An agent goes through the plan's lead.

## Version

| Route | |
|---|---|
| `GET /api/about` | `{ version, docs, releaseNotes }`: the server's version, and where the docs and the release notes are. The web UI's **About critterstack** dialog reads it, and `critterstack setup` asks it to see whether a server answers. |

## The agent roster

critterstack reads Claude Code's own files under `~/.claude` to see the sessions on this machine, and joins
them to claims and to the Bobcat runs they started (critterstack#17). It only reads: nothing here starts, stops or steers a
session.

| Route | |
|---|---|
| `GET /api/agents` | The whole board: every session, every working tree, and the claims nothing could be linked to. |
| `GET /api/agents/{sessionId}` | One session, or **404**. |
| `GET /api/agents/{sessionId}/runs` | The test runs tied to the session, newest first, each with its `link`: `session` (the run says this session started it), `claim` (tagged for a node it holds) or `inferred` (from its checkout — a guess, and labelled as one), its live `progress` while it is in flight, its `tag` and its `href` on the run console. **404** for a session the roster does not know. |
| `GET /api/timeline` | The Timeline page (critterstack#52): every agent's lines, newest first (`?limit=`, 500 by default): progress, Bobcat runs, claims and reports, gate runs, commits and pull requests, questions. Each has its `kind`, `provenance` (`asserted` or `observed`), `agent`, `session`, `repository`, `plan` and `node`, and a `progress` or `run` to open. `plans` (critterstack#76) is the plans the line is tied to, which the page's plan filter and colour stripe read: its own plan, a run's tagged plan, else the plans its session holds a claim in or leads. |
| `GET /api/agents/{sessionId}/journal` | What the session did, oldest first: its hook-captured starts, ends, commits and pull requests, joined with its claims, the memories it recorded in Session scope, and its runs. Each line has a `source` — `hook`, `claim`, `memory` or `run` — so the agent's own words read apart from what was observed. **404** when nothing is recorded. |
| `POST /api/agents/hooks` | Session capture: a Claude Code hook's own payload, posted verbatim (`curl --data-binary @-`). Records `SessionStart`, `SessionEnd`, and a Bash `PostToolUse` whose output shows a commit or a new pull request; everything else records nothing. Always **202** — a hook never waits on critterstack. See [the hook setup](/guide/first-agent#_9-let-claude-code-keep-the-journal). |
| `POST /api/agents/{sessionId}/declare` | Declare yourself: `{ agent, host, cwd?, repository?, branch?, intent?, activity?, leaseMinutes? }`. **409** naming the holder when another agent has a live declaration for the id. |
| `POST /api/agents/{sessionId}/activity` | `{ agent, activity?, leaseMinutes? }`: say what you are doing and renew. **400** without a live declaration. |
| `POST /api/agents/{sessionId}/depart` | `{ agent, reason? }`: leave as `departed` rather than `lapsed`. |

critterstack *observes* sessions, it
does not own them, so there is no "kill this agent" route. The session id is the key, so
`/api/agents/{sessionId}` is a stable link to one agent.

A session's `lastActivityAt` is its last state *transition* (a tool call is not news to the store);
`activeAt` is when it last did anything, its latest tool call as the 5-second session sweep read it,
never older than `lastActivityAt`. It is held in memory only, so after a restart it equals
`lastActivityAt` until the first sweep. The board lists sessions by it, newest first.

The declarations are the
REST twins of [`declare_agent` / `report_activity` / `depart_agent`](/reference/mcp-tools#agents),
and the way onto the roster for an agent this box cannot observe, because one on another machine
can always reach HTTP. Each answers `{ recorded, declaration }`, where `recorded: false` means the
command was accepted but was not news.

### What it answers that a lease cannot

The lease answers *"will this eventually let go"*. The roster answers *"is anyone working it right
now"*, by joining each claim to the session holding it: a claim on its own cannot be stalled, and a
session on its own cannot be orphaning anything.

#### Claim health

| | |
|---|---|
| `held` | The session holding it is running. |
| `stalled` | **The wait-trap.** The session is alive but idle — it said it was working and then stopped between turns. The lease still stands, so the node looks taken and nothing is happening to it. |
| `orphaned` | The session is gone. The claim outlives it until the lease expires — this is what makes that expiry *explainable* instead of mysterious, and it carries the stop cause as the reason. |
| `unknown` | A session was correlated, but we cannot tell what it is doing. |
| `unlinked` | No session correlated. critterstack knows the claim and nothing about who is working it, and **says so** rather than implying health it has not got. |

**critterstack marks, it never releases.** A stalled claim is still a claim: the lease is the mechanism,
and quietly freeing a node because a session looked idle would be critterstack deciding something it
merely observed. Marking is the whole intervention. A stalled or orphaned claim does not make its plan or repository
pill read live, and does not soften a failed card; it still holds its node, and any machine resource the node uses, until
its lease runs out.

Claim health also rides on each node's status view, so the DAG shows it without a second request.

#### Tree ownership

Sessions grouped by the git root above their cwd. A worktree is its own root, so two agents in two
worktrees of one repository are correctly **not** sharing.

- `contested` — more than one live session in a tree.
- `needsCleanup` — a `.claude/worktrees` tree whose sessions are all gone and which is still on
  disk: a worktree an agent died inside.

#### Correlation says how strong it is

`claim` and `report` take an optional `session` (agents pass `$CLAUDE_CODE_SESSION_ID`) — that is
the strong link. Without it, a claim is matched to the single live session whose repository matches
the node's, and reported as **inferred**.

**Ambiguity refuses to guess:** two live sessions on one repository leaves the claim `unlinked` —
and that ambiguity is itself a contested tree the roster surfaces.

## The work loop

The REST twin of `next_ready_nodes` / `claim_node` / `report_node` / `release_node`, for an agent
that can reach HTTP but has no MCP client. Without these, such an agent can author and observe
plans yet works **unclaimed**, and the board's claims column lies by omission.

### `GET /api/plans/ready`

Ready work across every plan, or one with `?plan=`, sorted by leverage. Each entry carries
`claimedBy` when someone holds it, and `launch` when nobody does: `next` when an agent can claim it, or
what holds it (`machine-resource`, `exclusive`). A node kept for a person is left out. A
`?plan=` naming no valid plan answers 404.

### `POST /api/plans/{slug}/nodes/{id}/claim`

```json
{ "agent": "my-agent", "leaseMinutes": 30, "session": "$CLAUDE_CODE_SESSION_ID" }
```

| | |
|---|---|
| **200** | `{ claimed: true, expiresAt, node, readyWarning }` — `readyWarning` is set when the node is not ready, rather than refusing: its dependencies may not be done, and that is worth saying but not worth blocking. |
| **409** | A [refusal](#refusals) with `claimed: false, heldBy, heldUntil` beside `errors` — another agent holds a live lease. Or with `claimed: false, held: true, reason`: a machine resource the node uses is full, the machine is reserved for an exclusive node, or this exclusive node is waiting for the machine to drain; `reason` is the sentence. Or with `errors` alone: the plan is registered with errors. |
| **400** | The node is already `done` — there is nothing to claim. Or `agent` is missing. |
| **404** | No such plan or node. |

`leaseMinutes` defaults to 30 (at most 240). A cloud agent adds `"where": "cloud"` and its
session's page as `"link"`; the card then says the holder runs in the cloud and links it. `where` is `cloud`
or nothing, and `link` an http(s) URL, else 400.

### `POST /api/plans/{slug}/nodes/{id}/report`

```json
{ "agent": "my-agent", "note": "reproduced; the fix is in the parser" }
```

Attaches or replaces the claim's note and renews the lease. **Only the holder can** — anyone else
gets 409 telling them to claim first. `link` (a cloud agent's session page) may ride a report too.

On an issue node it also takes `pr` (the number of the PR you opened, in the node's repository: linked
however its body is worded, and never closing the node) and the scope report: `leftOut` (what the
issue asks for that you did not do; `[]` clears it), `scopeDone` and `scopeTotal`. Anything left out
makes the node [partial](/guide/plans#partial-work) until a person accepts it.

### `POST /api/plans/{slug}/nodes/{id}/release`

```json
{ "agent": "my-agent" }
```

**Status stays whatever observation says.** Finishing is proven by the issue closing or the suite
passing, never by this call. The answer carries `gateRunning` when a `critterstack gate exec` of the node is
still going: its result is not in until it prints its exit code.

### `POST /api/plans/{slug}/nodes/{id}/steps`

```json
{ "agent": "my-agent", "steps": [
  { "id": "repro", "title": "Reproduce it" },
  { "id": "gate", "title": "Run CommitGate", "gate": "CommitGate" },
  { "id": "specs", "title": "Specs green", "runTag": "my-plan/my-node" } ] }
```

Declares, or replaces, the holder's checklist on the node. A step whose id survives
keeps the state it reached. `runTag` names the run that observably proves the step.

### `POST /api/plans/{slug}/nodes/{id}/steps/{stepId}`

```json
{ "agent": "my-agent", "state": "failed", "note": "two suites red", "exitCode": 1 }
```

`state` is `pending` / `running` / `done` / `failed` / `skipped`. Both step endpoints are
**holder only**, and anyone else gets 409, as for a report. Steps appear on the claim in
`GET /api/agents`, each with the agent's state and, separately, any observed run evidence. They
**never change the node's status**.

### `POST /api/plans/{slug}/nodes/{id}/questions`

```json
{ "agent": "my-agent", "text": "Keep the old wire name?", "options": ["keep", "rename"],
  "recommended": "keep", "needs": "person", "session": "$CLAUDE_CODE_SESSION_ID" }
```

The holder asks a person something, the twin of `ask_person`. **It does not park**: it
answers 200 with the question, and the agent reads the answer off the node later (`GET
/api/plans/{slug}/nodes/{id}` or `/conversation`). `needs` is `agent` (the plan's live lead may
answer) or `person`; left out, the lead while one is alive, else a person. One open question at a
time; **409** when the asker does not hold the node. A question never changes the node's status, and
dies with the claim.

### `POST /api/plans/{slug}/nodes/{id}/questions/{questionId}/answer`

```json
{ "answer": "keep", "by": "jeremy" }
```

A person's answer, whichever way the question is routed. This is the card's **? answer**; the
conversation endpoint below is the chat's. No MCP tool answers a question marked for a person: the
lead's `answer_question` takes only one marked `agent`.

### Facts recorded on a node

Two routes record a fact about a node that critterstack then observes or shows. Each takes `by`, and none has
an MCP twin of its own (`report_node`'s `pr` sends the first):

| Route | |
|---|---|
| `POST /api/plans/{slug}/nodes/{id}/linked-pr` | `{ number, repo?, url?, by }`: a pull request for an issue node that names no closing keyword. Observed and shown like a closing PR; it never closes the node. |
| `POST /api/plans/{slug}/nodes/{id}/bump-pr` | `{ repo, number, url, by }`: the pin-bump PR a consume node rides. Observed like any PR and shown on the node under its `merge:`; recording the same PR again records nothing. |

### Merge when green {#merge-request}

<!-- Jeremy to review -->
The twins of `request_merge` and `withdraw_merge_request` ([Merge when green](/guide/people#merge-when-green)):

| Route | |
|---|---|
| `POST /api/plans/{slug}/nodes/{id}/merge-request` | `{ by, session?, pr? }`: ask critterstack to merge the node's PR once it is green. 400 for a node not set to merge-on-green. Answers `{ recorded, mergeRequest }`. |
| `DELETE /api/plans/{slug}/nodes/{id}/merge-request?by=` | Take the request back; 404 with none open, 400 while the merge runs. |

A node's status carries its request as `mergeRequest`, with `why` while it waits. `GET /api/repositories` carries each
repository's `mergeMethod`.
<!-- /Jeremy to review -->

### A node's conversation

| Route | |
|---|---|
| `GET /api/plans/{slug}/nodes/{id}/conversation` | What is `waiting` on an answer (the question parked on the claim, with `options`, `recommended` and `timedOutAt`), the agent's `context` (holder, last report, session, link), and every question and answer so far as `entries`. |
| `POST /api/plans/{slug}/nodes/{id}/conversation` | A person's reply, `{ text, by }`, to the agent parked on the claim (**200**). **409** when nothing waits. |

### Test-run gate evidence

A gate whose suite reports to no Bobcat monitor is proven by [`critterstack gate exec`](/guide/gates), which posts these:

| Route | |
|---|---|
| `POST /api/plans/{slug}/nodes/{id}/gate-runs` | A command started: `{ runId, step?, command, commit?, dirty, host?, pid?, processStartedAt?, wait? }`. The caller mints `runId`, so a retried POST is the same run. The pid and start time are the wrapper's own: when that process is gone from this machine, an unfinished run reads as abandoned at once. With `wait: true`, a node whose machine resource is full records nothing and answers `{ recorded: false, wait }` naming who holds it, for the caller to ask again; the answer carries `reserved` while the machine is reserved for an exclusive node. |
| `POST /api/plans/{slug}/nodes/{id}/gate-runs/{runId}/finish` | It exited: `{ exitCode, durationSeconds?, outputTail? }`. The tail is the last 1 KB of both output streams, shown on the card and the Activity as description, never as evidence. **400** for a run the gate never saw. |
| `POST /api/plans/{slug}/nodes/{id}/gate-result` | An agent's **asserted** result, `{ passed, by, note? }`, the twin of `report_gate_result`. The answer says whether it `counts`. |
| `POST` / `DELETE /api/plans/{slug}/nodes/{id}/allow-asserted?by=` | A person allows, or stops allowing, asserted results to decide this gate. Relayed over MCP only by the plan's live lead (`allow_asserted_results`). |
| `POST /api/plans/{slug}/nodes/{id}/accept-stale?by=` | A person accepts a gate's stale pass (one on a dirty tree) as it stands, so what depends on it goes on; refused for a gate with no stale pass. A newer run replaces it. Relayed over MCP only by the plan's live lead (`accept_stale_gate_pass`). |
| `DELETE /api/plans/{slug}/nodes/{id}/accept-stale?by=` | Take that acceptance back: the gate reads stale again. |
| `POST /api/plans/{slug}/nodes/{id}/reverify?by=` | A person asks for a done gate to be verified again: every pass from before now stops counting, so the gate is ready again. Relayed over MCP only by the plan's live lead (`reverify_gate`). |

Each is **400** for a node that is not a test-run gate and **404** for no such plan or node. Every
start, finish and assertion is an append to the gate's one evidence stream, so steps run side by side
(`critterstack gate run --parallel`) race on it; an append that loses the race is retried a few times
after a short random pause (Wolverine's own retry policy on the gate handlers, each attempt reading the stream again), and only a
conflict still standing after every attempt is answered **409**. A gate's
status says what decided it in `evidence`: `run` (a Bobcat run under its tag) outranks `exec`
(`critterstack gate exec`), which outranks `asserted`. A weaker level is heard only when no stronger one has
spoken, so a green `exec` run never outvotes a red Bobcat run. That order is a gate with no steps. A
gate with declared steps is decided by its steps alone: a run under the bare `{plan}/{node}` tag is
named in `detail` as unassigned and never counts, and each step reads the newer of its Bobcat run and
its `gate exec --step` run.

### A person's controls

Each of these records a person's decision on the plan's own stream, with who and when. **No worker
can use one**: an agent able to accept its own partial work, or take its own PR out of review, is no checkpoint. Each has
an MCP twin that only the plan's live lead may call, relaying a person's word with `relayFor`, recorded
as that person's with the lead as `relayedBy` (see [Relaying a person's decision](/reference/mcp-tools#relay)).
Each takes `{ "by": "..." }` (or `?by=` on a `DELETE`), and none is ever part of an export, apart from
the merge policy, which is a field of the node. See [A person's controls](/guide/people) for what each
one does.

| Route | |
|---|---|
| `POST /api/plans/{slug}/nodes/{id}/merge` | `{ "merge": "manual-review" \| "merge-on-green", "by": "..." }`: the card's merge pill. `merge-on-green` says the PR may be merged with no review once its checks are green; the server merges nothing. The only way to turn `merge-on-green` on besides a person's YAML import. |
| `POST /api/plans/{slug}/notes` · `POST /api/plans/{slug}/nodes/{id}/notes` | A person's note on the plan or a node: `{ text, links?, by }`. Asserted, shown on the card's ✍ and in the Activity, never exported, and never changes status. An agent's notes ride its claim instead. |
| `POST` / `DELETE /api/plans/{slug}/nodes/{id}/accept-partial` | Accept a [partial](/guide/plans#partial-work) node's work as enough: it counts as done, with what was left out still said. `DELETE` sends it back. |
| `POST` / `DELETE /api/plans/{slug}/nodes/{id}/done` | Mark a [person's node](/guide/plans#nodes-a-person-does) done, or undo it. 400 for any other node: every other node is done by evidence. |
| `POST /api/plans/{slug}/nodes/{id}/base-fix` | `{ by }`: add the fix node for the default branch this node's merge turned red, or answer the one that exists. |
| `DELETE /api/plans/{slug}/lead?by=&reason=` | Clear the plan's [lead agent](/guide/people#a-lead-agent), alive or not. The lead takes it with `lead_plan`. People only. |

Approving a gate's asserted results and re-verifying a gate are a person's too; they are with the
[gate evidence](#test-run-gate-evidence) above.

### A review node

| Route | |
|---|---|
| `POST /api/plans/{slug}/nodes/{id}/review` | The reviewer (the claim holder): `{ agent, findings: [{ title, brief, severity?, steps?, cause?, repository?, fixKind?, evidence? }], summary?, session? }` (a test-run gate's holder too), the twin of `submit_review`. Submitting again replaces only the undecided findings. |
| `POST /api/plans/{slug}/nodes/{id}/findings/{findingId}/accept` | A person accepts a finding: `{ node?, by }`. Its fix node (a test-run gate by default, titled and briefed by the finding; `node` edits it first) is added, and the review is linked to depend on it. |
| `POST /api/plans/{slug}/nodes/{id}/findings/{findingId}/reject` | A person rejects it: `{ reason?, by }`. |
| `POST /api/plans/{slug}/nodes/{id}/review/sign-off?by=` | A person signs off a review that found nothing. An empty review is never done until then. |

Only submitting has an MCP twin. A review that could decide its own findings would decide its own
completion.

## Plans

Reads:

| Route | |
|---|---|
| `GET /api/plans` | Active plans. |
| `GET /api/plans/{slug}` | One plan's full DAG. |
| `GET /api/plans/{slug}/status` | Per-node derived status plus the ready set, the plan's grouped `needs`, its `lead`, the machine's `reservation` and `machineResources`. Each ready node nobody holds carries `launch` (`reason`: `next`, `machine-resource`, `exclusive`; `detail`). |
| `GET /api/plans/{slug}/history` | Every event on the plan's stream, with who and when. **404** for a stream with no events — the plan never existed here. |
| `GET /api/plans/{slug}/timeline?limit=` | The plan page's **Activity**, newest first (default 100, at most 2000): the plan's own stream joined with each node's claim, gate-run and GitHub streams and the Bobcat runs tagged for its nodes (`source: run`, with the `run` id), one line per change naming its node, who (with the session for a claim), and whether it was `asserted` or `observed`. Only news: a renewal is a line when its note changed, a GitHub sweep only for what moved. |
| `GET /api/plans/{slug}/export` | The plan as a schema-1 YAML document, as text. Importing it back (`PUT`) appends nothing. |
| `GET /api/plans/archived` | Archived plans, newest archive first: slug, title, colour, node count, when and by whom. |
| `GET /api/plans/{slug}/nodes/{id}` | One node, zoomed in ([below](#one-node)). |
| `GET /api/plans/{slug}/nodes/{id}/github` | The GitHub text the node is about, on demand ([below](#one-node)). |
| `GET /api/plans/feeds` | The local folder feeds this server watches, by name: what `critterstack setup` registers with NuGet. |

Authoring — the same commands the MCP tools send, with `by` (in the body, or `?by=`) naming who:

| Route | |
|---|---|
| `POST /api/plans` | Create: `{ slug, title?, anchor?, repos?, repoBranches?, color?, branch?, by }`. `repoBranches` is the branch each repository's consume pins are read from, alias or `org/name` → branch. |
| `PATCH /api/plans/{slug}` | The header: `{ title?, anchor?, repos?, repoBranches?, color?, branch?, by }`; omitted fields keep their value, `repoBranches: {}` clears them. |
| `PUT /api/plans/{slug}?by=&checkout=` | Import a YAML document (raw body): creates the plan or **diffs** it in. |
| `DELETE /api/plans/{slug}?by=` | Archive. |
| `POST /api/plans/{slug}/nodes` · `PUT /api/plans/{slug}/nodes/{id}` | Add, or replace **wholesale**: `{ node: { … }, by, checkout? }`. |
| `DELETE /api/plans/{slug}/nodes/{id}?by=` | Remove; refused while anything depends on it. |
| `POST` / `DELETE /api/plans/{slug}/nodes/{id}/depends-on` | Link or unlink: `{ dependsOn, by }`. |
| `POST /api/plans/{slug}/nodes/{id}/bind` | `{ repo?, issue?, pr?, by }`. |
| `PUT /api/plans/{slug}/resources` | The plan's shared resources, replaced whole: `{ resources: { "postgres": 1 }, machine?: [...], by }`; the names in `machine` are the whole machine's, which the server holds. |
| `POST /api/plans/from-model` | Create or update a plan from the merged Event Model: `{ slug?, title?, branch?, gates?, model?, repository?, descriptor?, dryRun?, includeDerived?, by }`, where `descriptor` is a model to use in place of the one the server holds and `includeDerived` makes a node for slices only derived from code that bind no specification. Answers `{ slug, model, dryRun, creates, groupedBy, yaml, added, changed, removed, kept, leftOut, needsStep, notes, eventsAppended, errors }`, with `leftOut` naming the slices that got no node and `needsStep` the gates left with no test step (`{ id, why }`), a 400 [refusal](#refusals) when nothing is imported, its `slug`, `model` and any `notes` beside `errors`. See [A plan from the model](/guide/event-model#a-plan-from-the-model). |

A `merge-on-green` in a person's import is honoured; the MCP tools refuse it. With `checkout` (or
`?checkout=` on the import) naming a local clone, each `dotnet test` gate step is checked against it
(the project exists, is a test project, targets the `-f` framework), and what is wrong comes back as
`warnings` beside the result. Without one nothing is checked. A warning never refuses the save.

::: tip
The depends-on endpoints take the dependency in the body or query, not the path — a cross-plan
reference is `plan/node`, and a slash in a path segment does not survive routing.
:::

Each write answers the plan as it now is, with `eventsRecorded` (0 when nothing changed) and any `warnings`.
`critterstack plan` calls these routes from the command line ([Authoring](/guide/plans#authoring)). There is no plans
folder: a plan file is imported with `PUT /api/plans/{slug}`, `critterstack plan import` or `import_plan`.

### One node {#one-node}

`GET /api/plans/{slug}/nodes/{id}` is everything critterstack knows about one node in one read: what the plan
page's node modal shows, and what the [`get_node`](/reference/mcp-tools#plans) MCP tool returns.

| Field | |
|---|---|
| `node` | The card's own view, exactly the node's entry in `/status`: status, PRs with CI and review, claim health. The zoom never disagrees with the card. |
| `readiness` | Why it is or is not ready, in words: `ready`, ``waiting on `fix` ``, `ready, and claude holds it`, `ready, held back until heavy has room`, `running now`. Presentation over the derived status; nothing reads it back. |
| `url`, `brief`, `repository` | Where its binding lives, the author's brief (Markdown), and the repository it is attributed to. |
| `dependsOn`, `unblocks` | Its neighbours across plans, each with plan, id, title, kind, status and ready: what it waits on, and what depends on it directly. |
| `claim` | The node's latest claim, live or not: agent, `claimedAt`, `expiresAt`, `lastActivityAt`, `live`, `released`, `session`, the holder's `note` and its steps. |
| `questions` | Every question asked on that claim, answered and open. |
| `notes` | Every note a person left on the node, oldest first. |
| `gateRuns` | A test-run gate's `critterstack gate exec` runs, newest first, with exit code and output tail. |
| `timeline` | This node's lines of the plan's Activity, newest first (at most 100). A `run` line carries the `run` it is about. |
| `runs` | Every Bobcat run the console holds that is tagged for the node, one of its gate steps or a step its holder declared, newest first (at most 25): `runId`, `tag`, `step`, `unit`, `suite`, `state` (`running`, `passed`, `failed`, `orphaned`), `exitCode`, `startedAt`, the counts, `progress` (live, for a run in flight) and `href` (the run on the console). |
| `recall` | The repository's notes, and the memories filed under the plan and the repository, newest first: what `recall` would give an agent starting it. |

**404** for no such plan or node, or a plan with document errors.

`GET /api/plans/{slug}/nodes/{id}/github` fetches the GitHub text the node is about, through the GitHub sweep's own
token: an issue node's issue (title, body, labels, milestone, its ten most recent comments and the total) and its
closing PRs, a pr node's PR. Each PR carries its description, state, review decision, mergeability, diff stat
(`additions`, `deletions`, `changedFiles`), recent comments and every check on its head, failing ones first. A failing
check carries its summary and first annotations, and a failing **GitHub Actions** job the last 40 lines of its log.
Answers are cached for a minute (`?refresh=true` asks again) and never stored in the plan. When there is nothing to
read, `unavailable` says why: no GitHub token, a node not bound yet, a kind with no GitHub thing behind it, or GitHub's
own refusal. Bodies are GitHub's Markdown as written; the page renders them without ever injecting HTML.

### `POST /api/plans/{slug}/purge`

Hard archive: delete an **archived** plan for good, with its claims (and their steps) and its publish
baselines. Body `{ "confirm": "<the slug again>", "by": "..." }`. The plan's YAML is written to
`CritterStack:PurgedPath` (default `~/.critterstack/purged/{slug}-{timestamp}.yaml`) before anything is deleted, and
importing that file is the only way back: an explicit `PUT` or `create_plan` of the slug still works.

People only: there is no MCP tool. **400** when `confirm` is not the slug, **404** for no such plan,
**409** when the plan is active (archive it first) or an active plan depends on one of its nodes.
Run evidence and memories filed under the plan are not touched.

## Repositories

`GET /api/repositories` and `GET /api/repositories/{owner}/{name}` — read. Registering,
declaring and note-taking are MCP-only.

`GET /api/repositories/icons` — every repository with an [icon of its own](/guide/plans#repository-icons),
slug → the URL to load it from. A repository with none is left out, so the page asks for nothing it
cannot show.

`GET /api/repositories/{owner}/{name}/icon` — the icon itself, cached a day by the browser, **404** when
the repository has none. An SVG is served sandboxed, with no scripts allowed, so an icon opened on its
own never runs in critterstack's origin.

`GET /api/repositories/lanes` — one lane per repository: its agents, every plan's items
attributed to it (`working`, `ready`, `merging`, `waiting`; done counted), and its five most recent runs. `ready` is what an
agent is free to take; an issue whose pull request is open is in `merging`, with the PR as `openPr`, since it waits on a merge.
Each item carries the node's `needs` and the card's `why`, and each run its `framework` and `tag` when it has them. A session
idle for more than a day and holding nothing is left out, and so is a lane only such a session made.

Four repository facts are a person's, each with `by` (and `reason`) as a query string or a JSON body,
relayed over MCP only by a plan's live lead, and each needs the person header (see [Who is served](#who-is-served)):

| Route | |
|---|---|
| `POST` / `DELETE /api/repositories/{owner}/{name}/ci-off` | Turn the repository's CI off on purpose, with a `reason`, or back on. See [CI off](/guide/plans#when-a-repository-s-ci-is-off-on-purpose). |
| `POST` / `DELETE /api/repositories/{owner}/{name}/gates/{gate}/stand-in` | Let a declared commit or push gate stand in for CI for a merge-on-green PR, or take that back. See [A repository's own gates](/guide/gates#local-gates). |
| `POST` / `DELETE /api/repositories/{owner}/{name}/may-cancel?check=` | <!-- Jeremy to review --> Let a CI check end cancelled or timed out without blocking a merge, or take that back; `check` is the check's name as GitHub reports it, `*` a wildcard, in the query because a name can hold a slash. `GET /api/repositories` and the lanes carry `mayCancelChecks`. A person's at this machine: it needs the `X-CritterStack-Person` header critterstack's own page sends, from this machine, with no foreign `Origin`, and is a **403** otherwise (critterstack#79); an agent goes through the plan's lead (`set_check_may_cancel`). See [Checks that may be cancelled](/guide/plans#checks-that-may-be-cancelled). <!-- /Jeremy to review --> |
| `POST` / `DELETE /api/repositories/{owner}/{name}/may-fail?check=` | Let a CI check FAIL, with any ending, without blocking a merge or turning the default branch red, or take that back: a `continue-on-error` job expected to end red (critterstack#88). `check` as for may-cancel. `GET /api/repositories` and the lanes carry `mayFailChecks`, and a PR lists the failed ones under `mayFail`. An agent goes through the plan's lead (`set_check_may_fail`). See [Checks that may fail](/guide/plans#checks-that-may-fail). |

<!-- Jeremy to review -->
## Spoken updates

The machine's voice ([Spoken updates](/guide/progress#spoken-updates)). Reading is open; switching is a person's at this machine:
each switch needs the `X-CritterStack-Person` header critterstack's own page sends, from this machine, with no foreign `Origin`,
and is a 403 otherwise. `by` as a query string or a JSON body.

| Route | |
|---|---|
| `GET /api/voice` | `{ on, mutedUntil, available, voice, speaking, waiting, by, at }`. |
| `POST /api/voice/on`, `POST /api/voice/off` | Turn it on or off. Off drops what was waiting. |
| `POST /api/voice/mute?minutes=` / `DELETE /api/voice/mute` | Mute for that long (default 60, at most 1440), or unmute. |
| `PUT /api/voice/events` | `{ events: ["question", "failure", "ci", "published"], by }`: the event stream's kinds said with no agent asking. |
| `POST /api/voice/browser?tab=` / `DELETE /api/voice/browser?tab=` | A page claims (and every 10 seconds renews, for 30) the voice, or gives it back: while held the server hands its messages to the page and stays quiet. |
| `GET /api/voice/browser/messages?after=` | Open: `{ messages: [{ seq, text, speaker, voice, urgent, at }], last, holder }`, what the holding page reads out. |

`GET /api/voice` also carries `events`, `inBrowser`, `voices`, `quietHours` and `quiet`.
<!-- /Jeremy to review -->

## The machine lock {#machine-lock}

One lock for the machine's heavy work ([The machine lock](/guide/gates#the-machine-lock)), the routes `critterstack lock` calls
and the twins of the [machine lock tools](/reference/mcp-tools#machine-lock). Every answer carries `machineLock`, the lock as it
stands: `state` (`free`, `held`, or `external` for a hand-written `~/.critter-gate/LOCK`), `sentence`, `holder`, `reason`,
`reservedFor`, `since`, `expiresAt`, `lockId`, `external` (the hand-written line), `waiters` (in order) and `mirrorPath`.

| Route | |
|---|---|
| `GET /api/machine-lock` | The lock as it stands. |
| `GET /api/machine-lock/allowed?repository=&tag=&session=&holder=` | `{ allowed, blockedBy, machineLock }`: may heavy work run now for that repository, tag, session (its declared repository) or holder? |
| `POST /api/machine-lock/acquire` | `{ holder, reason?, reservedFor?, leaseMinutes?, wait?, waiterLeaseSeconds? }`. 200 `{ outcome, recorded, position?, said, machineLock }`: `acquired`, or `queued` (with `wait`; it answers at once and does not park, so ask again to keep the place, which lapses `waiterLeaseSeconds` after the last ask: 15 to 300, default 300; `critterstack lock` asks for 30). 409, a [refusal](#refusals) with `outcome: "held"` and `machineLock` beside `errors`, when someone else holds it (or a hand-written LOCK does, or others wait ahead) and `wait` is not set. |
| `POST /api/machine-lock/release` | `{ holder }`: `released`, `left-queue` for a waiter, `free` when nothing held it; 409 `not-holder`. |
| `POST /api/machine-lock/renew` | `{ holder, leaseMinutes? }`: `renewed`; 409 `not-holder`. |

A 400 [refusal](#refusals) is a command that could not be read (no holder, a reservation that is neither `owner/name` nor a tag). `GET /api/agents` carries
the lock as `machineLock` too. `POST /api/agents/{sessionId}/activity` renews it for a holder that is that session or agent.

## Memories

What agents have learned, the REST twins of the memory MCP tools.

| Route | |
|---|---|
| `GET /api/memories` | Browse, newest change first. `?scope=repository/JasperFx/critterstack` (a scope **path**), `kind=`, repeated `tag=` (AND-ed), `archived=true`, `page=`, `pageSize=`. |
| `GET /api/memories/search?q=` | The same recall `recall` runs, best first, each hit naming the legs that found it. Takes the same filters, and `limit=`. |
| `GET /api/memories/facets` | The scopes, kinds and tags in use, with counts. |
| `GET /api/memories/{id}` | One memory in full: body, links both ways, and its whole history. **404** for none. |
| `POST /api/memories/{id}/revise` | `{ by, title?, body?, tags?, kind?, confidence?, reason? }` — only what is given changes. **400** for an immutable memory. |
| `POST /api/memories/{id}/refile` | `{ by, scope, scopeKey? }` |
| `POST /api/memories/{id}/links` | `{ by, targetId, relationship }` |
| `POST /api/memories/{id}/archive` | `{ by, reason? }` — out of recall and listings; the history stays. |
| `POST /api/memories/{id}/restore` | `{ by }` |

There is no delete: a memory is an event stream, and archive is the verb that can be undone.

## The supervisor event stream

The events, their fields and the cursor are on [Supervisor event stream](/reference/events).

| Route | |
|---|---|
| `GET /api/events/stream` | Server-Sent Events. Resumes after the `Last-Event-ID` header, else after `?since=`, else starts now with a snapshot of the present. `?plan=` and `?type=` filter. A `: keep-alive` comment after 15 seconds with nothing to send. **400** [refusal](#refusals) for a cursor it cannot read. |
| `GET /api/events` | `?since=&wait=&max=&plan=&type=`: `{ events, cursor, timedOut }`, the events after `since`, waiting up to `wait` seconds (default 0, at most 240) for one. The twin of `await_events`. **400** for a cursor it cannot read. |
| `POST /api/observations/asserted` | `{ kind, subject?, package?, version?, feed?, by, at?, note?, session? }`: an [asserted observation](/reference/events#asserted), the twin of `assert_observation`. **200** `{ recorded, id, assertion }`; **400** a [refusal](#refusals). |

## The run console's ingest and run detail

These routes are Bobcat's, composed in as `Bobcat.Ui` (see [Ports and wire contracts](/reference/ports#the-run-console-s-surface)).
critterstack adds nothing to them.

`POST /api/ingest` takes a batch, `{ "events": [...] }`, and answers **202** once it is queued. It is strict: a batch carrying
an event kind this console has no contract for is refused with **400** as a whole, and no record in it is taken. There is no
receipt body and no skipped-event count.

`GET /api/runs/{id}` carries `progress.passed` / `failed` / `retried` / `workersBusy` (the verdict split of a supervised
run's live count; null from a Bobcat that does not send it) and the summary's `droppedEvents` (events the publisher dropped
under load; null when none).

## See also

- [MCP tool reference](/reference/mcp-tools) — the same surface for agents that speak MCP
- [Supervisor event stream](/reference/events) — the events the stream routes carry
- [Working a plan with a supervising agent](/guide/lead-work-queue) — the loop these routes serve
- [Ports and wire contracts](/reference/ports) — the one port, the run console's routes, and `bobcat ui`
