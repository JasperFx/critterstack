# What is critterstack?

critterstack coordinates the AI agents building on the Critter Stack: the **work**, as a plan across your
repositories; the **agents** doing it; what they **learned**; and the **evidence** that any of it is
finished. The Event Model the work comes from sits beside it.

::: tip critterstack 1.0
critterstack 1.0 was built as part of the .NET 11 release train, and needs the .NET 11 runtime. [Install it](/guide/installation)
with `dotnet tool install -g critterstack` and `critterstack setup`, and see the [release notes](/guide/release-notes) for
what changed.
:::

It is a server, not a library. You run `critterstack`, it binds one port, and everything else — your
IDE's agent, a CI job, a test run, a browser — talks to it.

![critterstack's ready board: two demo plans, a Needs a human strip with an agent's question and a person's step, the work ready now sorted by what it unblocks, and the junctions the most work is blocked on](./images/ready-board.png)

## The one-line boundary

Three things share this space, and the line between them is worth stating once:

> **Bobcat** is the specification format and the test run. **critterstack** is the work, the agents doing
> it, and the evidence that closes it. **CritterWatch** is the running system.

Bobcat is MIT and free, and its `bobcat ui` shows the run board and the Event Model canvas. critterstack
is where coordination lives: plans, claims, the agent roster, memories and the MCP surface agents
use, and it serves Bobcat's run console too, so it is everything `bobcat ui` is and more. It is MIT and free too.

## What it actually holds

| | |
|---|---|
| **Plans** | A cross-repository DAG whose nodes are GitHub issues and PRs, NuGet and npm publishes, package pins, test-run gates, Event Modeling slices, reviews<!-- Jeremy to review --> and steps a person does<!-- /Jeremy to review -->. Readiness is *derived* from observed facts, never asserted by hand. The plan is a work queue: a session reads what is ready, claims a node, does the work and reports. |
| **Agents** | A roster, and claims on nodes. An agent claims work, reports on it, asks a person when it must, and releases it; expiry is derived at read time rather than written down. |
| **People** | What only a person decides — the merge policy, accepting partial work, a review's findings, an answer to an agent — and one list of everything waiting on them. A plan's lead agent may relay those decisions, recorded as the person's. |
| **Memory** | Scoped notes that survive a session: recall by full text, revise, refile, archive. |
| <!-- Jeremy to review -->**Progress** | The named, nested steps a script or an agent reports while it works: "PushGate 6/19 · EventStoreExplorerTests 37/120" on the Agents page, and read aloud, one at a time, when a person turns the voice on. It describes; it never decides a node, a gate or a merge. |
| **The Timeline** | What every agent on the machine did, newest first, across every plan: progress, runs, claims and reports, gate runs, commits and pull requests, questions and answers, each marked as an agent's word or observed.<!-- /Jeremy to review --> |
| **Runs** | Every Bobcat run on the machine, live: the run board, a page per run and per specification, and CTRF/JUnit/Cucumber/NDJSON exports (Bobcat's own console, composed in). The evidence a gate or a slice closes on, and what the run MCP tools read. |
| **The Event Model** | The halves each producer pushes (a running Wolverine application, a Bobcat spec assembly), merged by model name, with a flag on one that looks stale, and the warnings the scaffolding tools leave. A plan's slice card points at it. critterstack's Event Model page draws it. |

## One process, one port

*Which work is ready* and *what evidence closed it* are the same question, so coordination and the
runs that close the work live in one process.

That process binds **one port, 5525**: the web UI, the API, MCP and the run console. 5525 is the address every Bobcat
publisher sends to by default, so runs arrive with no configuration. It is also `bobcat ui`'s, and the two never run at
once: critterstack serves everything `bobcat ui` does, a later `bobcat ui` stands aside, and critterstack will not start
over one already there. See [Ports and wire contracts](/reference/ports).

## What it is not

- **Not a coding assistant.** critterstack does not write your handler. Your agent does, in your editor;
  critterstack is what that agent asks what to work on next, and what it tells when it is done.
- **Not a runtime monitor.** Production telemetry, dead letters, projection health and tenant
  operations are [CritterWatch](https://critterwatch.jasperfx.net)'s. critterstack is design time.
- **Not an add-on to CritterWatch.** critterstack is a standalone tool, and each runs on its own.

## Why critterstack?

It is the Critter Stack's own command line for AI-assisted work: free, MIT, and a superset of what each critter's tools
do alone. Its one rule of thumb: critterstack never drives or initiates work.
It gets in among work already in flight, keeps track of it, and helps without rearranging the furniture.

## Where to next

- [Installation](/guide/installation) — install the tool, wire a repository, start the server
- [An agent's first session](/guide/first-agent) — wire MCP, start a plan, then claim → report → release
- [Plans and nodes](/guide/plans) — what a plan is, every node kind, and how readiness is derived
- [Configuration](/guide/configuration) — every key the host reads
- [A person's controls](/guide/people) — what waits on you, and answering an agent
- [Runs and evidence](/guide/run-board) — what critterstack does with the runs a Bobcat suite publishes
- <!-- Jeremy to review -->[Reporting progress](/guide/progress) — a script's or an agent's steps as they run, and spoken updates
- [The Timeline](/guide/people#the-timeline) — what every agent on the machine did, newest first
- [The Event Model](/guide/event-model) — a board into C#, specs and a plan<!-- /Jeremy to review -->
- [Working a plan with a supervising agent](/guide/lead-work-queue) — a lead session working the plan with you
- [Gates](/guide/gates) — running a test-run gate, and what it records
- [MCP tool reference](/reference/mcp-tools) — all 101
- <!-- Jeremy to review -->[Command-line reference](/reference/cli) — every `critterstack` command<!-- /Jeremy to review -->
- [Release notes](/guide/release-notes) — what changed in each release
