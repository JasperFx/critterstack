# Brand assets

⚠️ **critterstack has no mark of its own yet.** Until it does, it uses the JasperFx company avatar
(`src/CritterStack.FrontEnd/public/jasperfx-avatar.png`, the website's `icon-min-300x300.png`) everywhere a mark goes: the web
UI's top bar and favicon, the run console's bar, the local docs preview (`docs/public/jasperfx-avatar.png`), the README and the
NuGet icon (`src/CritterStack/critterstack-icon-128.png`, see `publishing.md`). The web UI uses CritterWatch's colours, and
the published docs live inside the JasperFx website, which has its own. A critterstack mark replaces the avatar in all of
those at once.

## Screenshots

The guide's screenshots are in `docs/guide/images/`, referenced by relative path (`./images/ready-board.png`) from the
pages that show them. They are taken from a throwaway critterstack server seeded with a demo, never from a real one: two
plans over public repositories only (JasperFx/wolverine, JasperFx/marten, JasperFx/CritterStackSamples) and their real
public issues, made-up agents, hosts and checkouts, and four chapters of the public K9CRUSH board as CritterStackSamples'
CritterCrush imports them. Light theme, a 1280x800 window (1280x1000 for the taller pages) at twice the pixels, UTC.

| Image | Shows | On |
| --- | --- | --- |
| `ready-board.png` | The ready board (`/`) | [What is critterstack?](/guide/), [An agent's first session](/guide/first-agent), [Installation](/guide/installation) |
| `ready-board-dark.png` | The ready board, dark theme | [A person's controls](/guide/people) (light, dark or the system's) |
| `plans.png` | The Plans page | [Plans and nodes](/guide/plans), [Installation](/guide/installation) |
| `plan-graph.png` | A plan's graph: bands, the ✋ You lens, the needs panel | [Plans and nodes](/guide/plans) |
| `node-gate.png` | A gate zoomed in, with its steps | [Gates](/guide/gates), [Plans and nodes](/guide/plans) |
| `repositories.png` | The Repositories page | [Plans and nodes](/guide/plans), [A person's controls](/guide/people), [Installation](/guide/installation) |
| `waiting-menu.png` | The ⚑ menu | [A person's controls](/guide/people) |
| `person-queue.png` | The ⚑ queue on a question: the chat | [A person's controls](/guide/people) |
| `agents.png` | The Agents page | [A person's controls](/guide/people), [Installation](/guide/installation) |
| `timeline.png` | The Timeline | [A person's controls](/guide/people), [Installation](/guide/installation) |
| `memories.png` | The Memories page, one memory open | [A person's controls](/guide/people), [Installation](/guide/installation) |
| `runs.png` | The run board, one suite opened | [Runs and evidence](/guide/run-board), [Installation](/guide/installation) |
| `event-model.png` | The Event Model canvas | [The Event Model](/guide/event-model), [Installation](/guide/installation) |
| `event-model-halves.png` | Its halves drawer | [The Event Model](/guide/event-model) |
| `event-model-warnings.png` | Its warnings drawer | [The Event Model](/guide/event-model) |

**Retake them** after a change to a page they show, or once critterstack has a mark (the top bar carries it):

```bash
build/screenshots/shoot.sh
```

It builds the server as it ships, starts it on an ephemeral port with every data path in a temporary folder, seeds the
demo, captures every image into `docs/guide/images/`, then stops the server and deletes the folder. It needs a GitHub
token (`GITHUB_TOKEN`, or a signed-in `gh`) to read the demo's public issues, and a CritterStackSamples checkout beside
this one for the board. `build/screenshots/README.md` has the details. Before committing new images, look at every one
for anything that is not the demo: a private repository, a person's name, a token, an email address or a local path.

The docs preview's theme is dark by default and the published site has its own, so the images are light only: neither
swaps an image by theme.

⚠️ The JasperFx website's sync (`sync-critterstack-docs.mjs` in jasperfx-net) copies only the `.md` pages, so it has to
copy `docs/guide/images/` too before a site built from these pages can show them.

## The splash page

The docs home (`docs/index.md`, published at <https://jasperfx.net/critterstack/>) never uses blue, as a highlight or as a
background. It takes the web UI's palette (`src/CritterStack.FrontEnd/src/styles/variables.css`): JasperFx orange and its
ramp on neutral grounds, in a light and a dark block. `docs/.vitepress/theme/splash.css` holds it, scoped by the page's
`pageClass: critterstack-home`, and is the one source for both sites: the preview imports it, and the JasperFx website's
sync copies it to `critterstack/splash.css`, which that site's theme imports. Change the splash's colours there.

| Role | Light | Dark |
| --- | --- | --- |
| Ground | `#ffffff` (alt `#f5f7fa`) | `#121417` (alt `#1b1d21`) |
| Text | `#303133`, secondary `#606266` | `#e5e7eb`, secondary `#b4b8c0` |
| Hero name (large text) | `#9c4506` to `#da6109`, 6.4:1 to 3.7:1 | `#f7ae70` to `#f08a3c`, 9.9:1 to 7.4:1 |
| Links, card hover edge | `#9c4506`, 6.4:1 | `#f7ae70`, 9.9:1 |
| Primary button | white on `#b55007` (5.1:1), hover `#9c4506` | `#17191c` on `#f08a3c` (7.1:1), hover `#f7ae70` |
| Secondary button | `#303133` on `#f5f7fa`, orange edge on hover | `#e5e7eb` on `#202329`, orange edge on hover |
| Feature card | `#fafbfc`, edge `#e4e7ed` | `#1b1d21`, edge `#2a2d33` |
| Hero glow | `rgba(218, 97, 9, 0.22)` | `rgba(240, 138, 60, 0.2)` |

The ratios are WCAG contrast against the ground. The rest of the preview keeps the palette below.

## Palette

| Role | Token | Value |
| --- | --- | --- |
| Ground | `--vp-c-bg` | `#161826` |
| Surface | `--vp-c-bg-elv` | `#232532` |
| Text | `--vp-c-text-1` | `#e9e9ed` |
| Accent | `--cs-accent` | `#9184d9` |
| Section band | `--cs-section` | `#262a60` |

Full 100–900 neutral and accent ramps are declared in
`.vitepress/theme/custom.css`. Take every color, font and radius from those
variables rather than hard-coding a hex.

Type is Inter throughout — headings at weight 500 and no heavier; hierarchy is
size and space. Primary actions are outlined, never filled.

Every other action is a neutral outline — except a destructive one. Archiving,
discarding or anything else hard to take back gets its own callout: the same
outline in the failure colour (`type="danger"`, styled in the app's
`variables.css`), never neutral, so it can't read as just another button. It's
still outlined and never filled. Its confirm names what it will act on, and an
action that empties a whole board asks for the count to be typed back.
