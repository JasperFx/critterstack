/**
 * The plan page's motion, decided here so the page only draws it: which cards an agent is on right
 * now (the spinner), which cards just changed status (a one-shot flash), and where "go to running"
 * goes next.
 */

/**
 * An agent is ON this card right now: a held claim (its session running) or an observed run. A
 * stalled or orphaned claim is not, however recently it was claimed: the spinner would say the
 * opposite of what the roster knows.
 */
export function isWorked(node: { claimHealth: string | null; status: string }): boolean {
  return node.claimHealth === 'held' || node.status === 'running'
}

/**
 * The cards whose status moved between two statuses of the plan. Nothing on the first load (that is
 * not a change, it is the page arriving) and nothing for a card that was not there before.
 */
export function statusChanges(
  previous: ReadonlyMap<string, string> | null,
  next: ReadonlyMap<string, string>,
): string[] {
  if (previous === null) return []
  return [...next].filter(([id, status]) => previous.has(id) && previous.get(id) !== status).map(([id]) => id)
}

/**
 * The worked card "go to running" shows next: the first in board order after the one it showed last,
 * wrapping; the first of all when the last one is no longer worked or nothing was shown yet.
 */
export function nextWorked(order: readonly string[], worked: ReadonlySet<string>, shown: string | null): string | null {
  const candidates = order.filter((id) => worked.has(id))
  if (candidates.length === 0) return null

  const at = shown === null ? -1 : candidates.indexOf(shown)
  return candidates[(at + 1) % candidates.length] ?? null
}

/**
 * A failed card an agent is still on (stoat#121): its claim is held, so the session is running and the
 * failure is the agent's work in progress, not a verdict anyone else should act on. Presentation only —
 * the derived status stays `failed`, and a stalled or orphaned claim never softens it.
 */
export function isFailingInProgress(node: { claimHealth: string | null; status: string }): boolean {
  return node.status === 'failed' && node.claimHealth === 'held'
}

/** The word on the card: `failing` while an agent is still on a failed node, else the derived status. */
export function shownStatus(node: { claimHealth: string | null; status: string }): string {
  return isFailingInProgress(node) ? 'failing' : node.status
}

/**
 * What a done card is still landing (stoat#261): `landing #790`, said beside the `done` pill, or null. The status stays `done`; what depends
 * on the card waits until the PR merges or a person closes it.
 */
export function landingText(node: { status: string; landing?: { pr: number } | null }): string | null {
  return node.status === 'done' && node.landing ? `landing #${node.landing.pr}` : null
}

/** The landing badge's tooltip. */
export function landingTitle(node: { landing?: { pr: number } | null }): string | undefined {
  return node.landing
    ? `Done, but PR #${node.landing.pr}, which closes it, is still open: what depends on this card waits until it merges or a person closes it`
    : undefined
}

/**
 * No `ready` badge on a node an agent is on: it is ready by derivation, and taken by the claim. Nor on one the runner
 * holds back for a full resource (stoat#101): that one says what it is waiting on instead.
 */
export function showsReady(node: { claimHealth: string | null; ready: boolean; waitingOn?: string[] | null }): boolean {
  return node.ready && node.claimHealth !== 'held' && !(node.waitingOn?.length)
}

/** The card's detail line, saying so while an agent is still on a failed node. */
export function shownDetail(node: {
  claimHealth: string | null
  status: string
  note?: string | null
  detail?: string | null
  observedTitle?: string | null
}): string {
  const said = node.note ?? node.detail ?? node.observedTitle ?? ''
  return isFailingInProgress(node) ? `agent still on it — ${said}` : said
}
