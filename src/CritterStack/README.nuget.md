# critterstack

AI Assisted Development, the Critter Stack way.

critterstack is a free, MIT-licensed CLI for coordinating AI agents across repositories: a dependency DAG spanning
GitHub issues, pull requests, NuGet publishing and test runs, a web page that shows where it all stands, and MCP tools
that agents block on instead of polling. It visualizes progress and never drives or initiates work.

critterstack is a **preview**, built as part of the .NET 11 release train, and its surface can still change before 1.0.

## Requirements

- **The .NET 11 runtime.** The package carries a net11.0 build only.
- **No database to install.** The store is Fisher on a SQLite file, created on first run.
- **A GitHub token** for GitHub issue and PR nodes: `GITHUB_TOKEN`, `GH_TOKEN`, or a signed-in `gh` CLI.

## Install, update, uninstall

While critterstack's releases are pre-releases, `dotnet tool` finds one only with `--prerelease` (or a named
`--version`):

```bash
dotnet tool install -g critterstack --prerelease
dotnet tool update -g critterstack --prerelease      # stop the running server first
dotnet tool uninstall -g critterstack
```

Before uninstalling, `critterstack setup --uninstall` takes back exactly what `critterstack setup` added, and
`critterstack service uninstall` removes the login service if you installed one.

## First steps

From your repository, wire the machine and the repository, then start the server in its own terminal:

```bash
critterstack setup --dry-run    # print what setup would change, and write nothing
critterstack setup              # the MCP server in .mcp.json, the session hooks in ~/.claude/settings.json
critterstack                    # the server: web UI, API, MCP and the run console
```

```
critterstack  http://localhost:5525
MCP           http://localhost:5525/api/mcp
```

Restart Claude Code in that repository so it reads both files, approve the `critterstack` MCP server when it asks, and
commit `.mcp.json`. Run `critterstack setup` again after an upgrade; it changes only what it wrote.

A few more commands:

```bash
critterstack service install    # keep the server running at login (--dry-run changes nothing)
critterstack service status
critterstack plan list          # the active plans, from the running server
critterstack mcp list           # the MCP tools the server offers
critterstack help               # every command; critterstack help <command> prints one's usage
```

The server has no sign-in, so it listens on `localhost` and serves the machine it runs on.

## Documentation

- [Documentation](https://jasperfx.net/critterstack/)
- [Installation](https://jasperfx.net/critterstack/guide/installation)
- [An agent's first session](https://jasperfx.net/critterstack/guide/first-agent)
- [Release notes](https://jasperfx.net/critterstack/guide/release-notes)
- [Source](https://github.com/JasperFx/critterstack)
- [Issues](https://github.com/JasperFx/critterstack/issues)

MIT licensed.
