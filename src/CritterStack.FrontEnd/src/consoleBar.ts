import { loadAbout } from '@/lib/about'
import { currentActor, isAnonymous, setActorName } from '@/lib/actor'
import { loadConsoleAlert } from '@/lib/consoleAlert'
import { holdsAny, loadFacets } from '@/lib/memoriesApi'
import { wireTheme } from '@/lib/consoleTheme'
import { pageRoot, systemMedia } from '@/lib/theme'

/**
 * The live half of critterstack's bar on the run console's pages (critterstack#56). The console's pages are Bobcat.Ui's own
 * application, so the bar there is server-rendered plain HTML (`ConsoleShell.Bar` in the host), and this script, built as its
 * own entry (`/console-bar.js`), fills it in: the ⚑ count of what waits on a person, from the SAME reads and the same
 * `buildNeedsHuman` / `alertItems` the SPA's `NeedsHumanAlert` uses, so the two bars never disagree; the "You" field, on the
 * same browser storage as the SPA's; and About, from `GET /api/about`.
 */

/** How often the ⚑ asks again, as the SPA polls the roster. */
const POLL_MS = 15_000

function wireAlert(root: ParentNode): void {
  const badge = root.querySelector<HTMLElement>('[data-cs-alert]')
  const count = root.querySelector<HTMLElement>('[data-cs-alert-count]')
  if (!badge || !count) return

  const refresh = async () => {
    const alert = await loadConsoleAlert()
    if (!alert) return
    badge.dataset.tone = alert.tone
    // The bar's own tip (critterstack#68): data-tip, which console-shell.css shows on hover and focus, never a native title.
    badge.setAttribute('data-tip', alert.title)
    badge.setAttribute('aria-label', alert.title)
    count.textContent = String(alert.count)
  }
  void refresh()
  setInterval(() => void refresh(), POLL_MS)
}

function wireActor(root: ParentNode): void {
  const input = root.querySelector<HTMLInputElement>('[data-cs-actor]')
  if (!input) return
  const name = currentActor()
  input.value = isAnonymous(name) ? '' : name
  input.addEventListener('input', () => setActorName(input.value))
}

function wireAbout(root: ParentNode): void {
  const trigger = root.querySelector<HTMLButtonElement>('[data-cs-about]')
  const dialog = root.querySelector<HTMLDialogElement>('[data-cs-about-dialog]')
  if (!trigger || !dialog) return

  const body = dialog.querySelector<HTMLElement>('[data-cs-about-body]')
  dialog.querySelector('[data-cs-about-close]')?.addEventListener('click', () => dialog.close())
  trigger.addEventListener('click', async () => {
    if (body) body.textContent = 'Asking the server…'
    dialog.showModal()
    const about = await loadAbout()
    if (!body) return
    if (!about) {
      body.textContent = 'This server does not say.'
      return
    }
    body.replaceChildren()
    const version = document.createElement('p')
    version.textContent = `Version ${about.version}`
    const links = document.createElement('p')
    for (const [href, label] of [[about.docs, 'Documentation'], [about.releaseNotes, 'Release notes']] as const) {
      const link = document.createElement('a')
      link.href = href
      link.target = '_blank'
      link.rel = 'noopener noreferrer'
      link.textContent = label
      links.append(link, ' ')
    }
    body.append(version, links)
  })
}

/** The Memories tab, drawn hidden by the host, shows once the store holds a memory, as on the SPA's bar (critterstack#57). */
function wireMemories(root: ParentNode): void {
  const tab = root.querySelector<HTMLElement>('[data-cs-memories]')
  if (!tab) return
  void loadFacets(true).then((facets) => {
    if (facets && holdsAny(facets)) tab.hidden = false
  }).catch(() => undefined)
}

/** Fill in the bar the host rendered. Every part is optional: a bar without it is left as the host drew it. */
export function mountConsoleBar(root: ParentNode): void {
  wireAlert(root)
  wireActor(root)
  wireAbout(root)
  wireMemories(root)
  const html = pageRoot()
  if (html) wireTheme(root, html, systemMedia())
}

if (typeof document !== 'undefined') {
  const bar = document.querySelector('[data-critterstack-shell]')
  if (bar) mountConsoleBar(document)
}
