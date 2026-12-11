# A person's controls

Agents do the work; some decisions stay a person's. This page is where those decisions live: what
is waiting on you, how to answer an agent, and the controls on a card that **only a person can
use**.

That last part is deliberate. Every control below is recorded on the plan with who and when. An
agent that could put its own PR on merge-on-green, accept its own partial work or decide its own
review's findings would make each of those a formality, so **no worker and
no undeclared agent can use one**. Plan authoring over MCP cannot reach them either: none is part of a
plan's YAML except the merge policy, and `add_plan_node` / `change_plan_node` / `import_plan` refuse
to turn that one on.

The one exception is the plan's [lead agent](#a-lead-agent), the session you work the plan
through: it may **relay** a decision you made in your conversation with it. Each control
has an MCP twin only it may call while its session is alive, naming you in `relayFor`; the decision is
recorded as yours with the lead beside it, and the Activity says both ("merge policy now merge-on-green, relayed by
net11-lead · Jeremy D. Miller"). A lead is refused on a node it holds a claim on itself. The tools
are listed in the [MCP reference](/reference/mcp-tools#relay).

## Who you are

critterstack has no sign-in. Every control on this page records a name: the one in the topbar's **You**
field, kept in this browser. Set it once; until you do, what you do is recorded as `critterstack-ui`, which the page never shows as a name.

On its own machine that is all there is to it. On a server told to
[serve other machines](/guide/configuration#who-can-reach-the-server), **anyone who can open the page can use every control here**: there
are no accounts or per-person permissions, and the name recorded is whatever that person's browser
says. Keep such a server where only the team can reach it.

<!-- Jeremy to review -->
## Light, dark or the system's

![The ready board in the dark theme, with the JasperFx orange accent and the run state colours kept](./images/ready-board-dark.png)

The top bar's theme control (beside ⓘ, on critterstack's pages and on the run console's alike) steps through **☀ Light**,
**☾ Dark** and **◐ System**. System, the default, follows the computer's light or dark setting and changes when it does. The
choice is kept in this browser and applied before the page draws, so neither half of the site flashes the other theme. In
dark mode the JasperFx orange stays the accent, the run states (passed, failed, running, retrying, no tests ran) keep their
colours, and repository icons sit on a small light plate. The Event Model canvas follows the same choice with its
renderer's own dark palette.
<!-- /Jeremy to review -->

## Memories

What agents record with `record_memory` (a decision, a gotcha, a convention, how to do something) and find again with
`recall` is listed on the **Memories** page. The tab appears once the store holds a memory, archived ones included, and
the page is always at `/memories`.

![The Memories page: four memories filtered by scope, kind and tags, with a decision about the scheduled-job poll open beside them](./images/memories.png)

## What is waiting on you

These places say it, and they read the same list, so they never disagree.

![The top bar's flag menu open over the ready board: Work through them (2), then an agent's question and a person's step, each with why it waits on you](./images/waiting-menu.png)

- **The top bar**, on every page: a **waiting on you** count. Questions come first, since an agent
  is stopped on each, then merges and partial work, stalled claims, and nodes of your own.
  Clicking a question opens the chat below.
- **The ready board's "needs a human" strip** (the landing page): agents blocked on a permission prompt,
  questions for a person, PRs ready for review under `manual-review`, partial
  work to accept, stalled claims (alive, idle and holding a node), and nodes of yours that have come
  ready. Your steps are listed here once: a stalled plan's box above it says "5 waiting for you" and
  points here, and **Ready now** lists only work an agent can take. Open pull requests have their own
  **Merging** group, one row per PR with the issues it closes, its CI and whether it conflicts: an issue
  waiting on its PR is never ready work, on the board, the plan's cards and Table, or `next_ready_nodes`.
- **A plan's page**: what the plan needs from you, at the top, grouped by action (answer a question,
  fix a red default branch, merge, accept partial work, decide findings, a node of
  yours, publish to the real feed, bump a package, align a version, bind an issue), with a "stalled"
  banner when work is ready and nothing is running; and the **✋ You** lens, which mutes every other
  card (see [Reading the plan page](/guide/plans#reading-the-plan-page)).

A plan with ready work and nothing running is **stalled**. When it owes you something, the panel says
"Nothing is running, and work is ready. To continue:" with the actions; when it owes you nothing, it
says "Nothing is running. Ready work waits for an agent to claim it." `plan_status` carries the same
answer as `needs`, so an agent reads what you read.

**Work through them one at a time.** The top bar's ⚑ menu lists each item, and **Work through them**
opens a queue: one item at a time, with Previous / Next (<kbd>←</kbd> <kbd>→</kbd>, or <kbd>j</kbd> /
<kbd>k</kbd>). A question shows the chat, a node of yours has **Mark done**
with its brief, and anything else opens where it is handled. An item that arrives while you read never
moves you off the one in front of you.

**Merges are listed in the order they should land**: a PR comes after every open PR upstream of it, in
any plan, and one that depends on an open PR says so (`after #790 (weasel-tfm): this depends on it`)
on the plan's needs, its card, its table row and the strip. critterstack cannot stop a merge out of order on
GitHub; it says the order instead. **A PR is your merge only once it is ready for review**: open, not a draft, no
conflicts, CI not failing (still running is fine). Before that it is stuck on the agent side, and its card says why
(`its PR conflicts`, `CI failing`); no count, strip or event asks you for it. A PR that closes several nodes is one line,
led by the PR's own title (`PR #6160: 7.0 fixes… · closes 6 issues`),
placed by its most urgent node, and what it unblocks counts each waiting card once; each card still says it owes the
merge.

## Answering an agent

An agent that needs a person asks with [`ask_person`](/reference/mcp-tools#plans) and **parks** until
it is answered, its lease renewed while it waits. One call parks for about four minutes at most, under
the time an MCP client allows a tool call; then it answers `pending` and the agent calls again with the
question's `questionId`, so a long wait is several calls on one open question. The agent says what it
would do if nobody answers (`recommended`), which the chat shows as its default, and it is told not to
carry on with that while the question is pending, unless its question said it would. A question never
changes the node's status, and it lives on the claim: it is answerable while the claim is live.

Clicking a question opens a **chat** with that agent: the question with its options and default, the
agent's last report, every question and answer on the node so far, and a reply box. The reply goes to
the question parked on the claim (`POST /api/plans/{slug}/nodes/{id}/conversation`), and the agent
carries on at once. A cloud agent asks through `ask_person` or its REST twin like any other.

The card's **? answer** answers a parked question in place, and so does the node's zoomed-in view.

![The queue open on a question: the agent's last report, its question with two options and its default, and a reply box that sends the answer to the parked agent](./images/person-queue.png)

## A lead agent

A plan is usually worked through a supervising session. critterstack makes that role explicit: an agent takes
the lead of a plan with `lead_plan`, and is then the **first responder** for its workers' questions
marked `needs: agent`. It parks on them with `await_questions`, answers with `answer_question`, or
hands one to you with `escalate_question`, after which it is yours for good. A question left unmarked
goes to the lead while one is alive, else to a person.

- **The lead is never the authority.** A question marked `person` is never answerable over MCP, by
  the lead or anyone, and the lead holds none of the controls below of its own: it relays the ones you
  decide (`set_merge_policy`, `accept_partial` and the rest), recorded as yours
  with its name beside them, and only while it is alive.
- **critterstack decides whether the lead is alive** from what it observes of the lead's session when it can see
  it (running, idle or waiting on a prompt is alive; stopped is gone), and otherwise from the lead's own calls:
  `lead_plan`, `await_questions`, an answer, an escalation or a relay, within ten minutes (a lead on another machine
  or in the cloud). A lead that is not alive leaves no question unrouted: everything it held is a person's at once.
- The plan header shows the lead, and its **×** clears it (`DELETE /api/plans/{slug}/lead`), alive or
  not. Only one lead at a time, and taking the lead is refused while another lead's session is alive.

critterstack routes to the lead and never depends on it, and never starts one. How to run one is on
[Working a plan with a supervising agent](/guide/lead-work-queue).

## Watching the agents work

![The Agents page: three declared agents holding claims, each drawn with the same card the plan board draws, a gate's step chips and checklist, its latest Bobcat runs and its progress bar](./images/agents.png)

The **Agents** page answers "who is doing what, and how far along is it" across every plan. Each
node an agent holds is drawn as the **same card** the plan board draws, from the same status, so
the two pages never disagree; clicking a card opens the node in place, as on the plan page. Every
session appears once:

- **Leads**: the plans a session leads, whether critterstack sees it alive, the questions with it and the
  oldest one's age, how many it escalated, and the plan's needs. A lead whose session runs but whose
  declaration lapsed says `declaration lapsed: report_activity will be refused`. A lead that is gone
  says so, and its questions are a person's.
- **Sessions** holding claims, then the live ones holding nothing, then two folded groups: the **quiet** ones
  (alive, holding nothing, idle for more than a day; a session waiting on a prompt is never folded) and the
  ended ones. An ended session still holding a claim is not folded: it reads **gone, still holding** until its
  lease lapses. Each row names the session, its repository and branch; hover the name for its folder, its
  pid (or the host a declared agent named) and its id. Ages past a day read in days.

**Worktrees needing a look** marks a checkout **contested** only while more than one of its sessions is running
or did something in the last 30 minutes, and lists `.claude/worktrees` checkouts whose sessions are all gone.

Under a session, its latest Bobcat runs (at most three; a session's own page lists ten): the runs Bobcat stamped with
the session (it reads `CLAUDE_CODE_SESSION_ID` on its own), those tagged for a node it holds, and, said as a guess, those
from its checkout, each with a live bar while it is going and a link to the run. A run names the framework it ran
(`net10.0`) when its unit tag or command says, so two runs of one suite tell apart. A run's page on the console links back
to the session that started it, and so does the run in a node's view.

Under a session, its open [progress](/guide/progress), when a script or the agent reports one: a bar of done, running,
failed and queued steps and the running step's own count (`PushGate 6/19 · EventStoreExplorerTests 37/120`).

Under each card a strip says how recently the session did anything. A running gate step says which
step and for how long, from the step's own start; a step that reports no progress says it will have an
exit code only.

Repositories are named with their own [icon](/guide/plans#repository-icons) where they have one, here and
on the plan page, the ready board and the Repositories page.

`quiet 47m` marks an agent at work (holding a claim, or running) with no tool call for ten minutes or more. It is a label, never a
health: whether the agent is there is still the session probe's word, on the claim.

The page is read-mostly. It offers **? answer** and **eject** on an ended
session (a hide in this browser). Everything else stays on the plan page.

## Where each repository stands

![The Repositories page: a lane each for JasperFx/wolverine, JasperFx/marten and JasperFx/CritterStackSamples, with the agents in each, the work being done, what is ready and what is waiting](./images/repositories.png)

The **Repositories** page is one lane per repository: the agents in it, the plans' work attributed to it and what it last
ran. A lane shows only the sections it has something in: **Being worked**, **Ready** (free for an agent to take, as
`next_ready_nodes` hands it out), **Waiting on merge** (an issue or pr node whose pull request is open, linked to the PR,
counted as **N merging** in the header) and
**Waiting**, each item saying why it stands where it does, as its card does. An issue with no GitHub issue yet reads
**no issue yet**. A run names its framework and tag, and links to the run. A lane with nothing in any section is its
header alone, and **registered** marks only a repository that is. A session idle for more than a day and holding
nothing is left out, as the Agents page folds it, and a lane only it made goes with it. Repositories with something waiting on
you come first, then the rest by activity.

## The Timeline

![The Timeline page: every agent's lines newest first, progress, gate runs, claims and a question, each marked as an agent's word or observed, with the plan's colour down its left edge and filters for agent, repository, plan and kind](./images/timeline.png)

The **Timeline** page is what every agent on this machine did, newest first, across every plan: its [progress](/guide/progress)
(steps starting, finishing or failing, and its messages), its Bobcat runs, its claims, releases and reports, its gate runs, the
commits and pull requests its session's hooks saw, and the questions it asked and the answers. Each line names the agent and the
repository, carries its plan's colour as a stripe down its left edge (its tip names the plan and the node, and a click opens the
node; a legend of the plans' colours sits above the list, and a line tied to no plan has none), and marks whether it is an agent's
word (✎) or observed (◉), as a plan's Activity does; the mark is grey, and a line's outcome word is coloured (red failed, blue running, amber no tests ran, green passed). A
session's runs that follow one another are one line, `ran 14 suites: 13 passed, McpTests failed`, which opens to the suites, and a
session critterstack never saw reads "unknown session". Filter by agent, repository, plan or kind; the filters ride the URL. The
plan filter lists every active plan and keeps the lines tied to it: those on its nodes, runs tagged for them, its progress, and a
session's lines while that session holds a claim in the plan or leads it. A
progress line opens its steps, and a run line opens the run. The page follows the plan and run pushes, and asks again every 15 seconds for what nothing pushes. A plan's own Activity
stays on its page.

## The controls on a card

| Control | What it does | More |
|---|---|---|
| **🔎 / 🤖** (🔎 manual review / 🤖 merge on green in the zoom) | The merge policy pill: `manual-review` or `merge-on-green`. Asks before turning review off. | [The merge policy](#the-merge-policy) |
| **allow asserted** | Let an agent's `report_gate_result` decide this gate. Cleared when the node changes. | [Asserting a result](/guide/gates#asserting-a-result) |
| **⟲ re-verify** | Make a done gate's earlier passes stop counting, so it is run again. Its steps read pending until each runs again. | [Verifying again](/guide/gates#verifying-again) |
| **accept as it stands** | On a gate whose pass is stale because it ran on a dirty tree: let that pass count, so its dependents go on. A newer run replaces it; **✓ accepted stale** takes it back. | [A pass on a dirty tree](/guide/gates#a-pass-on-a-dirty-tree) |
| **accept** / **send back** | On a [partial](/guide/plans#partial-work) node: let what it delivered count as done, with what was left out still said; or take that back. | [Partial work](/guide/plans#partial-work) |
| **mark done** | On a [node of yours](/guide/plans#nodes-a-person-does): the only node anyone can mark done. | [Nodes a person does](/guide/plans#nodes-a-person-does) |
| **+ note** | A person's note on the plan or a node. The card shows the latest as ✍, every note is a line of the Activity, and nothing derives from it. | |
| **CI on / off** | On a repository's band: turn its CI off on purpose, with a reason, so nobody waits for checks that will not run. Your review stays yours. | [CI off](/guide/plans#when-a-repository-s-ci-is-off-on-purpose) |
| **stand in for CI** | On the Repositories page: let a repository's commit or push gate stand in for CI for a merge-on-green PR. | [A repository's own gates](/guide/gates#local-gates) |
| **add the fix node** | On a card whose merge turned the default branch red (and in the needs panel and the zoom): adds an unbound issue node for the fix, as you, ahead of the nodes whose open PRs are red only because of it. You file and bind its issue. | [A merge that turned main red](/guide/plans#a-merge-that-turned-main-red) |

None of them is exported, apart from the merge policy (`merge:`), which is part of the node. The
asserted-results grant is cleared by a change to the node.

There is no go-ahead. critterstack holds no work back for a person's permission: a bound issue node that is
ready and that nobody holds is free for an agent to take (`launch: next`). Deciding what an agent works on
is yours to say to the agent, not a control here. A store from an earlier version keeps its go-aheads in
its history, and they decide nothing.

A card also shows what the plan says about the node, as marks rather than controls: ⛰ for heavy work and 🔒 for a
node that keeps the machine to itself (`uses: [heavy]`, `exclusive: machine`). They are set where the plan is
authored; see [Shared resources](/guide/plans#shared-resources).

### The merge policy

An agent's work on an issue ends at a pull request, and the agent never merges it. The node is done when
GitHub observes the issue closed. Each issue, pr and consume node carries a **merge policy**:

- `manual-review` (the default, **🔎** on the card): a person reviews and merges. The open PR is a
  **merge** need of yours, listed in the order merges should land.
- `merge-on-green` (**🤖** on the card): the PR may be merged with no review once critterstack observes its
  checks green. It is your statement that no review is needed; the open PR is no need of yours.

**critterstack merges nothing on its own.** The policy is read by whoever merges: you, a session you told to, or
critterstack when an agent asks it to (below). Only a person turns `merge-on-green` on (the card's pill,
`POST /api/plans/{slug}/nodes/{id}/merge`, or the lead relaying your word with `set_merge_policy`); plan authoring by
an agent is refused for any node moving to it.

<!-- Jeremy to review -->
### Merge when green

A supervising agent used to run its own watcher on the event stream and call `gh pr merge` when a merge-on-green
node's checks passed, and the merge happened only while that session was alive. Now it can ask critterstack instead:
`request_merge` (or `POST /api/plans/{slug}/nodes/{id}/merge-request`). critterstack accepts the request only for a
node you set to `merge-on-green`, and merges when all of these hold:

- every check on the PR's head is green (a check its repository lets be cancelled counts; with CI off, a gate
  standing in for it passed on that head);
- the PR is open, not a draft, and mergeable, and nobody asked for changes;
- every dependency of the node is done, and no upstream PR in the merge order is still open.

It then merges exactly the head that went green (`gh pr merge --match-head-commit`), with the repository's method
(`declare_repository_merge_method`: `merge` by default, `squash` or `rebase`), as this machine's user: critterstack
holds no token for writing. A new push does not cancel the request; it waits for the new head to go green. The card
says where it stands on the PR's line (`⇉ merges when green: CI running on 1a2b3c4`).

Anything it cannot get past stops the request: `gh` refusing, you taking the node off `merge-on-green`, the PR
closing, several open PRs and none named. The card says `⇉ merge stopped: …`, and the node owes you a
**merge-refused** need: look at the PR, merge it yourself, or have the agent ask again. critterstack never retries
on its own. The event stream says `merge-requested`, `merged` and `merge-refused`.
<!-- /Jeremy to review -->

### Cloud agents

A cloud agent works a node like any agent, and its claim says where it runs: it claims with `where: "cloud"` and
its session's page as `link`, and the card says `☁ cloud` beside the holder and links the session. Nothing on the
critterstack machine can see it, so it renews its own lease with `report_node` (up to 240 minutes), and its claim's
health reads `unlinked`, which says why. A plan no longer keeps a node back for one: `agent: cloud` is read and
ignored, with a warning (critterstack starts no session, so it says nothing about where one should run).

## Changing a plan

The plan page shows a plan; it does not edit its nodes. A plan is authored over MCP (`add_plan_node`,
`change_plan_node`, `link_plan_nodes`, `bind_plan_node`, `import_plan`) or through the same commands'
REST endpoints, usually by the agent you are planning with, and the page shows each change as it lands.
A change to a node's own fields replaces the node, and so clears its asserted-results grant; a rewire or a
new binding clears nothing. See [Authoring](/guide/plans#authoring).

## Deciding a review

A `review` node is a review of the plan's integration branch as a whole, by a session that claims it
and changes nothing. The reviewer submits its findings (`submit_review`), each a title, a brief and
optionally a severity and steps. Each finding is then **yours**:

- **Accept** it: a fix node (a test-run gate by default, titled and briefed by the finding; edit it
  first if you like) is added to the plan, and the review is linked to depend on it, so whatever comes
  after the review waits for the fix too.
- **Reject** it, with a reason.
- A review that found nothing is done only when you **sign it off**.

The review reads `waiting` (nothing submitted; claimable), then `findings` (yours to decide; not
ready), then `fixing` (accepted fix nodes not done), then `done`. The card's findings button opens
them. A red gate's findings are decided in the same dialog; see
[A red gate becomes findings](/guide/gates#a-red-gate-becomes-findings-then-fix-work).

## Archiving and purging

Archiving takes a plan out of the active set and keeps its stream: its history, and everything it
ever said. **Purging** (the plans page's archived list) deletes an archived plan for good, with its
claims and publish baselines, after writing its YAML to `CritterStack:PurgedPath`
(`~/.critterstack/purged/{slug}-{timestamp}.yaml`); importing that file is the only way back. It is refused
while an active plan depends on one of its nodes. See [`POST /api/plans/{slug}/purge`](/reference/rest-api#post-api-plans-slug-purge).

## See also

- [Plans and nodes](/guide/plans) — the card, the zoomed-in node, and what a status means
- [Working a plan with a supervising agent](/guide/lead-work-queue) — a lead working the plan with you, and relaying your decisions
- [Gates](/guide/gates) — running a gate, and the gate controls above
- [REST API](/reference/rest-api#a-person-s-controls) — the routes behind the buttons
