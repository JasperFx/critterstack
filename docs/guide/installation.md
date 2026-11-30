# Installation

::: warning Public preview
Stoat 0.6.0 is a **public preview**. The coordination model, the MCP tools
and the UI are real and in daily use, but the surface can still change before 1.0, which follows the
.NET 11 release train. Tell us what breaks:
<https://github.com/JasperFx/stoat/issues>.
:::

## Requirements

| | |
|---|---|
| **.NET** | 10.0 |
| **A database** | None to install. The store is [Fisher](https://github.com/JasperFx/fisher) on a SQLite file, created on first run. |

Nothing else is required. Stoat does not need your solution to reference anything. Runs reach it
as HTTP posts from Bobcat's publisher, so it needs no Bobcat package either. For GitHub issue and
PR nodes, Stoat needs a GitHub token: `GITHUB_TOKEN`, `GH_TOKEN`, or a signed-in `gh` CLI (see
[Configuration](/guide/configuration#observation)).

## Install

Stoat ships as **one package**: a .NET global tool. Two commands install it and wire a repository:

```bash
dotnet tool install -g Stoat
stoat setup
```

If this is the first .NET global tool on the machine, `dotnet` prints a line adding
`~/.dotnet/tools` to your `PATH`: run it, or open a new terminal, before `stoat setup`.

Then start the server in its own terminal:

```bash
stoat
```

`stoat setup` is run from your repository. It writes the Stoat MCP server into the repository's
`.mcp.json`, checks whether a Stoat server answers, and says what to do next. With a server
answering, it also registers the server's local folder feeds with NuGet on this machine and says which
skills your plans use that are not installed. Restart
Claude Code in that repository afterwards so it reads both files, and approve the `stoat` MCP
server when it asks.

**Commit `.mcp.json`.** It gives everyone who clones the repository the Stoat server, and until it
is committed, a gate run in that checkout reads "with uncommitted changes in the tree" and proves
no commit.

The tool is a web application. Starting it binds two ports and serves the web UI, the API and the
MCP endpoint from one process:

```
Coordination  http://localhost:5526
Run receiver  http://localhost:5527
MCP           http://localhost:5526/api/mcp
```

Open <http://localhost:5526> for the ready board, the plans, repositories and memories. The run board and the Event Model canvas are Bobcat's: `bobcat ui`, on
<http://localhost:5525>, from the free `bobcat` tool (`dotnet tool install -g Bobcat.Console`).

::: tip Why not 5525
5525 is the address every Bobcat publisher probes by default, and it belongs to `bobcat ui`, the
run board and Event Model canvas in Bobcat's free tool. Stoat receives runs on its own port, and a
run reaches both because `BOBCAT_MONITOR_URL` is a list. See
[Ports and wire contracts](/reference/ports).
:::

## What `stoat setup` writes

```
$ stoat setup
Stoat setup 0.6.0 (preview)

Changed /Users/you/code/my-repo/.mcp.json
  + mcpServers.stoat -> http://localhost:5526/api/mcp
Recorded what was written in /Users/you/.claude/stoat/setup.json, so setup can upgrade it and --uninstall can take it back.

Server    http://localhost:5526  answering
Receiver  http://localhost:5527  answering
```

| | |
|---|---|
| **`.mcp.json`** | One `stoat` entry under `mcpServers`, merged into whatever servers the file already names. The file is created if the repository has none. |
| **NuGet's user config** | With a server answering that has [local folder feeds](/guide/plans#local-packs-and-the-replay) configured: each folder registered as a package source (with a `*` source mapping where the config maps packages), so a local pack restores in every checkout on this machine. Recorded in `~/.claude/stoat/nuget-setup.json`, and taken back by `--uninstall`. |
| **A backup** | Each file it changes is copied to `~/.claude/stoat/backups/` first. |
| **A record** | `~/.claude/stoat/setup.json` lists what setup wrote, so it can change it later and take it back. |

Setup installs no Claude Code hooks. Earlier versions wrote session hooks into `~/.claude/settings.json`;
the next `stoat setup` takes out exactly the ones its record says it wrote, and leaves every other hook
alone, including one it wrote that you have since edited.

It is built to be re-run:

- **Re-running is safe.** Nothing that is already in place is written again, so a second run
  changes nothing and backs nothing up.
- **It owns only what it wrote.** A server entry you wrote by hand, even one identical to setup's, is
  left alone and never removed. So is an entry setup wrote that you have since edited.
- **Upgrades change only setup's own entries.** Run `stoat setup` again after an upgrade; it replaces
  what it recorded and leaves the rest.
- **It refuses rather than guesses.** A file with comments (rewriting it would lose them), a file
  that does not parse, or a `stoat` server that setup did not write: each is reported and left
  exactly as it was.

| Flag | |
|---|---|
| `--dry-run` | Print what would change, and write nothing |
| `--uninstall` | Remove exactly what setup added: its `stoat` entry in every `.mcp.json` it wrote to, and any hooks an earlier setup wrote. A file setup created and that is empty again is deleted |
| `--repo <folder>` | The repository to wire, when not the git root above the current folder |
| `--no-repo` | Leave every `.mcp.json` alone |
| `--claude-dir <folder>` | Claude Code's config folder, when not `CLAUDE_CONFIG_DIR` or `~/.claude` |
| `--url <url>` | Stoat's address, when it is not `http://localhost:5526`. The MCP entry points at it |
| `--receiver-url <url>` | Stoat's run receiver, for the server check, when it is not `STOAT_RUN_RECEIVER_URL` or `http://localhost:5527` |

Setup never starts a server.

Prefer to write the configuration yourself? It is on
[An agent's first session](/guide/first-agent#the-configuration-setup-writes).

## Where its state lives

```
~/.stoat/coordination/stoat.db     the coordination store (plans, claims, memories, observations)
~/.bobcat/monitor/runs/            the run archive and the Event Model store
~/.claude/stoat/                   setup's record and backups
```

The first two are overridable: `Stoat:ConnectionString` or `Stoat:DataPath` for the first,
`Monitor:DataPath` for the second. See [Configuration](/guide/configuration).

## Compacting the store

The server keeps the observed streams short on its own. To give back the space a store already
used, stop the server and compact it:

```bash
stoat db-compact
```

That compacts every observed stream (GitHub, feeds, pins, runs, spec evidence) to its
latest state, checks that each one still produces the state the plans read, and runs `VACUUM` to
give the space back. Plans, claims, memories and repositories are never compacted: their history is
the record. It refuses to run while a Stoat server answers at `--url` (default
`http://localhost:5526`).

| Flag | |
|---|---|
| `--keep <n>` | Keep the newest `n` events on each observed stream (default 0) |
| `--batch <n>` | Events replaced per step (default 25). Keep it small: each step loads that many |
| `--no-vacuum` | Skip the `VACUUM` |
| `--adopt-rebuilt` | Where a stream no longer produces its stored state, store what it produces instead |
| `--url <url>` | The Stoat server to check for before starting |

If the check finds a stream whose stored state does not match what the stream produces, it names the
stream and stops before `VACUUM`. That mismatch was already there, not caused by the compaction.
`--adopt-rebuilt` stores what the stream produces, which is what a rebuild would do anyway.

## Security

Stoat has **no sign-in and no authentication**, so it serves the machine it runs on and nothing else: it
listens on `localhost`, and it refuses any request that did not come from this machine. That covers
everything its own users do: the web UI in a browser on the same machine, Claude Code's MCP client,
`stoat gate exec` and `stoat gate run`.

Serving other machines is possible, and is always a deliberate step: see
[Who can reach the server](/guide/configuration#who-can-reach-the-server).

The web UI's **ⓘ** button opens **About Stoat**: the version, and links to these docs and the release
notes. `GET /api/about` answers the same.

## Next steps

- [An agent's first session](/guide/first-agent)
- [Configuration](/guide/configuration)
