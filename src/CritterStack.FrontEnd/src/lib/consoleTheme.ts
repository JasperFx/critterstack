import { applyTheme, nextTheme, readTheme, saveTheme, THEME_ICONS, themeTitle } from '@/lib/theme'

/** What the console bar's theme control needs of the page: its button, <html>, and the system's preference. Structural, so a test
 * hands it plain objects. */
export interface ThemeButton {
  textContent: string | null
  dataset: Record<string, string | undefined>
  setAttribute(name: string, value: string): void
  addEventListener(type: 'click', listener: () => void): void
}

export interface ThemeRoot {
  querySelector(selector: string): unknown
}

export interface ThemeHtml {
  classList: { add(name: string): void; remove(name: string): void }
  setAttribute(name: string, value: string): void
}

export interface ThemeMedia {
  matches: boolean
  addEventListener?(type: 'change', listener: () => void): void
}

/**
 * Light, Dark or System on the run console's bar (critterstack#73), on the same browser key as the SPA's top bar: the host's inline script
 * applied the stored choice before first paint; this shows it, steps it, and follows the computer while it is System.
 */
export function wireTheme(root: ThemeRoot, html: ThemeHtml, media: ThemeMedia | null): void {
  const button = root.querySelector('[data-cs-theme-toggle]') as ThemeButton | null
  if (!button) return

  let choice = readTheme()
  const show = () => {
    const prefersDark = media?.matches ?? false
    applyTheme(html, choice, prefersDark)
    button.textContent = THEME_ICONS[choice]
    button.setAttribute('data-tip', themeTitle(choice, prefersDark))
    button.setAttribute('aria-label', themeTitle(choice, prefersDark))
    button.dataset.themeChoice = choice
  }
  media?.addEventListener?.('change', show)
  button.addEventListener('click', () => {
    choice = nextTheme(choice)
    saveTheme(choice)
    show()
  })
  show()
}
