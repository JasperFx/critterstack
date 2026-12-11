# The docs' screenshots

`shoot.sh` retakes every screenshot in `docs/guide/images/` (the list, and the page each is on, is in `docs/BRAND.md`):

```bash
build/screenshots/shoot.sh
```

What it does, in order:

1. Builds the server as it ships (Release, the web UI embedded) into a temporary folder.
2. Starts it on an ephemeral port, never 5525, with `HOME`, `CritterStack:Home`, the store, the icons, the Claude config
   folder and the run console's data all in that folder. It never reads or writes `~/.critterstack`, `~/.claude` or
   `~/.bobcat`, and never talks to a critterstack already running on this machine.
3. Seeds it with `seed.mjs`, through critterstack's own surface: the two plan documents in `seed/` imported over REST,
   three made-up agents declared, claims, a checklist, a question for a person and a gate's runs over REST, a gate
   script's progress and four memories over MCP, Bobcat runs through the run console's ingest, and four chapters of
   the K9CRUSH board imported with `critterstack import-event-model` and its warnings sent with
   `critterstack warnings push`.
4. Waits for the GitHub sweep to read the demo's issues, then captures each page with Playwright (`capture.mjs`):
   Chromium, light theme, 1280x800 (1280x1000 for the plan, the gate and the Agents page) at twice the pixels, UTC.
5. Stops the server and deletes the folder.

## What it needs

- **Node** and **npm**: `npm ci` here installs the pinned Playwright, and `npx playwright install chromium` its browser.
- **The .NET SDK** the repository builds with.
- **A GitHub token** (`GITHUB_TOKEN`, `GH_TOKEN` or a signed-in `gh`), so the server reads the demo plans' issues. They
  are real, public issues in JasperFx/wolverine, JasperFx/marten and JasperFx/CritterStackSamples; without a token
  every issue card reads that GitHub cannot be read. The token goes to the throwaway server only.
- **The K9CRUSH board**: `CRITTERCRUSH_BOARD` names it, by default
  `../CritterStackSamples/CritterCrush/models/K9CRUSH.emlang.v3.2026-07-31.yaml` beside this checkout (public,
  JasperFx/CritterStackSamples). Without it the Event Model shots show an empty page.

## Options

| | |
|---|---|
| `SHOTS_KEEP=1` | Leave the server up and the folder in place, to look around; the script prints the address. Stop the server yourself afterwards. |
| `SHOTS_WORK=<folder>` | The temporary folder (a new one under `$TMPDIR` by default). Refused under `~/.critterstack`, `~/.claude` or `~/.bobcat`. |
| `SHOTS_OUT=<folder>` | Where the images go, `docs/guide/images` by default. |

`node capture.mjs <url> <folder> [name ...]` retakes only the named shots against a server left up with `SHOTS_KEEP=1`.

## Before committing

Look at every image. The demo names only public repositories, real public issues, and made-up agents
(`marten-schema`, `polling-fix`, `saga-gate`), host (`build-box`), checkouts (`/code/...`) and person (`maintainer`).
Anything else in a picture (a private repository, a person's name, a token, an email address, a path on this machine) means
something leaked into the throwaway server: find out how before committing it.

The times on the pages are relative to when the script ran, and the GitHub cards show the issues as they stand that day,
so a retake differs a little from the last one.
