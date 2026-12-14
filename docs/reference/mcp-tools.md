# MCP tool reference

critterstack serves **101 tools** over one streamable-HTTP MCP endpoint:

```
http://localhost:5525/api/mcp
```

Stateless, so every call is a self-contained request — a dropped connection costs nothing, and
several agents share one server with no sessions to keep straight.

## Conventions {#conventions}

- **Naming a plan and a node.** The plan tools (`get_plan`, `plan_status`, `get_node`, the authoring
  tools) name a plan `slug` and a node `id`. The work-loop tools (`next_ready_nodes`, `claim_node`,
  `report_node`, `release_node`, `ask_person`, the `await_*` tools) name them `plan` and `node`.
- **`agent`** is your identity, and every write takes it: it is recorded on what you assert, so pick
  one name and keep it.
- **`session`** is your Claude Code session id (`$CLAUDE_CODE_SESSION_ID`). Pass it when you claim:
  it is what links your claim to your session on the [agent roster](#agents), and a claim keeps it as you pass it.
  A lead names itself by it.
- **Every tool's full schema** comes from `tools/list`. A call that misses a required argument, or
  names one the tool does not take, is answered with what is missing and what the tool takes, so the
  next call can be right.
- **Refusals are results, not errors.** A tool that will not do something says why in a JSON object
  with an `error` (`{"error": "no repository 'JasperFx/x' — register it with register_repository first; …"}`).

The endpoint has no authentication. By default it answers this machine only; see
[Who can reach the server](/guide/configuration#who-can-reach-the-server).

## From a script {#cli}

A script, or a session with no critterstack MCP server registered, calls the same tools from the command line, one
stateless request each to the running server:

```bash
critterstack mcp list
critterstack mcp call plan_status '{"slug": "net11-train"}'
echo '{"plan": "net11-train"}' | critterstack mcp call next_ready_nodes -
```

`list` names each tool with the first sentence of its description (`--json` prints the schemas). `call` prints the
tool's answer, JSON written with its apostrophes and dashes as themselves, and exits 1 when the tool refused (an
answer with an `error`) or no server answered, 2 when the arguments are not a JSON object. `--url` names the server,
else `CRITTERSTACK_URL`, else `http://localhost:5525`. To wait on the event stream, see
[From a script](/reference/events#cli).

## Plans — 30 tools {#plans}

A plan is a cross-repository DAG. Nodes are GitHub issues, PRs, NuGet and npm publishes and consumes,
test-run gates, Event Modeling slices and reviews; edges are dependencies; status is **derived from
observation**, never asserted.

### Reading

| Tool | What it does |
|---|---|
| `list_plans` | Every active plan. Use the slug with `get_plan` / `plan_status`. |
| `get_plan` | One plan's full DAG — nodes, `depends_on` edges, and `dependencyOrder` (every node listed after everything it depends on). |
| `plan_status` | The live view: each node's derived status — `unrealized`, `unknown`, `missing`, `open`, `claimed`, `pr-open`, `abandoned`, `done`, `waiting`, `running`, `failed`, `mismatch`, `partial`, and `stale` for a gate that must be verified again, `findings` / `fixing` for a review. An issue or pr node carries `prs`: each pull request's number, URL, state, CI with the failing checks named and how each ended (`failedChecks`: `failure`, `cancelled`, `timed_out`, …), review decision and mergeability, what the card's PR line shows. Each node carries its `stance` and what a person owes it (`needs`), the plan its grouped `needs`, and each ready node nobody is on its `launch`: `next` when it is free to take, or what holds it (`machine-resource`, `exclusive`). |
| `get_node` | One node, zoomed in: the same view a person gets by clicking its card. Its `plan_status` entry under `node`, then `readiness` (why it is or is not ready, in words: `waiting on \`fix\``, `ready, and claude holds it`), its `brief`, `url`, the latest `claim` (agent, since, session, lease, live or not, steps), the `questions` asked on it, people's `notes`, a gate's `gateRuns`, the Bobcat `runs` tagged for it or its steps (with live progress for one in flight), its own `timeline` lines, `dependsOn` and `unblocks` (direct, across plans), and a `recall` of its repository's notes and the memories filed under the plan and that repository. `includeGitHub: true` answers `{ detail, gitHub }`, adding the issue's body, labels and recent comments, and each PR's description, diff stat and checks, a failing GitHub Actions job with the tail of its log; cached for a minute. Same view as [`GET /api/plans/{slug}/nodes/{id}`](/reference/rest-api#one-node). |
| `plan_history` | Every change ever made to a plan, oldest first: who, when, what. |
| `next_ready_nodes` | Ready work across every plan or one — dependencies all done, not itself done/missing/running. **Sorted by leverage** (how many nodes it unblocks). Each entry carries `claimedBy` when another agent holds it, and the node's `launch`, as `plan_status` has it: read it before you claim. A node kept for a person is left out. |

### Authoring

<!-- Jeremy to review -->
Every authoring tool that changes a plan (`create_plan`, `change_plan`, `declare_plan_resources`, `add_plan_node`,
`change_plan_node`, `remove_plan_node`, `link_plan_nodes`, `unlink_plan_nodes`, `bind_plan_node`, `archive_plan` and
`import_plan`) answers with a **short ack**, not the whole plan: `changed`, `eventsRecorded`, `warnings`, the plan's header
under `plan` (`slug`, `title`, `version`, `color`, `anchor`, `branch`, the node count as `nodes`, `repos`, `repoBranches`,
`resources`), the `nodes` the call touched in `get_plan`'s node shape (the node it named, even when nothing changed; every
node an import added or changed), and the ids it `removed`. Pass `includePlan: true` to have the whole plan back under `plan`,
as `get_plan` answers it. A refusal is unchanged: `{ error, errors }`. The REST twins still answer with the whole plan.
<!-- /Jeremy to review -->

| Tool | What it does |
|---|---|
| `create_plan` | An empty plan. Status derives from observation immediately. `repoBranches` names the branch each repository's consume pins are read from, alias or `org/name` → branch ([the branch a pin is read from](/guide/plans#repositories-and-the-branch-a-pin-is-read-from)). |
| `change_plan` | Title, anchor, repo aliases, `repoBranches` (replaced wholesale; `{}` clears them), and `branch`, the plan's integration branch, where its finished work is gathered before one PR to the default branch (`""` clears it). Omitted values keep their current value. |
| `declare_plan_resources` | The infrastructure a plan's nodes share and each one's capacity, `{ "postgres": 1 }`, replacing what the plan had. Nodes name what they hold with `uses`, for the sessions working the plan to read and honour. A resource still in use cannot be removed. Names in `machine` are the whole machine's: critterstack holds those itself across every plan and repository, refusing a claim while one is full, a running `critterstack gate exec` included. `heavy` needs no declaration: a node with `uses: [heavy]` runs one at a time on the machine. |
| `add_plan_node` | Kinds: `issue`, `pr`, `publish`, `consume`, `test-run-gate`, `slice`, `review`, `person`. An issue number is optional — unbound means `unrealized`. Refused with the reason when it would break the plan. Also takes the node's `brief` (Markdown instructions a session that takes the node reads with `get_node`), a gate's `steps` (`[{ id, title?, run?, cwd?, env?, timeout? }]`: `cwd` relative to the repository root, `env` a map that never sets `BOBCAT_RUN_TAG`, `timeout` a duration such as `20m` or `00:20:00`), its optional `repo` (the checkout its steps run in) and `reverify: on-branch-change` (the gate verifies the whole branch; critterstack watches no branch, so whoever works the plan runs it again, or a person asks with re-verify), a consume node's `branch` (where its pin is read, over the repo's declared branch), and the resources it `uses`. With `checkout` naming a local clone, a `dotnet test` step is checked against it and any problem comes back as `warnings`, never a refusal. `merge: merge-on-green` is refused here: only a person turns it on. `assignee: person` keeps a node for a person, `exclusive: machine` keeps the machine to itself while it is claimed, a local publish `rehearses` the real one, and a consume's `bumpedBy` names the node that moves its pin. |
| `change_plan_node` | Replaces a node **wholesale**; anything omitted is cleared. Use link/unlink for edges only. |
| `remove_plan_node` | Refused while others depend on it — dropping an edge is a decision, not a side effect. |
| `link_plan_nodes` | Add an edge. Refused if it would make a cycle. |
| `unlink_plan_nodes` | Remove an edge. |
| `bind_plan_node` | The materialize step: bind an unrealized node to the GitHub thing you just created. |
| `archive_plan` | Out of the active set; history stays. |
| `import_plan` | A whole plan as YAML (schema 1). **Diffs** into an existing plan, so re-importing the same document records nothing. Takes `checkout` for step warnings like `add_plan_node`, and refuses to move a node to `merge-on-green`. A node whose document says nothing about `merge` keeps the policy it has, so a person's merge-on-green survives a re-import; a warning names each node it kept. A parse error names the node it is in, and a one-line `brief` cut short at a ` #` comes back as a warning. |
| `export_plan` | One plan as a YAML document — the shape `import_plan` takes, so importing it back records nothing. |
| `plan_from_model` | Create or update a plan from the merged Event Model the server holds ([A plan from the model](/guide/event-model#a-plan-from-the-model)): a `slice` node per slice with its pattern and bound specs, edges from the model, a gate per module or chapter (each chapter gate with a `specs` step running its chapter's specs, when a spec run pushed its half of the model from a checkout on this machine), and a `review` node. A re-run diffs like `import_plan`: an unchanged model records nothing, and a node the model no longer derives stays when someone worked on it. A slice only derived from code that binds no specification gets no node unless `includeDerived` is true. Takes `slug`, `title`, `branch`, `gates` (`auto`, `module`, `chapter`), `model`, `repository`, `dryRun` and `includeDerived`, and answers what was `added`, `changed`, `removed` and `kept` (with why), the slices it `leftOut`, the gates that `needsStep` (each with its `id` and `why`), the `notes`, the `yaml` and `eventsAppended`. Starts no work. |

### Claims

| Tool | What it does |
|---|---|
| `agent_roster` | Every Claude Code session on the box, and every agent that [declared itself](#agents) on any box: running / idle / stopped (with cause), what each holds, and whether anyone is actually working. Each entry's `provenance` says whether its liveness was observed or only declared, and `activeAt` when it last did anything (its latest tool call, from memory). Same derivation as [`GET /api/agents`](/reference/rest-api#the-agent-roster). The whole board carries the [machine lock](#machine-lock) as `machineLock`. |
| `claim_node` | Claim or renew. A **lease** (default 30 minutes), so a dead session does not hold a node forever. Refused with the holder's name when taken, outright for a done node or a person's, and with the reason while a machine resource it uses is full or the machine is reserved for an exclusive node. A cloud agent passes `where: cloud` and its session's `link`. |
| `report_node` | Attach or replace your note and renew the lease. For decisions worth surfacing, not a transcript. A cloud agent says its session's `link` here once it knows it. On an issue node, `pr` (a number in the node's repository) links the pull request you opened, however its description is worded: GitHub attaches a PR to its issue only through a closing keyword, so a `Part of #n` PR is otherwise invisible to the plan. A linked PR is observed and shown on the card like a closing PR, and never closes the node (the issue does). The scope report (`leftOut`, `scopeDone`, `scopeTotal`) says what an issue asks for that you did not do: the node reads `partial` until a person accepts it. The answer says `prLinked`, or `prErrors` when it was refused. The REST twin takes `pr` in the same body. |
| `ask_person` | Ask a question about the node you hold, with optional short `options` and `needs` (`agent`: the plan's lead agent may answer; `person`: only a person may; left out, the lead while one is alive, else a person), and **park** until it is answered, at most about four minutes per call (`CritterStack:AskPersonParkSeconds`, default 240, under a client's tool timeout; your lease is renewed). `recommended` says what you go with if nobody answers, shown as your default. Returns `answered` with the answer, who gave it and `byLead`, or `pending` (`pending: true` with its `questionId`) when nobody has answered yet: call again with that `questionId` to keep waiting, and do not carry on with your recommendation meanwhile unless your question said you would. `unanswered` (recorded on the question, which stays open) only when you passed a `timeoutSeconds` shorter than the park limit. If you cannot wait, report where you stopped with `report_node` and end your run: the question stays open while your claim's lease holds. One open question at a time; it never changes the node's status. |
| `submit_review` | For the review node you hold: your findings on the integration branch, each `{ title, brief, severity?, steps? }`. For a red test-run gate you hold: your diagnosis, one finding per cause, each also with `cause` (product, test, environment, tooling, flaky, lane-clash; product needs `repository`), `repository?`, `fixKind?` (`person` for an environment) and `evidence?: { failingTests, step, framework, rerun }`; a person accepts one as an unbound issue (or a person step) the gate waits on. Findings are proposals — a person accepts (it becomes a fix node the review depends on), edits or rejects each one, and the review is done only when they have; an empty list still needs a person's sign-off. Submitting again replaces the undecided findings. |
| `declare_node_steps` | The steps you mean to take on a node you hold, `{ id, title, gate?, runTag? }`, so the agent view shows what is and is not complete. `gate` names a repository gate the step runs; `runTag` names the `BOBCAT_RUN_TAG` whose run is the step's **observed** evidence. Steps live and die with the claim. |
| `report_node_step` | Where one step stands: `pending` / `running` / `done` / `failed` / `skipped`, with a note and, for a gate, the exit code it returned. Reporting the current state again records nothing. |
| `release_node` | Status stays whatever observation says: finishing the work is proven by the issue closing, the version appearing, the suite passing. |
| `report_gate_result` | A test-run gate's result **in your own words**, for a suite that reports to no Bobcat monitor and could not be run through `critterstack gate exec`. Asserted, not observed: recorded and shown as yours, and it decides the gate only where a person allowed asserted results on it from the plan page. The answer says whether it `counts`. Prefer `critterstack gate exec`, which critterstack observes. |

::: warning Steps never move a node's status
A checklist is the agent's own word. It shows a person watching the roster how far along the work is,
and it is never a second, softer definition of done. A node is done when its evidence says so (the
issue closed, the version published, the specs green), even if every step reads `done` before then.
Where a step names a `runTag`, the run's verdict is shown **beside** the agent's state, never in
place of it.
:::

### Parking

| Tool | What it does |
|---|---|
| `await_dependencies` | Block until every dependency of a node is done. Returns `ready`, or `timeout` with what is still outstanding. |
| `await_package_version` | Block until a feed serves `>= minVersion`. **Queries the feed directly**, so it works for any package, not only ones a plan declares. |

Every `await_*` tool (these two, `await_memories`, `await_run_completion` and the lead's `await_questions`)
waits 240 seconds by default, under the time an MCP client commonly allows a tool call, and answers a
timeout rather than being cut off. On a timeout, call again.

## Agents — 4 tools {#agents}

How an agent gets onto the roster when critterstack cannot see it: an agent on **another machine**, or a
non-Claude agent on this one. The session files are local by construction, so for those a push
is the only way in. A declaration is **asserted** and labelled as such, and it is a **lease**, so
an agent that stops declaring ages off the roster as `lapsed` rather than lingering.

| Tool | What it does |
|---|---|
| `declare_agent` | Put yourself on the roster: session id (`$CLAUDE_CODE_SESSION_ID` for Claude Code, so it joins the session and its claims), host, cwd, repository, intent and activity. Lease default 10 minutes, max 60. A live session id another agent declared is refused with the holder's name. |
| `report_activity` | Say what you are doing now, and renew. An unchanged report in the first half of the lease records nothing, so heartbeating is cheap. It renews the [machine lock](#machine-lock) too, when you hold it. |
| `depart_agent` | Leave in an orderly way: reads as `departed`, not `lapsed`. Does not release your claims. |
| `session_journal` | What a session did, oldest first: starts and ends (and why), commits and pull requests (from hooks), the nodes it claimed with its notes, the decisions it recorded, its runs — each saying where it came from. Read it before picking up a node another session held. |

::: warning A declaration never overrides an observation
Where the box also observes the session, the observation wins on liveness, both ways: a
declaration can't keep a session the probe found stopped alive, and a lapsed declaration can't
stop one the probe sees running. The declaration adds only intent and activity.
:::

## Progress — 5 tools {#progress}

The steps of what you are doing, declared up front and reported through, so the person and a supervising agent see "PushGate
6/19 · EventStoreExplorerTests 37/120" while it runs. The same model and answers as the HTTP routes and the
`critterstack progress` command; see the [progress wire contract](/reference/progress). A progress describes: it never decides a
node, a gate or a merge.

| Tool | What it does |
|---|---|
| `start_progress` | Start one: a `name`, its `steps` in order (`{ id, title?, runTag?, steps? }`, nested as deep as needed), and `session`, `plan` + `node`, `repository`, `by`. Give an `id` to be able to start again safely; left out, one is minted. A step with a `runTag` follows the Bobcat run under that tag on its own. |
| `add_progress_steps` | Add steps after the start, under `parent` or at the top level. A step id it already has is left as it is. |
| `report_progress` | A step's state (`queued`, `running`, `done`, `failed`, `skipped`), how far it is inside (`done`, `total`, `unit`; `unknownTotal` for a moving bar), a `note` or `exitCode`, and/or a `message` (`speak` asks that it be read aloud by the machine's one voice queue while a person has the voice on; never run `say` yourself). A step it does not have is added. A report that changes nothing records nothing. |
| `finish_progress` | `done`, `failed` or `cancelled` (left out: `failed` when a step failed, else `done`). It takes no reports after. |
| `get_progress` | One progress by `id`, or the list, newest report first, by `session`, `plan` and `node`, `repository` and `state` (`open`, `finished` or `all`; by default the open ones and those finished within the hour). |

## Leading a plan — 5 tools {#leads}

A plan is usually worked through a supervising agent session, together with a person. These make that role
explicit: the **lead** is the first responder for its workers' `ask_person` questions marked `agent`, and escalates
the rest. critterstack records the lead and routes to it; it never depends on it. See
[Working a plan with a supervising agent](/guide/lead-work-queue).

| Tool | What it does |
|---|---|
| `lead_plan` | Take the lead of a plan with your session id. Workers' questions marked for an agent then come to you first, and you may relay a decision the person made in your conversation. Refused while another lead is alive (seen alive by the session probe, or heard from within ten minutes); a person can clear a lead from the plan page. The answer says what to do next: park on `await_questions`. |
| `release_plan_lead` | Step down. The plan's questions go to the person from then on. |
| `await_questions` | As the lead, **park** until a worker's question you may answer is open, and return them all. Parking here is what keeps you alive: a lead neither seen alive by the session probe nor heard from for ten minutes is routed nothing, and its questions go to the person. |
| `answer_question` | As the plan's live lead, answer a question marked `agent`, by its `questionId`. The parked worker wakes with your answer, recorded as the lead's. A question marked `person` is refused: only a person answers it. |
| `escalate_question` | As the lead, hand a question to the person, with why: it is theirs from then on, on the strip and the needs panel. |

::: warning The lead is an agent, and holds none of a person's checkpoints of its own
A question marked `person` is never answerable over MCP, by the lead or anyone. The merge policy and the
person's other controls are the person's: the lead may only [relay](#relay) a decision the person made, recorded as
theirs. Clearing the lead and purging a plan have no MCP twin at all. And the lead is alive while the session probe
sees its session alive (running, idle, or waiting on a prompt), or, where no probe here sees it (another machine, the
cloud), while it keeps calling (`lead_plan`, `await_questions`, an answer, an escalation, a relay) within ten minutes. A
lead that is not alive never leaves a question unrouted, since every question it held is the person's at once, and no
relay is accepted from it.
:::

## Relaying a person's decision — 13 tools {#relay}

Every control the plan page keeps for a person has an MCP twin that **only the plan's live lead** may call:
the session that took `lead_plan`, while it is alive: the session probe sees it running, idle or awaiting input, or,
where no probe here sees it, it was heard from within ten minutes. So a lead that waited on something else for
longer is refused: call `lead_plan` right before relaying (from the lead's own session it renews the lead and records
nothing) and relay in the same burst.
The lead relays what the person decided in its conversation; it holds no checkpoint of its own. Each takes
`agent` and `session` (the lead's) and `relayFor` (the person, as they would sign it), sends the very command the
REST endpoint sends, and records the person as `by` and the lead as `relayedBy` on the event. The plan's
Activity names both ("merge policy now merge-on-green, relayed by net11-lead · Jeremy D. Miller").

Refused, each with a test named for it: an agent that is not the plan's lead, a lead not heard from lately (or whose session the probe sees gone), a
`relayFor` that is missing or names the lead itself, and a decision about a node the lead holds a claim on (a
worker still cannot decide for its own node). A repository's controls are relayed only for a repository
the plan works in.

| Tool | What it does |
|---|---|
| `set_merge_policy` | How an issue, pr or consume node's PR lands: `manual-review` (a person merges) or `merge-on-green` (it may be merged with no review once critterstack observes its CI green). critterstack merges nothing. |
| `accept_partial` | Accept a node's reported partial work as enough, or `sendBack` an acceptance. |
| `mark_person_node_done` | Mark a person's node done, or `undo` it. Refused for any other node. |
| `reverify_gate` | Ask for a done test-run gate to be verified again: a pass from before now stops counting, and the gate is ready to run again. |
| `accept_stale_gate_pass` | Accept a gate's stale pass (one on a dirty tree) as it stands, or `withdraw` that. A newer run replaces it. |
| `allow_asserted_results` | Let a test-run gate be decided by an asserted result, or `withdraw` that. |
| `propose_base_fix` | Add the fix node for a default branch a node's merge turned red: an unbound issue node, linked ahead of the nodes whose open PRs are red only because of it. A person files and binds its issue; answers the existing fix if there is one. |
| `add_person_note` | A person's note on the plan or a node. |
| `decide_review` | `accept` or `reject` a review finding, or `sign-off` a review that found nothing. A red test-run gate's findings are decided the same way: an accepted one becomes an unbound issue (or a person node for an environment) the gate waits on. |
| `set_repository_ci` | Turn a repository's CI off on purpose, with a reason, or back on. It removes the wait, never the review. |
| `set_gate_stand_in` | Let a repository's declared commit or push gate stand in for CI for a merge-on-green PR, or take that back. A new command or checkout on the gate clears it. |
| `set_check_may_cancel` | <!-- Jeremy to review --> Say a repository's CI `check` may end cancelled or timed out without blocking a merge, or take that back (`mayCancel: false`): a job cancelled at its workflow's time cap on a suite the change does not touch. `*` is a wildcard (`test (*)`). With every failed check on a PR one of these, its CI reads passed: on the card, for merge-on-green and as `checks-passed` on the event stream. A check that failed still fails. <!-- /Jeremy to review --> |
| `set_check_may_fail` | Say a repository's CI `check` may FAIL, with any ending, without blocking a merge, or take that back (`mayFail: false`): a `continue-on-error` job expected to end red, such as Marten's `ready-to-run (runtime-async watch)`. `*` is a wildcard. With every failed check on a PR one of these (or one that may be cancelled), its CI reads passed: on the card, for merge-on-green and as `checks-passed` on the event stream; the PR still lists the check under `mayFail`. Such a check never turns the default branch red either. |

## Repositories — 16 tools {#repositories}

The cross-plan knowledge base. Check here before asking a question a previous session answered.

| Tool | What it does |
|---|---|
| `list_repositories` | Every repository: slug, what it publishes and consumes, CI workflows, dependencies, note count. |
| `get_repository` | One in full, including **every markdown note with who wrote it and when**. |
| `register_repository` | Slug is `owner/name` — the same shape issue refs use. |
| `describe_repository` | Description or default branch. |
| `declare_repository_package` | This repository publishes or consumes a package — the cross-repo edge planning runs on. Re-declaring a known fact is a no-op. |
| `retract_repository_package` | Removes it from publishes and consumes both. |
| `declare_repository_ci` | A gating check name — the expected-check list PR status is read against. |
| `declare_repository_merge_method` | <!-- Jeremy to review --> How critterstack merges this repository's PRs when an agent asks it to (`request_merge`): `merge` (a merge commit, the default), `squash` or `rebase`, as `gh pr merge` takes them. <!-- /Jeremy to review --> |
| `retract_repository_ci` | |
| `declare_repository_pack` | How the repository packs its NuGet packages to a local folder feed: a command with `{version}` and `{feed}`, such as `./build.sh Pack --version {version} --feed {feed}`. A publish node on a folder feed carries it, filled with the next `-local.N` version and the feed folder, so the next pack is one command. Re-declaring replaces it; no person's OK is needed. |
| `declare_repository_gate` | A repository-specific **gate**: a build target an agent runs before committing or pushing, like CritterWatch's `./build.sh CommitGate`, with what it is made of. Not a test run and not a CI workflow. critterstack records it and **never runs it**. With a `role`, it is run on a node's work: a commit gate through `critterstack gate run`, proved on the commit it ran on. Only a person lets a gate stand in for CI, and changing its command takes that back. Re-declaring by name replaces it. |
| `retract_repository_gate` | |
| `declare_repository_dependency` | Repository-to-repository, independent of any one package edge. Say why in `reason`. |
| `retract_repository_dependency` | |
| `add_repository_note` | A gotcha, a convention, a decision. Append-only, recorded with who and when. |
| `archive_repository` | Out of the active set. The stream — and every note — stays. |

## Memory — 10 tools {#memory}

What one session learned, the next one recalls.

| Tool | What it does |
|---|---|
| `recall` | Free-text search, best match first. **Call it before starting a node**, and before asking something a previous agent may already have answered. |
| `get_memory` | One in full — and, when asked, every version from its stream with who changed it and why. |
| `list_memories` | Browse without a search term: filter by scope, kind, tags; newest change first, paged. |
| `record_memory` | What the next session should know. **Not a progress note** — that is `report_node`, and it is about the node you hold right now. |
| `revise_memory` | Only what you pass changes; earlier versions stay on the history. |
| `refile_memory` | Move to another scope — session → repository, once it turns out to be about the repository. |
| `link_memories` | A typed edge: `example-of`, `supersedes`, `explains`, `contradicts`. Recorded on the first, readable from both. |
| `archive_memory` | Hidden from recall and listings; history stays. |
| `restore_memory` | Back into recall and listings. |
| `await_memories` | Block until a memory is recorded or changed in a scope — how an agent hears what another session just learned, without calling `recall` in a loop. |

Recall is a full-text search over title, tags and body: every word must match, a word also matches
the start of a longer one, and the best match comes first.

## Merging when green — 2 tools {#merging}

<!-- Jeremy to review -->
critterstack merges a pull request only when an agent asks it to, and only for a node a person set to `merge-on-green`
([Merge when green](/guide/people#merge-when-green)).

| Tool | What it does |
|---|---|
| `request_merge` | Ask critterstack to merge a node's PR once it is green: `plan`, `node`, `agent`, your `session`, and `pr` when the node has more than one open PR. Refused for a node not set to merge-on-green. It merges when every check on the head is green (a check its repository lets be cancelled counts), the PR is mergeable and not a draft, nobody asked for changes, every dependency is done and no upstream PR in the merge order is open; then it merges exactly that head with the repository's method through `gh pr merge`, as this machine's user. A new push does not cancel the request. Anything it cannot get past stops the request (`refused`, with the reason, and a `merge-refused` need for a person); it never retries. Answers `{ recorded, mergeRequest }`: `state` (`waiting`, `merging`, `merged`, `refused`, `withdrawn`), `why` (what a waiting request waits for), `reason`, `pr`, `head`, `method`. Asking again for an open request records nothing. |
| `withdraw_merge_request` | Take a request back before it merges. Refused while the merge is running. |
<!-- /Jeremy to review -->

## The machine lock — 5 tools {#machine-lock}

One lock for the whole machine, for heavy work: a whole-solution build, a long suite, a release. It replaces the
`~/.critter-gate/LOCK` file convention and keeps that file working: while the lock is held the file carries one line
saying who holds it, and it is deleted on release or expiry. A LOCK someone wrote by hand is never deleted, and holds
the machine until it is gone. The same lock is `critterstack lock` from a script ([CLI](/reference/cli#critterstack-lock))
and `/api/machine-lock` over REST.

| Tool | What it does |
|---|---|
| `acquire_machine_lock` | Take it: `holder` (your session id or agent name), `reason`, `reservedFor` (repositories `owner/name` and free tags whose agents may still run heavy work while you hold it), `leaseMinutes` (default 30, max 240). Held by someone else: answers `held` with who, or with `wait: true` joins a first-come queue and parks until it is yours (at most 240 seconds a call; `queued` with your `position`, so call again to keep your place, which lapses 5 minutes after your last call). Taking it again as its holder updates the reason, reservation and lease. |
| `release_machine_lock` | Release it, as its holder; the first waiter takes it next. A waiter calling it gives up its place. Releasing a lock nobody holds records nothing. |
| `renew_machine_lock` | Renew the lease, as its holder (by the lease it was taken with, or `leaseMinutes`). A renewal in the first half of the lease records nothing. `report_activity` renews it too, for a holder that is that session or agent. A lease that runs out frees the lock on its own, and records `MachineLockExpired`. |
| `machine_lock_status` | `state` (`free`, `held`, or `external` for a hand-written LOCK), holder, reason, reservation, since, lease expiry, the LOCK file's path, and who waits, in order. |
| `await_machine_lock` | Block until heavy work is allowed for you, without taking the lock: free, yours, or reserved for your `repository` or `tag` (answers at once). `session` reads the repository your `declare_agent` declared. At most 240 seconds a call; `allowed`, or `timeout` with `blockedBy`. |

A test-run gate that uses `heavy` honours the lock: `critterstack gate exec` waits while someone else holds it, and goes
ahead for the holder's own session, for a command run under `critterstack lock acquire -- …`, and for a gate whose
repository, plan or `plan/node` the reservation names.

## The supervisor event stream — 2 tools {#events}

What happens across the plans and the monitors, as one stream with a cursor: activity (CI red or green, a PR opened,
pushed or merged, a version on its feed, a sweep throttled, a claim stalled) and needs as they appear and clear. Every
event carries the repository, PR or package, the commit or version, and the plan nodes it affects. The events, their
fields and the cursor are on [Supervisor event stream](/reference/events).

| Tool | What it does |
|---|---|
| `await_events` | Block until something happens after `since` (the `cursor` your last call returned, or an event's `id`), at most 240 seconds, and answer `{ events, cursor, timedOut }`. With no `since`: a snapshot of the present (the open needs, each open PR's check counts, runs in flight) and a cursor. `plan` keeps one plan's events (and those about no node), `type` only `activity` or only `need`, `max` caps the answer (100, at most 500). Ephemeral events (check counts, run progress, session activity) are never replayed after a server restart: a snapshot stands in for them. |
| `assert_observation` | Record a fact the monitors have not seen yet: `pr-merged` or `issue-closed` (`subject`: `owner/name#n`), or `package-published` (`package`, `version`, `feed`), with `by`, and `at`, `note` and `session` if you have them. Recorded as asserted; the nodes waiting on it advance at once and list it under `asserted`. The next sweep that reads the subject confirms it, or contradicts it (after 30 seconds for GitHub, 15 minutes for a feed), and a contradicted one stops counting. Asserting the same pending fact again records nothing. |

The stream reports; the supervisor acts through the tools above, as any session does.

## Runs and evidence — 9 tools {#runs}

These read the runs critterstack's run console holds: every run published to 5525, where Bobcat publishers send by
default. A suite publishing to another address is invisible to them; see [Runs and evidence](/guide/run-board).

| Tool | What it does |
|---|---|
| `list_runs` | Every run: running, finished, and **orphaned** (rehydrated from an archive after its publisher died). Newest first. |
| `run_status` | Per-scenario outcomes, the executing scenario's live steps, retry activity — and for a supervised run the worker lanes, recycles, faults, stalls and progress. |
| `failing_tests` | Failed and aborted scenarios with error messages and failing steps. Each failing step carries its `failedCells` (named expected/actual pairs) and its `exception` (type and filtered frames) when the publisher sent them. An empty list means nothing has failed **so far** — check `run_status` for whether it is done. |
| `flaky_ledger` | Scenarios that passed only after retrying. Green builds hiding real instability; spans every known run unless narrowed. |
| `await_run_completion` | Block until a suite settles. Returns `finished`, `orphaned` or `timeout` with the final summary. |
| `export_run` | `ctrf` (rich — retries, flakiness, steps) or `junit` (lossy, for CI ingestion). |
| `event_model` | Every slice with its command, handler, aggregates, emitted events, read models, messages and bound specifications. Empty until a producer pushes one. |
| `slice_coverage` | What is untested per slice, and the two gaps are kept apart because they imply different actions: **`no-spec`** (nothing bound — scaffold scenarios) and **`no-evidence`** (bound, but no run has exercised it). |
| `failing_spec` | Everything `failing_tests` summarizes away: every step of the final attempt with status, duration and error, its cells (green ones too — a wrong sum must not hide a right product), logs, diagnostics and exception with filtered frames, plus prior attempts. This is the input for writing the code a red spec describes. |

::: tip
With several publishers active, a no-`runId` `await_run_completion` latches whichever run
is in flight — which may be another session's supervisor worker. Pass the `runId` from
`list_runs`.
:::

## See also

- [An agent's first session](/guide/first-agent) — these tools in the order a session uses them
- [Working a plan with a supervising agent](/guide/lead-work-queue) — the lead and relay tools in use
- [Supervisor event stream](/reference/events) — the events `await_events` returns, and the cursor
- [REST API](/reference/rest-api) — the same surface for a client that has no MCP
- [Ports and wire contracts](/reference/ports) — the one port, and the run console's wire on it
