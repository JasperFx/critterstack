import type { RouteLocationNormalized } from 'vue-router'

/**
 * The run console's pages: the run board, a run, a specification, a runner. They are Bobcat.Ui's own page, composed into
 * this same host and served on this same origin under critterstack's bar (critterstack#5, `ConsoleShell` on the server),
 * so a link to one is a plain path. It is another application, though: reaching it from here is a page load, never a
 * client-side route.
 */
export const CONSOLE_PAGES = ['/runs', '/runners'] as const

/** Whether a path is one of the console's pages. */
export function isConsolePage(path: string): boolean {
  return CONSOLE_PAGES.some((page) => path === page || path.startsWith(`${page}/`) || path.startsWith(`${page}?`))
}

/** The console page at this path, on this origin. */
export function consoleHref(path: string): string {
  return path.startsWith('/') ? path : `/${path}`
}

// The page's location, typed here so this module also compiles for the tests, which run without the DOM library.
const page = globalThis as unknown as { location?: { assign(url: string): void } }

/**
 * A route guard for the console's paths in critterstack's router: a router-link into a run leaves for the console's page
 * with a full load, since critterstack's SPA has no view of its own there.
 */
export function leaveForConsole(to: RouteLocationNormalized, assign: (url: string) => void = (url) => page.location?.assign(url)): false {
  assign(to.fullPath)
  return false
}
