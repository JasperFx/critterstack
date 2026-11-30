/**
 * `bobcat ui` (stoat#128): the run board and the Event Model canvas live in Bobcat now, on 5525,
 * and Stoat links out to them rather than rendering a second copy. Stoat still RECEIVES runs, on
 * its own port (5527), for gates and the run tools; it just no longer draws the board.
 *
 * The origin is baked at build time through VITE_BOBCAT_URL, defaulting to the port every Bobcat
 * publisher probes, so a box running both needs no configuration.
 */
export const bobcatUiUrl: string = (import.meta.env.VITE_BOBCAT_URL ?? 'http://localhost:5525').replace(/\/+$/, '')

/** The same path on `bobcat ui`: its run board, a run and a specification keep Stoat's old routes. */
export function bobcatUiHref(path: string): string {
  return `${bobcatUiUrl}${path.startsWith('/') ? path : `/${path}`}`
}

/**
 * Is anything answering at `bobcat ui`'s origin? A cross-origin `no-cors` request resolves with an
 * opaque response when something answered and rejects when nothing did, which is all this asks.
 */
export async function bobcatUiReachable(
  fetchImpl: typeof fetch = fetch,
  timeoutMs = 1500,
): Promise<boolean> {
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), timeoutMs)
  try {
    await fetchImpl(`${bobcatUiUrl}/api/ping`, { mode: 'no-cors', signal: controller.signal })
    return true
  } catch {
    return false
  } finally {
    clearTimeout(timer)
  }
}
