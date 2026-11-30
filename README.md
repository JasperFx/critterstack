![critterstack](docs/public/banner.svg)

# critterstack

AI Assisted Development, the Critter Stack way.

critterstack is a free, MIT-licensed CLI for coordinating AI agents across repositories: a dependency DAG spanning
GitHub issues, pull requests, NuGet publishing and test runs, a web page that shows where it all stands, and MCP tools
that agents block on instead of polling.

**It models the cross-repo release train.** Issue B in Wolverine cannot start until JasperFx merges, publishes 2.x.y,
and Wolverine consumes it, and a test run is the evidence gate at each hop. Publish, consume and upgrade are
first-class DAG nodes, with monitored test runs as drill-in evidence.

**It never drives or initiates work.** It visualizes progress. A plan is a work queue: a person or a supervising agent
reads what is ready, claims a node, does the work and reports, and critterstack observes GitHub CI, the package feeds
and test runs to say what is done. It starts no agent session and merges nothing.

## Status

**Preview.** Plans, GitHub, NuGet and npm observation, agent claims, memories, a plan's lead agent, test-run gates
(`critterstack gate exec`, `critterstack gate run`), the run receiver and the MCP surface all work. critterstack is being
built as part of the .NET 11 release train, and its surface can still change before 1.0. What changed is in the
[release notes](docs/guide/release-notes.md).

## Install

```bash
dotnet tool install -g critterstack
critterstack setup      # from your repository: the MCP server in .mcp.json
critterstack            # the server: UI, API and MCP on http://localhost:5526, the run receiver on 5527
```

`critterstack setup --dry-run` prints what it would change; `critterstack setup --uninstall` takes back exactly what it
added. See [Installation](docs/guide/installation.md) and [An agent's first session](docs/guide/first-agent.md).

Coming from Stoat? critterstack keeps its data in `~/.critterstack` and moves an existing `~/.stoat` there on its first
start, saying so. The `Stoat:*` settings and `STOAT_*` variables keep working beside the new `CritterStack:*` and
`CRITTERSTACK_*` names. See [Installation](docs/guide/installation.md#coming-from-stoat).

The server has no sign-in, so it listens on `localhost` and serves the machine it runs on. Serving other machines is an
explicit opt-in: see [Who can reach the server](docs/guide/configuration.md#who-can-reach-the-server).

## Relationship to Bobcat

[Bobcat](https://github.com/JasperFx/bobcat) is the MIT integration testing framework: specs written as ordinary xUnit
or TUnit tests that render as specifications, plus the supervisor. Its free `bobcat ui` (port 5525) is the run board and
the Event Model canvas. critterstack is the AI coordination layer.

**critterstack has no reference to Bobcat, not even a one-way one.** A Bobcat run publishes to every URL in
`BOBCAT_MONITOR_URL`, and critterstack receives runs on its own port, 5527, over the same public wire `bobcat ui`
serves. A `test-run-gate` node's evidence is the run carrying its [`BOBCAT_RUN_TAG`](https://github.com/JasperFx/bobcat),
an opaque string Bobcat stamps on a run and never interprets.

## Running it from source

The code still carries its earlier name: the solution is `stoat.slnx` and the projects are `src/Stoat*`.

```bash
dotnet run --project src/Stoat
```

```bash
cd src/Stoat.FrontEnd && npm install && npm run dev
```

The host listens on 5526 and the Vite dev server proxies `/api` (websockets included) to it. critterstack also receives
Bobcat runs on 5527. 5525 is `bobcat ui`'s (the run board and the Event Model canvas), and the two run side by side on a
dev box: see [Ports and wire contracts](docs/reference/ports.md).

A directory of plan YAML (`CritterStack:PlansPath` or `CRITTERSTACK_PLANS`, default `~/.critterstack/plans`) seeds any
plan the store has never had. After that the store is the master copy.

## Licensing

MIT. See [LICENSE.txt](LICENSE.txt). critterstack started from the code of Stoat, whose releases up to 0.6.0 were
published under the Business Source License 1.1.
