import type { NodeNeed, Stance } from '@/stores/plans-store'

/**
 * Finished work folded out of the plan page (critterstack#13). With Done switched off, the graph and the table leave out each
 * finished card that feeds no unfinished work, and keep the finished cards that do, as context for what is still open. The page
 * says how many it folded, so a folded graph never reads as the whole plan. Pure: the page passes its own ids and edges.
 */
export interface Foldable {
  status: string
  /** A done issue whose closing PR is still open: what depends on it still waits. */
  landing?: { pr: number } | null
  needs?: NodeNeed[]
  stance?: Stance | null
}

/** Done, nothing still landing, and owing nobody anything: a done card a person must still act on is never folded. */
export function isFinished(node: Foldable): boolean {
  if (node.status !== 'done' || node.landing) return false
  if ((node.needs?.length ?? 0) > 0) return false
  return node.stance !== 'you' && node.stance !== 'broken' && node.stance !== 'held'
}

/**
 * The cards Done-off folds: every finished card none of whose direct dependents is unfinished. A finished card that some
 * unfinished card depends on stays, as context. `ids` are the page's ids, and `dependenciesOf` names a card's dependencies in
 * the same ids; a dependency the page does not draw is ignored.
 */
export function foldedDone(
  ids: readonly string[],
  nodeById: ReadonlyMap<string, Foldable>,
  dependenciesOf: (id: string) => readonly string[],
): Set<string> {
  const feedsUnfinished = new Set<string>()
  for (const id of ids) {
    const node = nodeById.get(id)
    if (!node || isFinished(node)) continue
    for (const dependency of dependenciesOf(id)) feedsUnfinished.add(dependency)
  }

  const folded = new Set<string>()
  for (const id of ids) {
    const node = nodeById.get(id)
    if (node && isFinished(node) && !feedsUnfinished.has(id)) folded.add(id)
  }
  return folded
}

/** Whether a URL's `?done=` shows the done cards: anything but `off` does, so the plain URL shows the whole plan. */
export function showsDone(value: unknown): boolean {
  return value !== 'off'
}

/** What `?done=` says for a choice: nothing when the done cards are shown. */
export function doneParam(shown: boolean): string | undefined {
  return shown ? undefined : 'off'
}

/** The line over the graph: "12 done cards folded: none of them feeds unfinished work". Null when nothing is folded. */
export function foldedWords(count: number): string | null {
  if (count === 0) return null
  return count === 1
    ? '1 done card folded: it feeds no unfinished work'
    : `${count} done cards folded: none of them feeds unfinished work`
}
