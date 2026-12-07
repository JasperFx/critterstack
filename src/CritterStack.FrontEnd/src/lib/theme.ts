/**
 * Light, Dark or System (critterstack#73). The choice is per browser, kept in localStorage under `critterstack.theme`, and applied as
 * the `dark` class on <html>, which variables.css, Element Plus's dark variables and the run console's sheet all key on. System, the
 * default, follows `prefers-color-scheme` and moves with it. index.html applies the stored choice before first paint with
 * `THEME_PREPAINT`, and the run console's pages get the same script from the host (`ConsoleShell.ThemeScript`), so neither half of
 * the site ever flashes the other theme.
 */

export type ThemeChoice = 'light' | 'dark' | 'system'

export const THEME_KEY = 'critterstack.theme'

export const THEME_CHOICES: readonly ThemeChoice[] = ['light', 'dark', 'system']

export const THEME_LABELS: Record<ThemeChoice, string> = { light: 'Light', dark: 'Dark', system: 'System' }

/** The glyph the top bar shows for each choice. */
export const THEME_ICONS: Record<ThemeChoice, string> = { light: '☀', dark: '☾', system: '◐' }

/**
 * Runs inline in <head>, before any stylesheet paints: index.html carries it verbatim, and so does the host for the console's pages
 * (theme.test.ts and ConsoleShellTests pin both copies to this one).
 */
export const THEME_PREPAINT =
  "(function(){try{var c=localStorage.getItem('critterstack.theme');var d=c==='dark'||(c!=='light'&&window.matchMedia('(prefers-color-scheme: dark)').matches);" +
  "var r=document.documentElement;if(d){r.classList.add('dark')}else{r.classList.remove('dark')}r.setAttribute('data-theme',c==='light'||c==='dark'?c:'system')}catch(e){}})()"

interface StorageLike {
  getItem(key: string): string | null
  setItem(key: string, value: string): void
}

function storage(): StorageLike | null {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage
  } catch {
    return null
  }
}

/** The stored choice; System when none is stored, or the stored one is not a choice. */
export function readTheme(store: StorageLike | null = storage()): ThemeChoice {
  try {
    const stored = store?.getItem(THEME_KEY)
    return stored === 'light' || stored === 'dark' || stored === 'system' ? stored : 'system'
  } catch {
    return 'system'
  }
}

export function saveTheme(choice: ThemeChoice, store: StorageLike | null = storage()): void {
  try {
    store?.setItem(THEME_KEY, choice)
  } catch {
    // A browser that keeps nothing still switches for this page.
  }
}

/** Whether a choice draws dark, given what the system prefers. */
export function isDark(choice: ThemeChoice, prefersDark: boolean): boolean {
  return choice === 'dark' || (choice === 'system' && prefersDark)
}

interface RootLike {
  classList: { add(name: string): void; remove(name: string): void }
  setAttribute(name: string, value: string): void
}

/** What the system says about dark, and tells when it changes. */
export interface MediaLike {
  matches: boolean
  addEventListener?(type: 'change', listener: () => void): void
  removeEventListener?(type: 'change', listener: () => void): void
}

const page = globalThis as unknown as {
  document?: { documentElement: RootLike }
  matchMedia?: (query: string) => MediaLike
}

/** The page's <html>, or null with no page (a test of plain logic). */
export function pageRoot(): RootLike | null {
  return page.document?.documentElement ?? null
}

/** `prefers-color-scheme: dark`, or null where nothing answers it. */
export function systemMedia(): MediaLike | null {
  return typeof page.matchMedia === 'function' ? page.matchMedia('(prefers-color-scheme: dark)') : null
}

/** Puts the choice on <html>: the `dark` class and `data-theme`. */
export function applyTheme(root: RootLike, choice: ThemeChoice, prefersDark: boolean): void {
  if (isDark(choice, prefersDark)) root.classList.add('dark')
  else root.classList.remove('dark')
  root.setAttribute('data-theme', choice)
}

/** The next choice a single control steps to: Light, Dark, System, round again. */
export function nextTheme(choice: ThemeChoice): ThemeChoice {
  return THEME_CHOICES[(THEME_CHOICES.indexOf(choice) + 1) % THEME_CHOICES.length]!
}

/** What the control's tip says: the choice, and what System resolves to now. */
export function themeTitle(choice: ThemeChoice, prefersDark: boolean): string {
  const now = choice === 'system' ? ` (following this computer: ${prefersDark ? 'dark' : 'light'})` : ''
  return `Theme: ${THEME_LABELS[choice]}${now}. Click for ${THEME_LABELS[nextTheme(choice)]}.`
}

// ------------------------------------------------------------------- WCAG contrast, for the palette's own test

function channel(value: number): number {
  const c = value / 255
  return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
}

function luminance(hex: string): number {
  const h = hex.replace('#', '')
  const full = h.length === 3 ? h.split('').map((x) => x + x).join('') : h
  const [r, g, b] = [0, 2, 4].map((i) => parseInt(full.slice(i, i + 2), 16))
  return 0.2126 * channel(r!) + 0.7152 * channel(g!) + 0.0722 * channel(b!)
}

/** The WCAG contrast ratio of two #rrggbb colours, 1 to 21. */
export function contrastRatio(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi! + 0.05) / (lo! + 0.05)
}
