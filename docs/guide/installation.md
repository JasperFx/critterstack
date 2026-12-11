# Installation

::: tip critterstack 1.0
critterstack 1.0 was built as part of the .NET 11 release train. Tell us what breaks:
<https://github.com/JasperFx/critterstack/issues>.
:::

## Requirements

| | |
|---|---|
| **.NET** | The .NET 11 runtime (the package carries a net11.0 build only, since critterstack#77) |
| **A database** | None to install. The store is [Fisher](https://github.com/JasperFx/fisher) on a SQLite file, created on first run. |

Nothing else is required. critterstack does not need your solution to reference anything. Runs reach it as HTTP posts
from Bobcat's publisher, so it needs no Bobcat package either. For GitHub issue and PR nodes, critterstack needs a GitHub
token: `GITHUB_TOKEN`, `GH_TOKEN`, or a signed-in `gh` CLI (see [Configuration](/guide/configuration#observation)).

## Install

critterstack ships as **one package**: a .NET global tool. Two commands install it and wire a repository:

```bash
dotnet tool install -g critterstack
critterstack setup
```

The package carries a net11.0 build only, so the tool needs the .NET 11 runtime: on an older one, `dotnet tool install`
refuses it. To upgrade later, stop the running server and run `dotnet tool update -g critterstack`.

If this is the first .NET global tool on the machine, `dotnet` prints a line adding `~/.dotnet/tools` to your `PATH`:
run it, or open a new terminal, before `critterstack setup`.

Then start the server in its own terminal:

```bash
critterstack
```

`critterstack setup` is run from your repository. It writes the critterstack MCP server into the repository's
`.mcp.json`, installs the session hooks into Claude Code's `~/.claude/settings.json`, checks whether a critterstack
server answers, and says what to do next. With a server answering, it also registers the server's local folder feeds
with NuGet on this machine. Restart Claude Code in that
repository afterwards so it reads both files, and approve the `critterstack` MCP server when it asks.

**Commit `.mcp.json`.** It gives everyone who clones the repository the critterstack server, and until it is committed,
a gate run in that checkout reads "with uncommitted changes in the tree" and proves no commit.

The tool is a web application. Starting it binds one port and serves the web UI, the API, the MCP endpoint and the run
console from one process:

```
critterstack  http://localhost:5525
MCP           http://localhost:5525/api/mcp
```

Open <http://localhost:5525> for the ready board, the plans, the agent roster, <!-- Jeremy to review -->the Timeline, <!-- /Jeremy to review -->repositories, memories, runs and the Event Model canvas.

::: tip 5525, and `bobcat ui`
5525 is the address every Bobcat publisher sends to by default, so runs arrive with no configuration. It is `bobcat ui`'s
too: critterstack composes Bobcat's run console and serves everything `bobcat ui` does, so you need only one. A
`bobcat ui` started after critterstack stands aside; one already running holds the port, and critterstack says so and
does not start (it never stops it). See [Ports and wire contracts](/reference/ports#critterstack-and-bobcat-ui).
:::

<!-- Jeremy to review: the tour's screenshots are taken (build/screenshots, docs/BRAND.md); its one-line captions are
placeholders for the paragraph per tab this section wants. -->
## A tour of the web UI

The top bar's tabs, each in a sentence. The screenshots come from a demo plan over public repositories.

**Ready**, the landing page: what waits on a person, the work ready now across every plan, and what the most work is
blocked on. See [What is waiting on you](/guide/people#what-is-waiting-on-you).

![The ready board](./images/ready-board.png)

**Plans**: every active plan as a card or a table row, and each plan's own page. See
[The Plans page](/guide/plans#the-plans-page) and [Reading the plan page](/guide/plans#reading-the-plan-page).

![The Plans page](./images/plans.png)

**Agents**: who is doing what, and how far along it is. See [Watching the agents work](/guide/people#watching-the-agents-work).

![The Agents page](./images/agents.png)

**Timeline**: what every agent did, newest first. See [The Timeline](/guide/people#the-timeline).

![The Timeline page](./images/timeline.png)

**Repositories**: one lane per repository. See [Where each repository stands](/guide/people#where-each-repository-stands).

![The Repositories page](./images/repositories.png)

**Runs**: the run console's board, Bobcat's own pages under critterstack's bar. See [Runs and evidence](/guide/run-board).

![The run board](./images/runs.png)

**Memories**: what agents recorded for the next session. See [Memories](/guide/people#memories).

![The Memories page](./images/memories.png)

**Event Model**: the model the work comes from, with its halves and warnings. See [The Event Model](/guide/event-model).

![The Event Model page](./images/event-model.png)

At the right of the bar: the ⚑ count of what waits on you, **You** (the name your decisions are recorded under), Docs, the
voice switch, the theme control ([Light, dark or the system's](/guide/people#light-dark-or-the-system-s)) and ⓘ About.

<!-- Jeremy to review -->
## Keep it running at login

For a machine where critterstack should always be up, so runs always reach 5525 and plans keep observing GitHub,
install it as a service of your user:

```bash
critterstack service install     # --dry-run prints the file and the commands and changes nothing
critterstack service status
critterstack service uninstall
```

| | What `install` writes | How it is loaded |
|---|---|---|
| macOS | a launchd agent, `~/Library/LaunchAgents/net.jasperfx.critterstack.plist` | `launchctl bootstrap gui/<uid>`, after waiting (at most 10 seconds) for launchd to let go of one it is replacing |
| Linux | a systemd user unit, `~/.config/systemd/user/critterstack.service` | `systemctl --user enable --now` |
| Windows | a scheduled task `critterstack`, at logon, as you, not elevated | `schtasks /Create` and `/Run` |

The server starts at login, starts again (after 10 seconds) when it fails but not when it exits cleanly, and writes its
output to `~/.critterstack/logs/server.log`. Its PATH holds the folders this shell finds `gh` and `dotnet` in and the
dotnet tools folder: under launchd and systemd the GitHub token comes from `gh auth token` and nothing else, so
`install` warns when `gh` is not on your PATH. `CritterStack__Home`, `CritterStack__DataPath` and `DOTNET_ROOT` are carried
over when set; a token never is, since the definition is a plain file. It runs the `critterstack` you ran `install` with
(`--command <path>` names another). A Windows service is not offered: it would run as another account, with none of your
`gh` sign-in.

A server you started by hand still holds 5525: stop it, and the service's own takes over. `critterstack setup` mentions
`service install` when no server answers. Uninstalling leaves the data folder and the log.
<!-- /Jeremy to review -->

## A build of your own

To run critterstack from a checkout of its repository, pack it with the web UI embedded (the frontend build needs
`npm`):

```bash
./build.sh PackLocal
```

That writes the package to `artifacts/local-feed` with a `nuget.config` beside it, installs nothing, and prints the
install command:

```bash
dotnet tool install -g critterstack --version 1.0.0 --configfile artifacts/local-feed/nuget.config
```

Use `update` in place of `install` over a critterstack already installed, and stop the running server first.
The config maps `critterstack` to the folder and every other package to nuget.org. `--add-source <folder>` is shorter,
but `dotnet` refuses it on a machine that uses NuGet package source mapping. A plain `dotnet pack` without
`-p:EmbedFrontend=true` fails and says so: a package without its UI is never made.

## What `critterstack setup` writes

```
$ critterstack setup
critterstack setup 1.0.0

Changed /Users/you/.claude/settings.json
  + Notification hook: session sidecar: an agent blocked on a person
  + SessionEnd hook: session sidecar: how a session ended
  + SessionStart hook: session journal: why a session started
  + SessionEnd hook: session journal: why a session ended
  + PostToolUse (Bash) hook: session journal: commits and pull requests
Changed /Users/you/code/my-repo/.mcp.json
  + mcpServers.critterstack -> http://localhost:5525/api/mcp
Backed up the previous file to /Users/you/.claude/critterstack/backups/settings.json.20261025-120000
Recorded what was written in /Users/you/.claude/critterstack/setup.json, so setup can upgrade it and --uninstall can take it back.

Server    http://localhost:5525  answering
```

| | |
|---|---|
| **`.mcp.json`** | One `critterstack` entry under `mcpServers`, merged into whatever servers the file already names. The file is created if the repository has none. |
| **`settings.json`** | Five hooks, merged into the hooks already there: the two **sidecars** (`Notification`, `SessionEnd`) that tell the agent roster when an agent is blocked on a person and how a session ended, written under `~/.claude/critterstack/hooks`, and the three **journal** hooks (`SessionStart`, `SessionEnd`, Bash `PostToolUse`) that record why a session started and ended and what it committed and opened. Every one only reports: none prints anything into the session. They are exactly the hooks in [the configuration setup writes](/guide/first-agent#the-configuration-setup-writes). |
| **NuGet's user config** | With a server answering that has [local folder feeds](/guide/plans#local-packs-and-the-replay) configured: each folder registered as a package source (with a `*` source mapping where the config maps packages), so a local pack restores in every checkout on this machine. Recorded in `~/.claude/critterstack/nuget-setup.json`, and taken back by `--uninstall`. |
| **A backup** | Each file it changes is copied to `~/.claude/critterstack/backups/` first. |
| **A record** | `~/.claude/critterstack/setup.json` lists what setup wrote, so it can change it later and take it back. |

An earlier setup's hooks are replaced by its record: sidecars it wrote under another folder move to `critterstack/hooks`,
and the session-context hook an earlier version installed (which printed a repository's ready work into a starting
session) is taken out. Every hook you wrote, and one it wrote that you have since edited, is left alone.

It is built to be re-run:

- **Re-running is safe.** Nothing that is already in place is written again, so a second run changes nothing and backs
  nothing up.
- **It owns only what it wrote.** A hook or server entry you wrote by hand, even one identical to setup's, is left alone
  and never removed. So is an entry setup wrote that you have since edited.
- **Upgrades change only setup's own entries.** Run `critterstack setup` again after an upgrade; it replaces the hooks and
  the entry it recorded and leaves the rest.
- **It refuses rather than guesses.** A file with comments (rewriting it would lose them), a file that does not parse,
  or a `critterstack` server that setup did not write: each is reported and left exactly as it was.

| Flag | |
|---|---|
| `--dry-run` | Print what would change, and write nothing |
| `--uninstall` | Remove exactly what setup added: its hooks, and its `critterstack` entry in every `.mcp.json` it wrote to. A file setup created and that is empty again is deleted |
| `--repo <folder>` | The repository to wire, when not the git root above the current folder |
| `--no-repo` | Wire the machine's hooks only |
| `--claude-dir <folder>` | Claude Code's config folder, when not `CLAUDE_CONFIG_DIR` or `~/.claude` |
| `--url <url>` | critterstack's address, when it is not `http://localhost:5525`. The MCP entry and the journal hooks point at it |

Setup never starts a server. While none answers, every hook is quiet: each sidecar is a file
write, and each journal hook is a `curl … || true` that fails at once.

Prefer to write the configuration yourself? It is all on
[An agent's first session](/guide/first-agent#the-configuration-setup-writes).

## Where its state lives

```
~/.critterstack/coordination/critterstack.db   the coordination store (plans, claims, sessions, memories, observations)
~/.critterstack/icons/                         repositories' icons
~/.critterstack/purged/                        the YAML of plans a person purged
~/.bobcat/monitor/runs/                        the run archive and the Event Model store
~/.claude/critterstack/                        setup's record and backups, and the hooks' session sidecars
```

`CritterStack:Home` moves the whole `~/.critterstack` folder, and each path in it has its own setting:
`CritterStack:ConnectionString` or `CritterStack:DataPath` for the store, `CritterStack:IconsPath` and
`CritterStack:PurgedPath`. `Monitor:DataPath` moves the run archive. See
[Configuration](/guide/configuration).

**A store written by the earlier tool moves once.** critterstack began as the snapshot of an earlier, private tool, whose
store used that tool's names for its file, tables and type names. The first server start (or `critterstack db-compact`)
that finds such a store beside `critterstack.db` copies it to `critterstack.db` under critterstack's names and says so;
the earlier file is never written to and stays as a backup until you delete it. A copy that cannot finish leaves the
earlier file as it was, writes no `critterstack.db`, and the server does not start. A store named outright by
`CritterStack:ConnectionString` is moved in place, with the file as it was kept beside it as `<name>.before-rename`.

## Compacting the store

The server keeps the observed streams short on its own. To give back the space a store already used, stop the server
and compact it:

```bash
critterstack db-compact
```

That compacts every observed stream (GitHub, feeds, pins, runs, spec evidence, sessions) to its latest state, checks that
each one still produces the state the plans read, and runs `VACUUM` to give the space back. Plans, claims, memories and
repositories are never compacted: their history is the record. It refuses to run while a critterstack server answers at
`--url` (default `http://localhost:5525`).

| Flag | |
|---|---|
| `--keep <n>` | Keep the newest `n` events on each observed stream (default 0) |
| `--batch <n>` | Events replaced per step (default 25). Keep it small: each step loads that many |
| `--no-vacuum` | Skip the `VACUUM` |
| `--adopt-rebuilt` | Where a stream no longer produces its stored state, store what it produces instead |
| `--url <url>` | The critterstack server to check for before starting |

If the check finds a stream whose stored state does not match what the stream produces, it names the stream and stops
before `VACUUM`. That mismatch was already there, not caused by the compaction. `--adopt-rebuilt` stores what the stream
produces, which is what a rebuild would do anyway.

## Security

critterstack has **no sign-in and no authentication**, so it serves the machine it runs on and nothing else: it listens
on `localhost`, and it refuses any request that did not come from this machine. That covers everything its own users
do: the web UI in a browser on the same machine, Claude Code's MCP client and hooks, `critterstack gate exec` and
`critterstack gate run`.

Serving other machines is possible, and is always a deliberate step: see
[Who can reach the server](/guide/configuration#who-can-reach-the-server).

The web UI's **ⓘ** button opens **About critterstack**: the version, and links to these docs and the release notes.
`GET /api/about` answers the same.

## Next steps

- [An agent's first session](/guide/first-agent)
- [Configuration](/guide/configuration)
