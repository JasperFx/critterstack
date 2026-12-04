/**
 * The plan page's motion, decided here so the page only draws it: which cards an agent is on right
 * now (the spinner), which cards just changed status (a one-shot flash), and where "go to running"
 * goes next.
 */

/**
 * Whether a claim is someone at work: a live claim the session probe does not see stalled or orphaned (critterstack#17). A claim
 * the probe cannot see (unlinked, a cloud agent's) counts by its lease. The server's `ClaimHealth.IsWorking`, the same rule.
 */
export function claimIsWorking(node: { claimedBy: string | null; claimHealth?: string | null }): boolean {
  return node.claimedBy !== null && node.claimHealth !== 'stalled' && node.claimHealth !== 'orphaned'
}

/** An agent is ON this card right now: a claim someone is working, or an observed run. */
export function isWorked(node: { claimedBy: string | null; claimHealth?: string | null; status: string }): boolean {
  return claimIsWorking(node) || node.status === 'running'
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
 * A failed card an agent is still on: its claim is someone at work, so the failure is the agent's work in progress, not a
 * verdict anyone else should act on. Presentation only — the derived status stays `failed`, and a claim the probe sees stalled
 * or orphaned never softens it.
 */
export function isFailingInProgress(node: { claimedBy: string | null; claimHealth?: string | null; status: string }): boolean {
  return node.status === 'failed' && claimIsWorking(node)
}

/** The word on the card: `failing` while an agent is still on a failed node, else the derived status. */
export function shownStatus(node: { claimedBy: string | null; claimHealth?: string | null; status: string }): string {
  return isFailingInProgress(node) ? 'failing' : node.status
}

/**
 * What a done card is still landing: `landing #790`, said beside the `done` pill, or null. The status stays `done`; what depends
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

/** No `ready` badge on a node an agent is on: it is ready by derivation, and taken by the claim. */
export function showsReady(node: { claimedBy: string | null; ready: boolean }): boolean {
  return node.ready && node.claimedBy === null
}

/** The card's detail line, saying so while an agent is still on a failed node. */
export function shownDetail(node: {
  claimedBy: string | null
  claimHealth?: string | null
  status: string
  note?: string | null
  detail?: string | null
  observedTitle?: string | null
  title?: string | null
}): string {
  // The GitHub title stands on the detail line only where it says something the card's title does not (critterstack#64): when it IS
  // the title (or stands in for a missing one, lib/nodeTitle.ts), the card says it once.
  const observed = node.observedTitle && node.title && node.observedTitle.trim() !== node.title.trim() ? node.observedTitle : null
  const said = node.note ?? node.detail ?? observed ?? ''
  return isFailingInProgress(node) ? `agent still on it — ${said}` : said
}
