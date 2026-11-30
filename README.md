![Stoat](docs/public/banner.svg)

# stoat

AI Assisted Development, the Critter Stack way.

Stoat is a planning and progress surface for AI-agent-driven development across repositories:
a dependency DAG spanning GitHub issues, pull requests, NuGet publishing, and test runs, with
MCP tools that agents block on instead of polling.

**It models the cross-repo release train.** Issue B in Wolverine cannot start until
JasperFx merges, publishes 2.x.y, and Wolverine consumes it — and a test run is the evidence
gate at each hop. Publish, consume and upgrade are first-class DAG nodes, with monitored test runs
as drill-in evidence.

**It coordinates and observes; it starts no agent session.** A plan is a work queue: a person or a
supervising agent reads what is ready, claims a node, does the work and reports, and Stoat observes
GitHub, the package feeds, test runs and the sessions on the machine to say what is done.

## Status

**Public preview: 0.6.0.** Plans, GitHub, NuGet and npm observation, agent claims and the roster,
the Agents page, memories, session journals, a plan's lead agent, test-run gates (`stoat gate exec`,
`stoat gate run`), the run receiver and the MCP surface all work and are in daily use.
It is still 0.x: surfaces can change before 1.0. What changed since 0.5.0 is in the
[release notes](docs/guide/release-notes.md).

## Install

```bash
dotnet tool install -g Stoat
stoat setup      # from your repository: the MCP server in .mcp.json, the session hooks in ~/.claude/settings.json
stoat            # the server: UI, API and MCP on http://localhost:5526, the run receiver on 5527
```

`stoat setup --dry-run` prints what it would change; `stoat setup --uninstall` takes back exactly
what it added. See [Installation](docs/guide/installation.md) and
[An agent's first session](docs/guide/first-agent.md).

The server has no sign-in, so it listens on `localhost` and serves the machine it runs on. Serving
other machines is an explicit opt-in: see
[Who can reach the server](docs/guide/configuration.md#who-can-reach-the-server).

## Relationship to Bobcat

[Bobcat](https://github.com/JasperFx/bobcat) is the MIT integration testing framework: specs
written as ordinary xUnit or TUnit tests that render as specifications, plus the supervisor. Its
free `bobcat ui` (port 5525) is the run board and the Event Model canvas. Stoat is the AI
coordination layer.

**Stoat has no reference to Bobcat, not even a one-way one.** A Bobcat run publishes to every URL
in `BOBCAT_MONITOR_URL`, and Stoat receives runs on its own port, 5527, over the same public wire
`bobcat ui` serves. A `test-run-gate` node's evidence is the run carrying its
[`BOBCAT_RUN_TAG`](https://github.com/JasperFx/bobcat), an opaque string Bobcat stamps on a run
and never interprets.

Neither depends on the other: Bobcat references nothing here, and Stoat carries no Bobcat code.

## Running it from source

```bash
dotnet run --project src/Stoat
```

```bash
cd src/Stoat.FrontEnd && npm install && npm run dev
```

The host listens on 5526 and the Vite dev server proxies `/api` (websockets included) to it.
Stoat also receives Bobcat runs on 5527. 5525 is `bobcat ui`'s (the run board and the Event Model
canvas), and the two run side by side on a dev box: see [Ports and wire contracts](docs/reference/ports.md).

A directory of plan YAML (`Stoat:PlansPath` or `STOAT_PLANS`, default `~/.stoat/plans`) seeds any
plan the store has never had. After that the store is the master copy.

## Licensing

MIT. See [LICENSE.txt](LICENSE.txt). This repository is the successor to Stoat, whose releases up to
0.6.0 were published under the Business Source License 1.1.
