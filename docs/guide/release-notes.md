# Release notes

What changed in each release that a person or an agent using critterstack would notice. The GitHub releases at
<https://github.com/JasperFx/critterstack/releases> carry the same notes.

<!-- Jeremy to review: for 1.0 these want rewriting as 1.0 notes (the docs audit's S5): lead with what critterstack 1.0 does
(the "What it does" and "The surface" blocks below are most of it), keep one dependency line, the current set, and move the
per-issue history of builds nobody outside received into the GitHub release body or drop it. -->

## Unreleased

- **The wire format of every refusal changed: one error body** (critterstack#90). Every 4xx is now a ProblemDetails
  (`application/problem+json`) with the reasons in an `errors` member, where there were six shapes before (`{ errors }`,
  `{ error }`, `{ error, errors }`, the progress routes' `{ v, error, errors }`, a bare ProblemDetails, an empty 404). A client
  that read `errors` keeps working; one that read `error` reads `errors` (or `detail`). A claim's 409 keeps `claimed`, `heldBy`,
  `heldUntil`, `held` and `reason` beside `errors`, a progress refusal keeps `v`, a declaration's 409 keeps `heldBy` and
  `heldUntil`, the machine lock's 409 keeps `outcome` and `machineLock`, and `POST /api/plans/from-model`'s 400 is a refusal
  with `slug`, `model` and `notes` where it was the full result. Wolverine's own 400s (a body that is not JSON, a query value that does not parse) and every 404 carry `errors` too.
  The web UI, the command line and `critterstack mcp` read the one shape. See [Refusals](/reference/rest-api#refusals).
- **Bad query values are a 400, not a silent default** (critterstack#89). Query values are bound as typed parameters, so
  `?wait=abc` on `/api/events`, `?archived=maybe` on the memories or `?minutes=x` on the voice's mute answer 400 where they
  used to run with a default. A person's controls take `by` and `reason` from the query string or a JSON body as before, but
  a body that is not JSON is now a 400 rather than ignored. `POST /api/agents/hooks` answers `{ appended }` every time.
  `GET /api/events/stream` is written by Wolverine's own Server-Sent Events writer with its keep-alive: the same frames, with
  `retry: 3000` on the first one rather than ahead of it. WolverineFx 7.2.0, Bobcat 1.5.2, Fisher 2.1.0 and JasperFx 3.32.1.
- **Every person-only route asks for a person at this machine** (critterstack#91). The REST twins of the controls a plan's lead
  relays over MCP now need what the voice and may-cancel switches already did: critterstack's own page's `X-CritterStack-Person`
  header, from this machine, with no foreign `Origin`. That is allow-asserted, the merge policy, accept-partial, done,
  re-verify, accept-stale, CI off, a gate standing in for CI, a review's decisions (accept, reject, sign-off), clearing a plan's lead,
  may-cancel, may-fail and the voice's switches. Anything else gets a **403** before the route reads its body, so an agent with
  `curl` can no longer make a person's decision under a `by` it chose itself. Agents go through the plan's lead, as before. A
  script that called one of these routes must send the header (or ask the lead).
- **Checks that may fail** (critterstack#88). A person (the Repositories page's **may fail:**, or
  `POST /api/repositories/{owner}/{name}/may-fail?check=`) or the plan's lead (`set_check_may_fail`) says a check may end red, any
  way at all, without blocking a merge: a `continue-on-error` job such as Marten's `ready-to-run (runtime-async watch)`. When
  every failed check on a PR is one of these (or one that may be cancelled), its CI reads passed, so `request_merge` merges it
  on green, and the PR still lists the check under `mayFail`. Nor does such a check turn the default branch red or name a
  merge as the one that broke it. `GET /api/repositories` and the lanes carry `mayFailChecks`.

## critterstack 1.0.0

**critterstack 1.0, the first stable release.** The package and the command are `critterstack`
(`dotnet tool install -g critterstack`, with no `--prerelease`), and it needs the .NET 11 runtime. 1.0.0-alpha.1
(2026-12-10) was the first version on nuget.org; it was to be 0.5.0, which never shipped. The list just below is what changed
since 1.0.0-alpha.1; the rest of this section is what 1.0.0-alpha.1 brought, and all of it holds for 1.0.0.

**Since 1.0.0-alpha.1:**

- **A package README on nuget.org.** The package page shows `README.nuget.md`: what critterstack is, its requirements,
  installing, updating and uninstalling the tool, the first commands, and links to the docs.
- **Screenshots in the docs.** The guide shows the ready board, a plan's graph, a gate zoomed in, the ⚑ queue and its
  chat, the Agents, Timeline, Repositories, Runs and Memories pages, and the Event Model with its halves and warnings.
  `build/screenshots/shoot.sh` retakes them from a throwaway server seeded with a demo plan over public repositories.
- **Stable install instructions.** The README, the package README and the docs install with
  `dotnet tool install -g critterstack`, and `critterstack setup` no longer calls the version a preview.

**.NET 11 only** (critterstack#77). The package carries a net11.0 build, so the tool needs the .NET 11 runtime. The HTTP routes
that answer 200 / 400 / 404 / 409 return C# unions, which Wolverine writes one response per case; their bodies are the
ones they were, and each route's metadata now names every status it answers with its body type.

**Unique short flags** (critterstack#80). `critterstack setup --uninstall` and `critterstack db-compact --adopt-rebuilt` are
long-only: `-u` is `setup --url`, and `-a` is the host's `--applicationName`.
Its data folder is `~/.critterstack`, its settings are the `CritterStack:*` keys (`CritterStack__X` in the environment) and the
`CRITTERSTACK_*` variables, and `critterstack setup` writes its MCP server into `.mcp.json` as `critterstack`.

**One name throughout, and a store written under the earlier one moves once** (critterstack#72). critterstack began as
the snapshot of an earlier, private tool, and kept that tool's names inside the code and the store until now: the
namespaces and assemblies (`CritterStack.*`, `CritterStack.dll`), the solution (`critterstack.slnx`), the store's tables
(`critterstack_…`), its file (`~/.critterstack/coordination/critterstack.db`), the live subscription, the anonymous actor
(`critterstack-ui`) and the base-fix marker (`critterstack-base-red:`) all carry critterstack's name. The first server start (or
`critterstack db-compact`) that finds a store the earlier tool wrote beside `critterstack.db` copies it under the new names,
says so, and leaves the earlier file exactly as it was as a backup; a copy that cannot finish starts nothing and changes
nothing. The Event Model halves stored under the earlier model name are taken out of the console once; the server
publishes its own half again at start-up, and a spec run brings its half back under `critterstack`. The earlier tool's setting names, variables, page header and folder move are no longer read.

**One port, 5525, and Bobcat's run console in it.** critterstack composes Bobcat's run console (the `Bobcat.Ui`
package) instead of carrying its own copy, and binds `http://localhost:5525`, the address every Bobcat publisher sends
to: runs arrive with no configuration, every `bobcat ui` route and page is served, and the run board, a run, a
specification and a runner are in critterstack's top bar, in its colours. 5526 and the run receiver on 5527 are retired,
with `CritterStack:RunReceiverUrl`, `CRITTERSTACK_RUN_RECEIVER_URL`, setup's `--receiver-url` and the monitor list
`critterstack gate exec` used to build. A `bobcat ui` started after critterstack stands aside; one already on 5525 makes
critterstack say so and not start. See [Ports and wire contracts](/reference/ports).

**Who ran a run, and a run that ran nothing** (Bobcat 1.2.9, bobcat#906). The run console names the agent session that
started a run as the Agents page does and links to its page. A finished run that ran no tests reads amber, "no tests ran",
never green, on the run board and wherever critterstack lists a run.

**A run that ran no tests never passes a gate** (critterstack#59). A Bobcat run that finished green with nothing passed,
failed, passed on retry or indeterminate proves nothing: under the gate's own tag, a step's tag or a unit's, the gate or the step
stays not done and says "no tests ran", ready to run again. A red exit code still fails it.

**A PR is a person's merge only once it is ready for review** (critterstack#61, #63). An open PR asks you to review and merge
only when it is not a draft, has no conflicts and its CI is not failing; before that its card reads stuck on the agent side, and
the needs panel, ⚑, the Ready page and the event stream all agree. An issue waiting on its PR is never `ready`. The Ready page lists
your steps once, under Needs a human, gives open PRs a **Merging** group of their own, leads a PR closing several issues with the
PR's own title, and says "unblocks N steps" everywhere. A merge is never ordered after its own PR.

**A PR is said once on a card** (critterstack#64). A card's PR line carries the PR's number, state, CI, mergeability and whose move it
is, with the merge order beneath it only when there is one; the plan's Table names a failing check in one line, with the rest in its
tip. A card whose GitHub title is its own title says it once, and the Ready page's plan chips read `14 ready · 16/33 done`.

**The Agents page reads at a glance** (critterstack#65). Each group of live sessions has a heading with its count, each row says its time
once (the exact moment in its tip), a suite that passed again and again is one line (`CritterStack.ProjectedSpecs ×3 · last passed 3m ago`,
also on the Repositories page), and a contested worktree names its sessions, linked to their pages.

**An agent's last line** (critterstack#66). The Agents page and a session's page say what the agent last said, read from its
transcript's tail: `said 4m ago: Batch 8 is pushed…`, the whole line in its tip. It is kept in memory, never stored, and decides
nothing.

**The Timeline reads the way runs went** (critterstack#67). The ◉ / ✎ mark only says observed or asserted, in grey, and each line
colours its outcome word: red failed, blue running, amber no tests ran, green passed. A session's runs that follow one another are
one line (`CritterWatch Work ran 14 suites: 13 passed, McpTests failed`) that opens to the suites, and a session critterstack never saw
reads "unknown session", its id in the tip.

**The run console's bar** (critterstack#70). The Memories tab stays hidden there while there are no memories, a run's page names
the session that started it as the Agents page does (its id in the tip), the bar scrolls inside itself rather than widening the page,
and a long spec name wraps.

**critterstack's own Event Model** (critterstack#71). At start-up critterstack publishes its own half of its model (its handlers,
events and aggregates) to its own console, so the Event Model page shows critterstack's slices with their commands, events and
views, not only what its spec run pushed. A half that has not changed is not written again.

**Every status indicator says what it means** (critterstack#68). Every dot, badge, chip, pill and coloured word that stands for a
state, on every page and on the run console's bar, has a tooltip on hover and on keyboard focus saying what the state is and, where it
isn't obvious, why.

**The third UI review** (critterstack#74). Every page says it is loading until its first answer, so an empty state means an answer that
really was empty, and the connection dot stays neutral until the hub has had its chance. An agent's last line reads as plain text.
The Timeline's folded run line is a left-aligned disclosure without the session's name, and an "opened" PR line names the PR. The
Repositories page leads each item with its title, puts a dot only between two things and folds a suite's repeated runs of any
outcome but a failure. The plan's Table heads its first group by what is in it, and the lens counter says how many cards before one
is chosen. critterstack's own Event Model half leaves out Bobcat.Ui's slices, which are Bobcat's.

**Archive from the Plans page, a pill opens its band, and the Timeline in plan colours** (critterstack#76). Each plan on the Plans
page, card or table row, has **Archive**, which asks first in a dialog naming the plan, what archiving does, and the active plans
that depend on it or the agents holding its nodes. A repository pill opens the plan at that repository's band
(`/plans/{slug}?repository=owner/name`), briefly ringed. The Timeline marks each line with its plan's colour, a stripe whose tip
names the plan and the node and which opens the node, with a legend of the plans' colours above the list; the plan/node column is
gone. Its plan filter lists every active plan, and keeps the lines tied to it: those on its nodes, runs tagged for them, its
progress, and a session's lines while it holds a claim in the plan or leads it. `GET /api/timeline` lines carry `plans`.

**Finished runs settle** (critterstack#60, bobcat#886). A finished run quiet for `Monitor:SettleSeconds` (30 by default) keeps
only its counts and each spec's verdict in memory, and its detail is read back from its archive when a page, an export or an MCP
tool asks for it, so a busy box no longer holds every finished run's steps. Nothing a page or a tool says changes.

**A node's runs beside its agent's activity** (critterstack#16). The node view lists every Bobcat run tagged for the node, one
of its gate steps or a step its holder declared, with a live bar and a link to the run, beside the claim's lease, steps and
reports; the plan's Activity carries the claim's steps and each run's start and finish, with the live count while it runs
and a **runs** filter; and a run starting, moving or finishing for a node is pushed to the page as activity on that node.

**The Event Model import moves here** (critterstack#6). `critterstack import-event-model` is `bobcat import-event-model`
with the same flags and `--json` callout codes, and `critterstack model import <board> --project <app>` runs the import,
then the application's own `write-specs` and `scaffold`, stopping at the first that fails. See
[Importing a board](/guide/event-model#importing-a-board).

**A plan from the Event Model** (critterstack#7). `critterstack model plan` (and `POST /api/plans/from-model`,
`plan_from_model`) makes a plan from the merged Event Model the server holds: a slice node per slice with its pattern and
bound specs, edges from the model, a test-run gate per module or chapter and a review node. Run again after the board
changes, it diffs the plan, and never takes out a node someone worked on. See
[A plan from the model](/guide/event-model#a-plan-from-the-model).

**A plan from the model leaves out slices only the code derives** (critterstack#23). A slice nobody declared that binds
no specification, such as a `GET` route, an inline snapshot or a cross-chapter trigger event, gets no node, so no gate
and no review waits on a node that can never be done. The run lists what it left out (`leftOut` in JSON), and
`--include-derived` (`includeDerived`) makes the nodes as before. A re-run takes such a node out of a plan made earlier
unless someone worked on it. See [Slices only the code derives](/guide/event-model#slices-only-the-code-derives).

**A plan from the model gives each chapter gate its test step** (critterstack#28). When the specs have run with
critterstack listening, `model plan` finds the spec project behind the spec run's half of the model in its checkout and
writes each chapter gate a `specs` step, `dotnet test --project CritterCrush.Specs --filter-namespace
CritterCrush.Specs.BookingAppointments`, with the gate's `repo:` the repository it ran in, so `critterstack gate run`
proves the gate with nothing declared by hand. A gate it cannot write a step for keeps its brief and is listed, with why
(`needsStep` in JSON). A step already on a gate, yours or an earlier run's, is never replaced. See
[Each gate's test step](/guide/event-model#each-gate-s-test-step).

**The supervisor event stream** (critterstack#8). One log with a cursor of what happens across the plans and the
monitors: CI going red or green, PRs opened, pushed, merged or conflicting, a default branch turning red, versions
on their feeds, pins moving, the GitHub sweep throttled and when it resets, node status, claims stalling, sessions
blocked on a prompt, and the needs as they appear and clear, each with the repository, PR or package, commit or
version and plan nodes to act on. Read as Server-Sent Events (`GET /api/events/stream`, resuming with
`Last-Event-ID`), as a long poll (`GET /api/events`), or over MCP with `await_events`, which waits at most 240 seconds.
Facts kept only in memory (check counts, run progress, session activity) go out as ephemeral events, and a reader
that missed them gets a snapshot of the present. `assert_observation` (and `POST /api/observations/asserted`) records a
fact the monitors have not seen yet, which advances the waiting node and is confirmed or contradicted by the next
sweep. See [Supervisor event stream](/reference/events).

**An asserted package version is on the publish it finishes** (critterstack#24). A `package-published` assertion shows only
on the publish nodes its version would finish (their `version:`, or a `bump` above their baseline), not on every publish of
the package, and two versions asserted for one package are both laid over the feed. The `assertion-recorded`,
`-confirmed` and `-contradicted` events name the same nodes whatever the verdict, so a confirmation says which node it was
about.

**A plan's stream hears only that plan's sessions** (critterstack#25). With `plan`, `await_events` and both HTTP reads pass
`session-state` and `session-activity` only for a session that claims one of the plan's nodes, started a Bobcat run tagged for
one, or leads the plan (the plans it leads ride the event's new `plans` field), so other agents on the machine no longer wake
a supervisor every few seconds. A run whose size is not known yet says `3 done, size not known yet` with a `null` total,
instead of `3 done of 3`.

**The plan page reads a large plan** (critterstack#13). **✓ Done**, off by default and remembered per browser, folds every done
card that no unfinished card depends on out of the graph and the table, keeps the ones that unfinished work depends on,
and says how many it folded.
The graph's frame is sized to the window so both its scrollbars are on screen. The table has Status, Kind, PR and CI and
Last activity columns (each node's status carries `activityAt`), lists what needs a person ahead of what is only stuck, and
opens the node view from a row. **Plans ▾** beside the title narrows its list as you type, and every control on the page
looks pressable, apart from the round status pills. See [Reading the plan page](/guide/plans#reading-the-plan-page).

**The server runs on workstation GC** (critterstack#20). critterstack is a Web SDK project and so started on Server GC, which on
a large run history held about twice the memory at start-up and a minute after a burst of runs held nine times the live
heap. It now uses workstation GC with concurrent collection, which halves the start-up and steady footprint and cuts a
burst's peak by more than half, at the cost of some latency on ingest posts while a burst lasts.

**A package feed's 304 Not Modified is not a failure** (critterstack#14). A NuGet flat container, a service index or an npm
registry answering 304 means nothing changed, so the sweep keeps the last observation, records nothing and logs nothing
above debug, where it used to log a failed sweep with a stack trace. `await_package_version` keeps what it has read.

**A slice reads its specs' verdicts from an index** (critterstack#19). The plan status looked up each bound spec by scanning
every stored verdict twice, about 42 million comparisons per derivation on a busy box and 5-7% of the server's busy time. The
verdicts are now indexed by identity and by theory-row parent once per load, so a lookup no longer grows with how much
evidence is stored. What a slice reads is unchanged.

**Runs are observed at most every few seconds while they arrive** (critterstack#21). A busy gate's batches used to make the
server re-read every run on the board after each one, about twice a second; now it does so at most once per
`CritterStack:RunObservationWindowSeconds` (3 by default) while batches keep arriving, at once for the first batch after a quiet
spell and for a batch that finishes a run, so a gate's verdict is not delayed. Each read takes the run console's lock once and
computes the verdicts outside it. Live progress was never waiting on it.

**A run sweep reads only the runs that changed** (critterstack#21). With Bobcat 1.2.5 saying which runs each batch touched, a
sweep reads and re-folds just those runs, plus any the board gained, instead of copying and folding every run on the board; a
run taken off the board, by hand or by the archive's clean-up, still takes its verdicts with it. What is recorded is exactly
what a full read would record. The first sweep after a start, the 5-minute backstop and the sweep after one that failed still
read the whole board.

**Spec evidence keeps Bobcat specs only** (critterstack#18). The verdicts a slice reads were stored beside the latest result of
every plain test the run console forwarded, about six in seven of them, which no slice can bind. The sweep now records only the
scenarios a Bobcat worker published, a theory row still under its method. A store written before sheds the forwarded tests' verdicts
at its next recorded change and at the daily compaction, and keeps every verdict a slice binds. A status read no longer loads
the evidence at all: the server reads it once and then folds only what was recorded since, so a read pays for none of it while
nothing changes.

**Plan status is derived once per change** (critterstack#22). The page's live updates and the supervisor event stream each
loaded every plan and every observation and derived every plan's status on their own, so each change in the store paid for it
twice. One derivation per change now serves both, and the stream's 30-second pass reuses it when nothing has changed since. What
the page and the stream say is unchanged; the stream's passes follow the page's 250 ms debounce rather than their own 500 ms.

**Bobcat 1.2.5** (the run console and the Event Model import). The import's fixes arrive with it: a type or slice another
chapter declares is said (`type-declared-elsewhere`, `slice-declared-elsewhere`), `--aggregate` alone means the command is
against that aggregate (`stream-start-overridden`), an event after a screen is attached from its example
(`event-attached-from-example`, or `orphan-event`), and a command's board `{Aggregate}Id` is its identity. The console reads
a run's scenarios once per change, and says which runs changed, which a later change can use to fold only those.

**Bobcat 1.2.6.** `critterstack import-event-model` names itself in every file it writes (``// Imported from an
eventmodelers.ai board by `critterstack import-event-model`.``, bobcat#894), and a re-import still knows definitions an
earlier `bobcat import-event-model` wrote. A command with no screen right before it is triggered by the last screen in its
lane (`trigger-inherited`, bobcat#896), which the Event Model page's warnings list like any other import callout. The run
pages' live bar takes no total from an earlier run and counts acceptance specs apart (bobcat#893), and a plan card's live
count, and the server's, now drop a total the run has already passed, reading `16 finished` rather than `16 / 6`.

**`critterstack import-event-model --url` no longer replaces the application's half** (critterstack#27). The import pushed under
the source `default`, the one the application's own `event-model --url` export uses, so a one-chapter import replaced the whole
export until the application pushed again (a model of 115 slices read 84). It now pushes under `import`, beside the application's
half and a spec run's `{Model}-Specs` half, and `--source <name>` picks another name; `critterstack model import` takes the same
flag. Importing a board again replaces the `import` half and nothing else.

<!-- Jeremy to review -->
**`critterstack import-event-model` resolves board titles by label** (critterstack#78, Bobcat 1.3.5, bobcat#935, thanks
@attrectomma). A board drawn in the domain's language lands on the types, fields and enum members the code under `--out`
already labels with `[EventModelLabel]`, for an eventmodelers.ai export, an emlang model, a dcb.events Playground model and
ESDM documents alike. A title that matches no label, or the labels of more than one type, is called out as
`title-matches-no-label` or `title-label-ambiguous` in the report, in `--json` and in the warnings list. Each field a callout
names is its own warning there, where two fields of one type used to show as one. Code without labels imports as before. See
[A board in the domain's language](/guide/event-model#a-board-in-the-domain-s-language).

**Bobcat 1.3.5, JasperFx 3.23.0, Wolverine 7.0.0-rc.8 and Fisher 2.0.0-rc.6.** The Event Model page titles slices, boundary
reads and example lines by their labels where the code carries them (bobcat#934).
<!-- /Jeremy to review -->

<!-- Jeremy to review -->
**Spoken updates** (critterstack#53). A progress report with `speak: true` is read out by the machine's one voice queue, one at a
time, after the agent's short name, so agents stop talking over one another with `say`. Off by default, and switched only by a
person at this machine: the top bar's 🔇 / 🔊 with **mute 1h**, or `critterstack voice on|off|mute|unmute|status`. `say` on macOS,
Windows' own voice in process, a configured command (`CritterStack:Voice:Command`) elsewhere. Stale, repeated and too-frequent
messages are dropped. See [Spoken updates](/guide/progress#spoken-updates).

**Spoken events, the browser, a voice each, quiet hours** (critterstack#54). The voice can also say the event stream's questions,
failures, CI results and published packages with no agent asking, each kind switched on by a person (none by default), a question
or a failure ahead of routine reports. A page can speak in the browser in place of the machine, one tab at a time. A voice per agent
(`CritterStack:Voice:Voices`, `{voice}` in the command) and quiet hours (`CritterStack:Voice:QuietHours`) are settings, both off by
default. See [Events, the browser, a voice each, quiet hours](/guide/progress#events-the-browser-a-voice-each-quiet-hours).

**Dark mode** (critterstack#73). A Light / Dark / System choice in the top bar, on critterstack's pages and the run console's
alike, kept per browser and applied before first paint; System follows the computer. Every colour is a token with a dark value,
the states keep AA contrast on the dark ground, and Element Plus and the run console follow the same choice. See
[Light, dark or the system's](/guide/people#light-dark-or-the-system-s).

**`critterstack service install`** (critterstack#30). The server can run at login: a launchd agent on macOS, a systemd user
unit on Linux, a scheduled task at logon on Windows, restarted when it fails, with the PATH `gh auth token` needs and its
output in `~/.critterstack/logs/server.log`. `service uninstall` and `service status` go with it, and `--dry-run` changes
nothing. See [Keep it running at login](/guide/installation#keep-it-running-at-login).

**Merge when green, at an agent's request** (critterstack#39). A supervising agent no longer needs its own watcher:
`request_merge` (or `POST /api/plans/{slug}/nodes/{id}/merge-request`) asks critterstack to merge a node's PR once it is
green. Only for a node a person set to merge-on-green; it waits for every check on the head, mergeability, the node's
dependencies and the merge order, then merges exactly that head with `gh pr merge` as this machine's user and the
repository's method (`declare_repository_merge_method`). A new push keeps the request waiting for the new head. Anything it
cannot get past stops the request and becomes a `merge-refused` need; it never retries. The card's PR line says where it
stands, and the event stream says `merge-requested`, `merged` and `merge-refused`. See
[Merge when green](/guide/people#merge-when-green).

**Checks that may be cancelled** (critterstack#44). A person says which CI checks of a repository may end cancelled or timed
out without blocking a merge (the Repositories page, `POST /api/repositories/{owner}/{name}/may-cancel?check=`, or the lead's
`set_check_may_cancel`). A PR whose only failed checks are those reads passed on its card, for merge-on-green and as
`checks-passed` on the event stream; a check that failed still fails. See
[Checks that may be cancelled](/guide/plans#checks-that-may-be-cancelled).

**A plan edit over MCP answers in a few lines** (critterstack#75). `add_plan_node`, `change_plan_node`, `remove_plan_node`,
`link_plan_nodes`, `unlink_plan_nodes`, `bind_plan_node`, `change_plan`, `import_plan` and the other authoring tools answered
with the whole plan, about 125 KB for a plan of 70 nodes. They now answer with whether anything changed, the warnings, the
plan's header and version, and only the nodes the call touched; `includePlan: true` brings the whole plan back. The REST
routes and `critterstack plan` are unchanged. See [Authoring](/reference/mcp-tools#authoring).
<!-- /Jeremy to review -->

**Wolverine 7.0.0-rc.4**, with Fisher 2.0.0-rc.4 and JasperFx 3.20.1. A REST route that takes a body now answers 400 to a
body of JSON `null` rather than handing the route a null request. The store gains Fisher's rebuild-by-identity tables on its first start,
added beside what is there, and a store an earlier version wrote still loads.

**The go-ahead is gone** (critterstack#41). It was a person's permission for an agent to take an issue node, which is
launch control, and critterstack neither launches nor steers agents; in a plan used as a supervisor's queue it was also
the noise, a "give a go-ahead" need on every issue. `approve_for_agents`, the approve routes
(`/api/plans/{slug}/nodes/{id}/approve`, `/api/plans/{slug}/approve`), the card's, band's, table's and queue's approve
buttons, `approvedForAgents` / `approvable` on a node, the `go-ahead` launch, need and stance are all gone. A bound issue
node that is ready and nobody holds is free to take (`launch: next`); an unbound one still owes a person its bind. A store
holding go-aheads still loads, and they decide nothing.

**Nothing left that starts a session** (critterstack#42). The node view's copy-to-paste start command and the Agents page's resume
command are gone, and so are `skills:` and `model:` on plans and nodes and a node's `agent: cloud`, which told whoever started a
session how to start it or held a node back for a cloud agent. `claim_node`, `next_ready_nodes` and `get_node` no longer carry
skills, `create_plan` / `change_plan` / `add_plan_node` / `change_plan_node` no longer take `model`, `skills` or `placement`, and
`critterstack setup` no longer lists skills a machine lacks (`GET /api/plans/skills` is gone). A document that still says them
imports, with a warning for each key it ignores, and the export no longer writes them. A claim made `where: cloud` with its session's
link stays: it only says where its holder runs.

**A page in a browser cannot use the port** (critterstack#45). critterstack has no authentication and serves its own machine,
and a web page open in a browser on that machine is on loopback too. Every route, `/api/mcp` and the live-update hub included,
now refuses a request whose `Origin` is not critterstack's own page, and one whose `Host` is not a loopback name (a page that
renamed itself to reach the port). MCP clients, `curl` and the `critterstack` commands send no `Origin` and are unaffected.

**The Agents page reads on a busy machine** (critterstack#50). A live session holding nothing and idle for more than a day
folds into a **quiet** group at the bottom, the way ended sessions fold; one waiting on a prompt never does. The rows are
striped, ages past a day read in days (`active 36 days ago`), a session holding nothing no longer says "no plan work", and
the folder, pid and session id are the name's tooltip, with the repository and branch still in view. Each run under a
session names the framework it ran when its unit tag or command says (`net10.0`), and links to the run. A worktree is
contested only while more than one of its sessions is running or active in the last 30 minutes, so two sessions idle for
days in one checkout no longer mark it.

**The Repositories page says what is free to take** (critterstack#55). **Ready** is what an agent can take; an issue
whose pull request is open moves to **Waiting on merge**, with the PR. An issue with no GitHub issue yet reads "no issue
yet", a run names its framework and tag, empty sections are left out, "unregistered" is gone, and a session idle for days
no longer keeps a lane on the page.

**The run console's pages carry critterstack's whole bar** (critterstack#56): the ⚑ count of what waits on you, counted as
critterstack's own pages count it, **You** and ⓘ About, beside the same tabs, so going to Runs no longer looks like leaving.

**The Memories tab waits for a memory** (critterstack#57). The tab, on critterstack's pages and on the run console's, appears
once the store holds a memory (archived ones count), and on the first one recorded. `/memories` stays where it was; with
nothing in it, it says what a memory is and how agents record one. The memory tools are unchanged.

**A title cut short by a ` #` is said** (critterstack#33). Importing a plan warns about a one-line `title`, `brief` or
`note` that YAML cut short at a ` #`, where it reads a comment, as it already did for a brief: quote the title. A parse
error names the node it is in, and says to quote a value with `: ` in it or write it as a `|` block.

**The Event Model page picks a model** (critterstack#58). A model picker, by repository with each model's slices, halves
and last push, reaches every model the console holds (`GET /api/event-model/models`, `?model=` in a link); the run picker
lists only that model's runs. The halves button counts the shown model's halves, and says "halves". critterstack's own
model reads as critterstack. A half pushed from a checkout no longer on this machine is flagged stale, every model's halves are
judged within their model, and **Forget** takes out a whole model.

**Progress through named, nested steps** (critterstack#51). A script or an agent declares the steps of what it is doing and
reports through them: `POST /api/progress` and its `steps`, `report` and `finish` routes, `critterstack progress
start|add|report|finish` for scripts (it never fails the script), and the `start_progress`, `add_progress_steps`,
`report_progress`, `finish_progress` and `get_progress` tools. A step may carry progress inside it (`37 of 120 tests`), children,
and a Bobcat run tag it follows on its own. The Agents page shows each session's open progress, and the event stream says
`progress-started`, `progress-step`, `progress-finished` and the ephemeral `progress-tick`. A progress describes and decides
nothing; one finished or silent for 7 days is removed. See [Reporting progress](/guide/progress) and the
[wire contract](/reference/progress), version 1.

**A Timeline of every agent** (critterstack#52). The **Timeline** tab lists what every agent on the machine did, newest first:
progress, Bobcat runs, claims and reports, gate runs, commits and pull requests, and questions, each naming its agent, repository
and plan node and saying whether it is an agent's word or observed. Filters by agent, repository, plan and kind; a progress line
opens its steps and a run line its page (`GET /api/timeline`). The run console's bar has the tab too.

**There is no plans folder; `critterstack plan` edits a plan** (critterstack#43). A plan is changed only through the MCP tools or
`critterstack plan list|create|import|export|add-node|change-node|remove-node|link|unlink|bind|archive`, over the REST routes, and a
file reaches the store only through `plan import`, `import_plan` or `PUT /api/plans/{slug}`. The folder import, `CritterStack:PlansPath`
and `POST /api/plans/rescan` are gone. Every plan write answers `eventsRecorded` and its `warnings`. The Plans page no longer shows a
plan's source.

**An import keeps a node's merge policy when the document says nothing** (critterstack#35). Importing a document that leaves a node's
`merge` out keeps the policy the node has, with a warning naming each node kept, so an export edited by hand never turns a person's
merge-on-green back to manual review.

**`critterstack mcp` and `critterstack events`** (critterstack#32). `critterstack mcp list` names every tool, and
`critterstack mcp call <tool> [json]` calls one and prints its answer, with no JSON-RPC to speak. `critterstack events` reads the supervisor stream and prints
one flushed line per event (terse, each ending with its cursor, or `--json`), reconnecting quietly when the server restarts, so a
supervising agent can watch it as a background process with Claude Code's Monitor tool. `--kinds` filters, `--since` resumes, and
`--until 'checks-passed|checks-failed pr=owner/name#n'` exits at the first match.

**A failed check says how it ended** (critterstack#38). A pull request's failed checks carry their conclusion (`failure`, `cancelled`,
`timed_out`, …) on `plan_status`, `get_node` and the event stream's `ci-progress` (`failedChecks`), and the card's PR line says
`long-suite timed out`, so a job cancelled at its time cap reads apart from a failure.

**A card names its issue's title** (critterstack#34). A node with no `title:` shows the title GitHub observed for its issue or pull
request, on the card, the table, the ready board, the needs and the zoom, with the node's id on a muted line beneath.

**A taken port says who holds it** (critterstack#31). A start that finds 5525 taken names the process holding it, and for a `bobcat ui`
says that stopping it loses nothing, with the command to stop it.

**A filtered snapshot keeps what the live stream would** (critterstack#37). Reading the event stream with a plan filter and no cursor
now answers that plan's open needs and its sessions, as the stream itself would.

**`dotnet pack` refuses a package with no web UI** (critterstack#29). Packing without `-p:EmbedFrontend=true` fails and names the flag,
and `./build.sh PackLocal` packs a build of your own; see [A build of your own](/guide/installation#a-build-of-your-own).

critterstack coordinates and observes; it starts no agent session. A plan is a work queue: a person or a
supervising agent reads it, claims a node, does the work and reports, and the server observes GitHub, the
package feeds, test runs and the sessions on the machine to say what is done.

### What it does

- **Plans**: a cross-repository DAG of issues, pull requests, publishes, package pins, test-run gates,
  slices, reviews and a person's own steps, with status derived from what is observed.
- **The queue**: `next_ready_nodes`, `plan_status` and `get_node` say what is ready and whether it is free
  to take. Each ready node nobody holds carries `launch`: `next`, or what holds it (`machine-resource`,
  `exclusive`).
- **Claims**: `claim_node`, `report_node`, `release_node`, leased, with the roster saying whether anyone is
  working each one.
- **A lead agent**: one supervising session takes the lead of a plan, answers its workers' questions
  (`answer_question`, by `questionId`), hands a person theirs (`escalate_question`), and relays the
  decisions a person makes in conversation. See
  [Working a plan with a supervising agent](/guide/lead-work-queue).
- **A person's controls**: the merge policy, partial
  work, a gate's re-verify and asserted results, review and gate findings, CI off, and one list of what
  waits on you.
- **Gates**: `critterstack gate exec` and `critterstack gate run` run a gate's commands and record what they proved. See
  [Gates](/guide/gates).
- **The machine**: a `heavy` node, or one using a resource declared with `scope: machine`, runs one at a
  time across every plan, enforced on every claim and every `critterstack gate exec`. An `exclusive` node waits
  for the machine to drain, and reserves it while it holds its claim.
- **Memory, the session journal, the Agents page and the Event Model page**, as before.

### The surface

- **Commands**: `critterstack` (the server), `critterstack setup`, <!-- Jeremy to review -->`critterstack service`,
  `critterstack plan`, `critterstack progress`, `critterstack events`, `critterstack mcp`, `critterstack voice`,<!-- /Jeremy to review -->
  `critterstack gate exec`, `critterstack gate run`, `critterstack warnings push`, `critterstack import-event-model`,
  `critterstack model import`, `critterstack model plan` and `critterstack db-compact`; see the
  <!-- Jeremy to review -->[command-line reference](/reference/cli)<!-- /Jeremy to review -->.
- **The MCP tools on one endpoint** (95 at 1.0.0), the same list for every client. Twelve of them relay a person's
  decision and are the plan's live lead's alone.
- **Merge-on-green** says a pull request may be merged with no review once its checks are green. <!-- Jeremy to review -->critterstack
  merges one only when an agent asks it to (`request_merge`); otherwise a person does, or a session they told to.<!-- /Jeremy to review -->
- **A plan's own resources** (`resources:` without `scope: machine`) are declarations the sessions working
  the plan read and honour. Machine resources are held by the server.
- **A gate's proof** is the commit it passed on and whether the tree was dirty: `proven at 96b9202 · dirty`.
  A dirty pass reads stale. `reverify: on-branch-change` is the plan's statement about a gate; critterstack
  watches no branch, so the gate is run again by whoever works the plan, or when a person asks with ⟲.
- **A question** lives on the claim it was asked under, and is answered while that claim is live.
- **Memory** is this machine's: the local store, with full-text recall. There is no PostgreSQL tier.
- **The plan page shows a plan and does not edit its nodes**: plans are authored over MCP or REST. It has no
  keyboard shortcuts; **⌕ find** searches the plan. Nothing notifies outside the page: the desktop, Discord and
  webhook notifications (`CritterStack:Notifications`) are gone, and so is the top bar's count of claims being worked.
- **Agent sessions are observed again, read-only** (critterstack#17). The session poller, the agent roster and claim
  health, the Agents pages, agent declarations and session journals are back, with `declare_agent`,
  `report_activity`, `depart_agent`, `agent_roster`, `session_journal` and the `/api/agents` routes, and
  `critterstack setup` installs the session hooks again (sidecars under `~/.claude/critterstack/hooks`). What a
  starting session was told is not back: no hook prints into a session, and setup takes out the one an earlier
  setup wrote. A session's page lists the Bobcat runs it started, with live progress, and a node's runs link
  back to the session that started them.
- **No control steers what is taken next or where**: expediting a node, a person's cloud mark, the card's
  heavy and exclusive toggles and letting agents create a plan's issues are gone (`expedite_node`,
  `mark_for_cloud`, `set_machine_use`, `set_realize_issues` and their routes). A plan still says
  `uses: [heavy]` and `exclusive: machine`, the card shows them, and machine resources and
  exclusive nodes are enforced as before. An unbound issue node owes a person its bind before any agent is offered it.
- **A ready node nobody holds** reads "ready for an agent to claim", and a plan with ready work and nothing
  running says "Nothing is running. Ready work waits for an agent to claim it."
