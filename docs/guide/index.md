# What is critterstack?

critterstack coordinates the AI agents building on the Critter Stack: the **work**, as a plan across your
repositories; the **agents** doing it; what they **learned**; and the **evidence** that any of it is
finished. The Event Model the work comes from sits beside it.

::: tip Preview
critterstack is a preview, built as part of the .NET 11 release train. [Install it](/guide/installation) with
`dotnet tool install -g critterstack` and `critterstack setup`, and see the [release notes](/guide/release-notes) for
what changed. Coming from Stoat? See [Coming from Stoat](/guide/installation#coming-from-stoat).
:::

It is a server, not a library. You run `critterstack`, it binds two ports, and everything else — your
IDE's agent, a CI job, a test run, a browser — talks to it.

## The one-line boundary

Three things share this space, and the line between them is worth stating once:

> **Bobcat** is the specification format and the test run. **critterstack** is the work, the agents doing
> it, and the evidence that closes it. **CritterWatch** is the running system.

Bobcat is MIT and free, and its `bobcat ui` shows the run board and the Event Model canvas. critterstack
is where coordination lives: plans, claims, memories and the MCP surface agents
use. It is MIT and free too.

## What it actually holds

| | |
|---|---|
| **Plans** | A cross-repository DAG whose nodes are GitHub issues and PRs, NuGet and npm publishes, package pins, test-run gates, Event Modeling slices and reviews. Readiness is *derived* from observed facts, never asserted by hand. The plan is a work queue: a session reads what is ready, claims a node, does the work and reports. |
| **Agents** | Claims on nodes. An agent claims work, reports on it, asks a person when it must, and releases it; a claim is a lease, and expiry is derived at read time rather than written down. |
| **People** | What only a person decides — the go-ahead on an issue, the merge policy, a review's findings, an answer to an agent — and one list of everything waiting on them. A plan's lead agent may relay those decisions, recorded as the person's. |
| **Memory** | Scoped notes that survive a session: recall by full text, revise, refile, archive. |
| **Runs** | The Bobcat runs sent to critterstack's receiver: the evidence a gate or a slice closes on, what the run MCP tools read, and CTRF/JUnit/NDJSON exports. Watching runs live is `bobcat ui`'s job. |
| **The Event Model** | The halves each producer pushes (a running Wolverine application, a Bobcat spec assembly), merged by model name, with a flag on one that looks stale, and the warnings the scaffolding tools leave. A plan's slice card points at it. critterstack's Event Model page draws it; `bobcat ui` draws it live while you work. |

## One process, two ports

*Which work is ready* and *what evidence closed it* are the same question, so coordination and the
runs that close the work live in one process.

That process binds **two ports**: 5526 for coordination (the web UI, the API and MCP) and 5527 for
its run receiver. It does **not** bind 5525: that is the address every Bobcat publisher sends to by
default, and it belongs to `bobcat ui`, Bobcat's free run board and Event Model canvas. A run can
reach both because `BOBCAT_MONITOR_URL` is a list. See [Ports and wire contracts](/reference/ports).

## What it is not

- **Not a coding assistant.** critterstack does not write your handler. Your agent does, in your editor;
  critterstack is what that agent asks what to work on next, and what it tells when it is done.
- **Not a runtime monitor.** Production telemetry, dead letters, projection health and tenant
  operations are [CritterWatch](https://critterwatch.jasperfx.net)'s. critterstack is design time.
- **Not an add-on to CritterWatch.** critterstack is a standalone tool, and each runs on its own.

## Why critterstack?

It is the Critter Stack's own command line for AI-assisted work: free, MIT, and a superset of what each critter's tools
do alone. It started life as Stoat, and its one rule of thumb carried over: critterstack never drives or initiates work.
It gets in among work already in flight, keeps track of it, and helps without rearranging the furniture.

## Where to next

- [Installation](/guide/installation) — install the tool, wire a repository, start the server
- [An agent's first session](/guide/first-agent) — wire MCP, start a plan, then claim → report → release
- [Plans and nodes](/guide/plans) — what a plan is, every node kind, and how readiness is derived
- [Configuration](/guide/configuration) — every key the host reads
- [A person's controls](/guide/people) — what waits on you, and answering an agent
- [Runs and evidence](/guide/run-board) — what critterstack does with the runs a Bobcat suite publishes
- [Working a plan with a supervising agent](/guide/lead-work-queue) — a lead session working the plan with you
- [Gates](/guide/gates) — running a test-run gate, and what it records
- [MCP tool reference](/reference/mcp-tools) — all 84
- [Release notes](/guide/release-notes) — what changed in each release
