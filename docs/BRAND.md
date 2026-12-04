# Brand assets

⚠️ **critterstack has no mark of its own yet.** Until it does, it uses the JasperFx company avatar
(`src/CritterStack.FrontEnd/public/jasperfx-avatar.png`, the website's `icon-min-300x300.png`) everywhere a mark goes: the web
UI's top bar and favicon, the run console's bar, the local docs preview (`docs/public/jasperfx-avatar.png`), the README and the
NuGet icon (`src/CritterStack/critterstack-icon-128.png`, see `publishing.md`). The web UI uses CritterWatch's colours, and
the published docs live inside the JasperFx website, which has its own. A critterstack mark replaces the avatar in all of
those at once.

## Screenshots wanted

The guide has no screenshots: the earlier ones showed pages that have since changed and the old name, and were removed.
Retake them from a server with real plans, once the mark is settled:

- **The ready board** (`/`) for [What is critterstack?](/guide/) and [An agent's first session](/guide/first-agent).
- **A plan page** in its graph view, with bands, a lens and the needs panel, for [Plans and nodes](/guide/plans).
- **A node zoomed in** (`/plans/{slug}/nodes/{id}`) with a gate's steps, for [Gates](/guide/gates).
- **The ⚑ queue and the chat** for [A person's controls](/guide/people).
- **The Event Model page** with its halves and warnings drawers, for [The Event Model](/guide/event-model).
- **The Repositories page** for the repository sections of [Plans and nodes](/guide/plans).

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
