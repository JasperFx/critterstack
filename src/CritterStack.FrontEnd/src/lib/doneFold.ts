import type { NodeNeed, Stance } from '@/stores/plans-store'

/**
 * Finished work folded out of the plan page (critterstack#13). With Done switched off (the default), the graph and the table leave out each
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

/**
 * Whether the page shows the done cards: a link's `?done=on` or `?done=off` says so for that page, and otherwise this browser's
 * remembered choice does. Folded (off) until a person in this browser turns Done on.
 */
export function showsDone(query: unknown, remembered: boolean): boolean {
  if (query === 'on') return true
  if (query === 'off') return false
  return remembered
}

/** What `?done=` says in a link that shows or folds the done cards whatever the browser remembers. */
export function doneParam(shown: boolean): string {
  return shown ? 'on' : 'off'
}

const SHOW_DONE_KEY = 'critterstack.planDone.shown'

/** This browser's choice: off (done cards folded) unless a person here turned Done on. Storage can be missing or refuse. */
export function loadShowDone(): boolean {
  try {
    return globalThis.localStorage?.getItem(SHOW_DONE_KEY) === 'on'
  } catch {
    return false
  }
}

export function saveShowDone(shown: boolean): void {
  try {
    globalThis.localStorage?.setItem(SHOW_DONE_KEY, shown ? 'on' : 'off')
  } catch {
    // A refused write keeps the choice for this page only.
  }
}

/** The line over the graph: "12 done cards folded: none of them feeds unfinished work". Null when nothing is folded. */
export function foldedWords(count: number): string | null {
  if (count === 0) return null
  return count === 1
    ? '1 done card folded: it feeds no unfinished work'
    : `${count} done cards folded: none of them feeds unfinished work`
}
