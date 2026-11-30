# Brand assets

⚠️ **critterstack has no mark of its own yet.** For now the web UI shows the JasperFx company avatar
(`src/Stoat.FrontEnd/public/jasperfx-avatar.png`, the website's `icon-min-300x300.png`) and uses CritterWatch's colours,
and the docs live inside the JasperFx website, which has its own. The files below are still the earlier Stoat mark (the
stoat silhouette and its "S"), shown by the NuGet icon, the README banner and the local docs preview. A critterstack mark
replaces them all at once, and `src/Stoat/critterstack-icon-128.png` is re-exported from the new `avatar-circle.svg`
(see `publishing.md`).

## Screenshots wanted

The guide has no screenshots: the earlier ones showed pages that have since changed and the old name, and were removed.
Retake them from a server with real plans, once the mark is settled:

- **The ready board** (`/`) for [What is critterstack?](/guide/) and [An agent's first session](/guide/first-agent).
- **A plan page** in its graph view, with bands, a lens and the needs panel, for [Plans and nodes](/guide/plans).
- **A node zoomed in** (`/plans/{slug}/nodes/{id}`) with a gate's steps, for [Gates](/guide/gates).
- **The ⚑ queue and the chat** for [A person's controls](/guide/people).
- **The Event Model page** with its halves and warnings drawers, for [The Event Model](/guide/event-model).
- **The Repositories page** for the repository sections of [Plans and nodes](/guide/plans).

## The Stoat mark

The mark is the stoat silhouette set on an accent "S" — a family resemblance with
the rest of the Critter Stack, and its own letter.

| File | Use |
| --- | --- |
| `public/logo.svg` | 512 avatar on the surface ground — GitHub org, NuGet, README |
| `public/logo-light.svg` | Same badge for light backgrounds |
| `public/avatar-circle.svg` | Circle crop — Discord, avatars that get clipped |
| `public/mark.svg` | Silhouette only — nav logo, favicons, anywhere under 24px |
| `public/favicon.svg` | 32px favicon (rounded ground + silhouette) |
| `public/banner.svg` | 1280×320 repo header |
| `public/social-card.svg` | 1280×640 Open Graph card, source |
| `public/social-card.png` | Rendered card that `og:image` points at (crawlers reject SVG) |

## Rules

- Clearspace equals the width of the stoat's head on all four sides.
- Minimum badge size 24px. Below that, silhouette only — the S drops out.
- The accent S stays a line behind the coat. It never fills.
- Don't stretch, rotate, outline, or recolor the coat outside the ramps.

## Palette

| Role | Token | Value |
| --- | --- | --- |
| Ground | `--vp-c-bg` | `#161826` |
| Surface | `--vp-c-bg-elv` | `#232532` |
| Coat / text | `--vp-c-text-1` | `#e9e9ed` |
| Accent (the S) | `--stoat-accent` | `#9184d9` |
| Section band | `--stoat-section` | `#262a60` |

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
