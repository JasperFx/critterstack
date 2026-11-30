# A person's controls

Agents do the work; some decisions stay a person's. This page is where those decisions live: what
is waiting on you, how to answer an agent, and the controls on a card that **only a person can
use**.

That last part is deliberate. Every control below is recorded on the plan with who and when. An
agent that could approve its own issue, put its own PR on merge-on-green, jump its own node up the
queue or decide its own review's findings would make each of those a formality, so **no worker and
no undeclared agent can use one**. Plan authoring over MCP cannot reach them either: none is part of a
plan's YAML except the merge policy, and `add_plan_node` / `change_plan_node` / `import_plan` refuse
to turn that one on.

The one exception is the plan's [lead agent](#a-lead-agent), the session you work the plan
through: it may **relay** a decision you made in your conversation with it. Each control
has an MCP twin only it may call while its session is alive, naming you in `relayFor`; the decision is
recorded as yours with the lead beside it, and the Activity says both ("approved for agents, relayed by
net11-lead · Jeremy D. Miller"). A lead is refused on a node it holds a claim on itself. The tools
are listed in the [MCP reference](/reference/mcp-tools#relay).

Every control on a card has a key, and a plan's **Table** view gives and withdraws go-aheads in bulk: see
[Keyboard shortcuts](/guide/keyboard).

## Who you are

Stoat has no sign-in. Every control on this page records a name: the one in the topbar's **You**
field, kept in this browser. Set it once; until you do, what you do is recorded as `stoat-ui`.

On its own machine that is all there is to it. On a server told to
[serve other machines](/guide/configuration#who-can-reach-the-server), **anyone who can open the page can use every control here**: there
are no accounts or per-person permissions, and the name recorded is whatever that person's browser
says. Keep such a server where only the team can reach it.

## What is waiting on you

These places say it, and they read the same list, so they never disagree.

- **The top bar**, on every page: a **waiting on you** count. Questions come first, since an agent
  is stopped on each, then go-aheads, merges and partial work, stalled claims, and nodes of your own.
  Clicking a question opens the chat below.
- **The ready board's "needs a human" strip** (the landing page): agents blocked on a permission prompt,
  questions for a person, issue nodes waiting for a go-ahead, PRs open under `manual-review`, partial
  work to accept, stalled claims (alive, idle and holding a node), and nodes of yours that have come
  ready.
- **A plan's page**: what the plan needs from you, at the top, grouped by action (answer a question,
  give a go-ahead, fix a red default branch, merge, accept partial work, decide findings, a node of
  yours, publish to the real feed, bump a package, align a version, bind an issue), with a "stalled"
  banner when work is ready and nothing is running; and the **✋ You** lens, which mutes every other
  card (see [Reading the plan page](/guide/plans#reading-the-plan-page)).
- **Notifications**, when configured: a desktop notification, a Discord channel or a webhook for the
  kinds you name. On a Mac a desktop notification for each question is on by default. See
  [Configuration](/guide/configuration#notifications).

A plan with ready work and nothing running is **stalled**. When it owes you something, the panel says
"Nothing is running, and work is ready. To continue:" with the actions; when it owes you nothing, it
says "Nothing is running. Ready work waits for an agent to claim it." `plan_status` carries the same
answer as `needs`, so an agent reads what you read.

**Work through them one at a time.** The top bar's ⚑ menu lists each item, and **Work through them**
opens a queue: one item at a time, with Previous / Next (<kbd>←</kbd> <kbd>→</kbd>, or <kbd>j</kbd> /
<kbd>k</kbd>). A question shows the chat, a go-ahead has **Approve**, a node of yours has **Mark done**
with its brief, and anything else opens where it is handled. An item that arrives while you read never
moves you off the one in front of you.

**Merges are listed in the order they should land**: a PR comes after every open PR upstream of it, in
any plan, and one that depends on an open PR says so (`after #790 (weasel-tfm): this depends on it`)
on the plan's needs, its card, its table row and the strip. Stoat cannot stop a merge out of order on
GitHub; it says the order instead.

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

## A lead agent

A plan is usually worked through a supervising session. Stoat makes that role explicit: an agent takes
the lead of a plan with `lead_plan`, and is then the **first responder** for its workers' questions
marked `needs: agent`. It parks on them with `await_questions`, answers with `answer_question`, or
hands one to you with `escalate_question`, after which it is yours for good. A question left unmarked
goes to the lead while one is alive, else to a person.

- **The lead is never the authority.** A question marked `person` is never answerable over MCP, by
  the lead or anyone, and the lead holds none of the controls below of its own: it relays the ones you
  decide (`approve_for_agents`, `set_merge_policy`, `accept_partial` and the rest), recorded as yours
  with its name beside them, and only while Stoat sees its session alive.
- **Stoat decides whether the lead is alive** from what it observes of the lead's session, not from
  anything the lead reports. A lead whose session is gone leaves no question unrouted: everything it
  held is a person's at once.
- The plan header shows the lead, and its **×** clears it (`DELETE /api/plans/{slug}/lead`), alive or
  not. Only one lead at a time, and taking the lead is refused while another lead's session is alive.

Stoat routes to the lead and never depends on it, and never starts one. How to run one is on
[Working a plan with a supervising agent](/guide/lead-work-queue).

## Watching the agents work

The **Agents** page answers "who is doing what, and how far along is it" across every plan. Each
node an agent holds is drawn as the **same card** the plan board draws, from the same status, so
the two pages never disagree; clicking a card opens the node in place, as on the plan page. Every
session appears once:

- **Leads**: the plans a session leads, whether Stoat sees it alive, the questions with it and the
  oldest one's age, how many it escalated, and the plan's needs. A lead whose session runs but whose
  declaration lapsed says `declaration lapsed: report_activity will be refused`. A lead that is gone
  says so, and its questions are a person's.
- **Sessions** holding claims, then the live ones holding nothing ("no plan work"), then the ended
  ones, folded. An ended session still holding a claim is not folded: it reads **gone, still holding**
  until its lease lapses.

Under each card a strip says how recently the session did anything. A running gate step says which
step and for how long, from the step's own start; a step that reports no progress says it will have an
exit code only.

Repositories are named with their own [icon](/guide/plans#repository-icons) where they have one, here and
on the plan page, the ready board and the Repositories page.

`quiet 47m` marks an agent at work (holding a claim, or running) with no tool call for ten minutes or more. It is a label, never a
health: whether the agent is there is still the session probe's word, on the claim. A resume command
(`cd <directory> && claude --resume <session>`) is offered only for a session that is gone; never for
one alive, idle or waiting, since two processes on one session are two writers.

The page is read-mostly. It offers **? answer**, copying a resume command and **eject** on an ended
session (a hide in this browser). Everything else stays on the plan page.

## The controls on a card

| Control | What it does | More |
|---|---|---|
| **approve for agents** | The go-ahead: an issue node waits for one before an agent may claim it. Cleared when the node changes or is rebound, since it covered what you saw. | [The go-ahead](#the-go-ahead) |
| **approve all N** / **withdraw all** | The same, for every card in a repository's band that can take one (or a selection of rows in the Table view), after a confirm naming each card. A card that went done, lost its binding or was approved meanwhile is skipped and named. | [Keyboard shortcuts](/guide/keyboard#bulk-go-aheads) |
| **🔎 / 🤖** (🔎 manual review / 🤖 merge on green in the zoom) | The merge policy pill: `manual-review` or `merge-on-green`. Asks before turning review off; keeps the go-ahead. | [The merge policy](#the-merge-policy) |
| **⇡** expedite | Ask for this node to be taken next. Changes the order only. | [Expediting a node](#expediting-a-node) |
| **☁** | Keep the node for a cloud agent: no session on this machine should take it. | [Cloud agents](#cloud-agents) |
| **allow asserted** | Let an agent's `report_gate_result` decide this gate. Cleared when the node changes. | [Asserting a result](/guide/gates#asserting-a-result) |
| **⟲ re-verify** | Make a done gate's earlier passes stop counting, so it is run again. Its steps read pending until each runs again. | [Verifying again](/guide/gates#verifying-again) |
| **accept as it stands** | On a gate whose pass is stale because it ran on a dirty tree: let that pass count, so its dependents go on. A newer run replaces it; **✓ accepted stale** takes it back. | [A pass on a dirty tree](/guide/gates#a-pass-on-a-dirty-tree) |
| **accept** / **send back** | On a [partial](/guide/plans#partial-work) node: let what it delivered count as done, with what was left out still said; or take that back. | [Partial work](/guide/plans#partial-work) |
| **mark done** | On a [node of yours](/guide/plans#nodes-a-person-does): the only node anyone can mark done. | [Nodes a person does](/guide/plans#nodes-a-person-does) |
| **⛰ heavy / 🔒 exclusive** | How much of the machine the node takes: one heavy node at a time across every plan, or the machine to itself while it is claimed. Keeps the go-ahead. | [Shared resources](/guide/plans#shared-resources), [A node that runs alone](/guide/plans#a-node-that-runs-alone) |
| **+ note** | A person's note on the plan or a node. The card shows the latest as ✍, every note is a line of the Activity, and nothing derives from it. | |
| **CI on / off** | On a repository's band: turn its CI off on purpose, with a reason, so nobody waits for checks that will not run. Your review stays yours. | [CI off](/guide/plans#when-a-repository-s-ci-is-off-on-purpose) |
| **⚙ agents create issues** | On the plan: whether an agent may file the GitHub issue for an approved unbound node, from its title and brief. Off by default, since an issue may be public. | [Unbound issue nodes](/guide/plans#unbound-issue-nodes) |
| **stand in for CI** | On the Repositories page: let a repository's commit or push gate stand in for CI for a merge-on-green PR. | [A repository's own gates](/guide/gates#local-gates) |
| **add the fix node** | On a card whose merge turned the default branch red (and in the needs panel, the zoom and the `⌥↵` menu): adds an unbound issue node for the fix, as you, ahead of the nodes whose open PRs are red only because of it. It still waits for your go-ahead. | [A merge that turned main red](/guide/plans#a-merge-that-turned-main-red) |

None of them is exported, apart from the merge policy (`merge:`) and heavy / exclusive (`uses`, `exclusive`), which are part of the node. An
expedite and a cloud mark survive a change to the node and are dropped by a rebind; the go-ahead is
cleared by either, and the asserted-results grant by a change.

### The go-ahead

An issue's scope is whatever its text says, so starting on one is a decision. An issue node that is
ready and not yet approved says so (`launch: go-ahead`, "ready, and waiting for a person's go-ahead
before an agent may claim it"), on its card and to every agent reading `plan_status` or
`next_ready_nodes`. **approve for agents** (`POST /api/plans/{slug}/nodes/{id}/approve`) records the
go-ahead on the plan with who and when. It is never part of an export, and it is cleared if the node is
changed or rebound: it covered what you saw. Slices, gates and reviews take none, since what proves them
is fixed by the plan.

**Many at once**: **approve all N** in a repository band's header approves every card in the band that
can take a go-ahead (an issue node that is bound, or unbound where
[agents create issues](/guide/plans#unbound-issue-nodes), not done and not yet approved) after a confirm
that names each card. The plan's [Table view](/guide/keyboard#the-table) does the same for any selection
of rows. It is one request (`POST /api/plans/{slug}/approve` with `{ "nodes": [...], "by": "..." }`) and
one approval per node with the same who and when. A card that went done, lost its binding or was approved
by someone else after you confirmed is skipped and named, never approved behind your back. **withdraw
all** takes the band's go-aheads back. Which cards can take one is the server's call (`approvable` on
each node's status, beside `approvedForAgents`), so the page and every agent read the same answer.

### The merge policy

An agent's work on an issue ends at a pull request, and the agent never merges it. The node is done when
GitHub observes the issue closed. Each issue, pr and consume node carries a **merge policy**:

- `manual-review` (the default, **🔎** on the card): a person reviews and merges. The open PR is a
  **merge** need of yours, listed in the order merges should land.
- `merge-on-green` (**🤖** on the card): the PR may be merged with no review once Stoat observes its
  checks green. It is your statement that no review is needed; the open PR is no need of yours.

**Stoat merges nothing.** The policy is read by whoever does: you, or a session you told to. Only a
person turns `merge-on-green` on (the card's pill, `POST /api/plans/{slug}/nodes/{id}/merge`, or the
lead relaying your word with `set_merge_policy`); plan authoring by an agent is refused for any node
moving to it. Changing the policy keeps the go-ahead.

### Expediting a node

Ready work is offered by leverage: how many nodes finishing each one unblocks. That is usually right
and sometimes not: a flaky test turning every PR red has to be fixed **first**, even when it unblocks
fewer nodes than the work queued ahead of it. The **⇡** on a card expedites it: its status carries
`expedited` with who and when, the card shows it, and a session reading the queue takes it ahead of
the rest.

- **A person's, like the go-ahead.** `POST /api/plans/{slug}/nodes/{id}/expedite` (and `DELETE` to take it
  back) records who and when; over MCP only the plan's live lead relays it (`expedite_node`), and the
  YAML has no word for it.
- **It changes the order, nothing else.** An expedited issue still needs its go-ahead; an expedited node
  still waits for its dependencies and its machine resources.
- **It stops counting once the node is done.** It survives a change to the node but not a rebinding to
  another issue.
- Only the kinds an agent works can be expedited: issue, slice, test-run-gate and review.

### Cloud agents

Some work suits a **cloud agent** better than this machine: long-running, self-contained work, work in
another repository, or anything that would compete for the box's databases. The **☁** on a card keeps
the node for one, and the plan can say so up front with `agent: cloud` on the node.

- **A person's mark, like the expedite.** `POST /api/plans/{slug}/nodes/{id}/cloud` (and `DELETE` to take
  it back) records who and when; over MCP only the plan's live lead relays it (`mark_for_cloud`), and the
  export never carries it. `agent: cloud` in the YAML is the plan's own word, exported like any field;
  taking it back means editing the node.
- **Not for a session on this machine.** The node's status carries `cloud`, its card reads held ("kept
  for a cloud agent"), and it is given no `launch`. A person or the lead starts the cloud agent.
- **Tracked like any claim.** The cloud agent claims with `where: "cloud"` and its session's page as
  `link`, and the card says `☁ cloud` beside the holder and links the session. Nothing on the Stoat
  machine can see it, so it renews its own lease with `report_node` (up to 240 minutes), and its claim's
  health reads `unlinked`, which says why.

## Editing the plan from its page

**+ node** and a card's **✎** add, change, remove and rewire a plan's own nodes through the same
commands the MCP tools send. The preview says what the save does before it happens:

- **A change to a node's own fields replaces it** and so clears its go-ahead and asserted-results
  grant; the preview warns first. A rewire is sent as link/unlink and a new number as a bind, which
  clear nothing.
- **"Needed by"** links other nodes to this one: a new node that four waiting gates must depend on is
  one edit, not four.
- **Removing** a node first unlinks the plan's own nodes that depend on it, after a confirm naming
  them.
- A node's **brief** is Markdown instructions for whoever works it, on any kind; a session reads it
  with `get_node`. A new brief is a change, and clears the go-ahead, on purpose.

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
claims and publish baselines, after writing its YAML to `Stoat:PurgedPath`
(`~/.stoat/purged/{slug}-{timestamp}.yaml`); importing that file is the only way back. It is refused
while an active plan depends on one of its nodes, and the plans directory never brings a purged plan
back from its file. See [`POST /api/plans/{slug}/purge`](/reference/rest-api#post-api-plans-slug-purge).

## See also

- [Plans and nodes](/guide/plans) — the card, the zoomed-in node, and what a status means
- [Working a plan with a supervising agent](/guide/lead-work-queue) — a lead working the plan with you, and relaying your decisions
- [Gates](/guide/gates) — running a gate, and the gate controls above
- [REST API](/reference/rest-api#a-person-s-controls) — the routes behind the buttons
