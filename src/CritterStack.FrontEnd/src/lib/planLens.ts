import type { Stance } from '@/stores/plans-store'
import { moveEarlierKeys } from './earlierStorage'

/**
 * The plan page's lens: highlight the cards that need a person, are stuck, or are moving, and mute the rest, so a
 * 200-card plan answers "what do I do to keep this going" at a glance. A card's class is the server's (`NodeStatusView.Stance`);
 * nothing here re-derives it. Pure, so the page is a thin shell over it.
 */
export type Lens = 'all' | 'you' | 'stuck' | 'moving'

export interface LensOption {
  key: Lens
  label: string
  title: string
}

export const LENSES: LensOption[] = [
  { key: 'all', label: 'All', title: 'Every card at full strength' },
  { key: 'you', label: '✋ You', title: 'What a person does to keep the plan going: questions, reviews, partials, bumps, binds' },
  { key: 'stuck', label: '⨯ Stuck', title: 'Broken (a failed gate, red CI, a conflict, a give-up) or held by a control (the machine reserved, a shared resource full)' },
  { key: 'moving', label: '⟳ Moving', title: 'Being worked: a live claim, a running gate, CI running' },
]

/** The lens a query string names; anything else is All, which the URL leaves out. */
export function lensOf(value: unknown): Lens {
  return value === 'you' || value === 'stuck' || value === 'moving' ? value : 'all'
}

/** The query value for a lens: All is the page's plain state, so it is left out of the URL. */
export function lensParam(lens: Lens): string | undefined {
  return lens === 'all' ? undefined : lens
}

/** Whether a card is in a lens. Stuck is broken and held together, for now (decided 2026-11-06). */
export function inLens(node: { stance?: Stance | null }, lens: Lens): boolean {
  switch (lens) {
    case 'all':
      return true
    case 'you':
      return node.stance === 'you'
    case 'stuck':
      return node.stance === 'broken' || node.stance === 'held'
    case 'moving':
      return node.stance === 'moving'
  }
}

/** How many cards each lens would highlight, for the lens buttons. */
export function lensCounts(nodes: { stance?: Stance | null }[]): Record<Lens, number> {
  return {
    all: nodes.length,
    you: nodes.filter((x) => inLens(x, 'you')).length,
    stuck: nodes.filter((x) => inLens(x, 'stuck')).length,
    moving: nodes.filter((x) => inLens(x, 'moving')).length,
  }
}

/**
 * The lens a plan page opens in: none of its own choosing when the URL already names one (or names All by leaving it out
 * after a person picked it), ✋ when the plan is stalled and the person has not turned that default off. Null leaves the
 * URL as it is. Asked once per plan visit, when its status first arrives, so picking All later is never undone. A stalled plan
 * with no card for a person (a server that stamps no stances, say) opens on All: a lens that mutes every card hides the plan.
 */
export function openingLens(query: unknown, stalled: boolean, stalledDefault: boolean, yours: number): Lens | null {
  if (query !== undefined && query !== null) return null
  return stalled && stalledDefault && yours > 0 ? 'you' : null
}

/**
 * Whether a page that has just opened lands on the lens's first card: in a lens, on the board, and not while a node is
 * zoomed (a deep link to a node is what the person came for). Asked once per plan visit, with `openingLens`, never on an update.
 */
export function landsOnFirstCard(lens: Lens, view: string, zoomed: string | undefined | null): boolean {
  return lens !== 'all' && view === 'graph' && !zoomed
}

const STALLED_DEFAULT_KEY = 'critterstack.planLens.stalledDefault'

/** Whether a stalled plan opens in the ✋ lens: on unless this browser said otherwise. Storage can be missing or refuse. */
export function loadStalledDefault(): boolean {
  moveEarlierKeys()
  try {
    return globalThis.localStorage?.getItem(STALLED_DEFAULT_KEY) !== 'off'
  } catch {
    return true
  }
}

export function saveStalledDefault(on: boolean): void {
  try {
    globalThis.localStorage?.setItem(STALLED_DEFAULT_KEY, on ? 'on' : 'off')
  } catch {
    // A refused write keeps the default for this page only.
  }
}

/**
 * The path from a card to its root blockers (the stance's `blockedBy`), for the trace a person asks for on a muted waiting card:
 * every card upstream of it from which one of the blockers can be reached by walking further upstream, the blockers themselves,
 * the card, and the edges between them. A blocker not drawn on this page has no path to light, so it lights nothing.
 */
export function traceOf(
  start: string,
  dependsOn: (id: string) => string[],
  blockers: Iterable<string>,
): { nodes: Set<string>; edges: Set<string> } {
  const targets = new Set(blockers)
  const leads = new Map<string, boolean>()
  const visiting = new Set<string>()

  // Whether walking upstream from `id` (itself included) reaches a blocker. Cycles are refused by the server; the visiting set
  // keeps a stale payload from looping.
  function reaches(id: string): boolean {
    const known = leads.get(id)
    if (known !== undefined) return known
    if (visiting.has(id)) return false
    visiting.add(id)
    let found = targets.has(id)
    for (const dependency of dependsOn(id)) if (reaches(dependency)) found = true
    visiting.delete(id)
    leads.set(id, found)
    return found
  }

  const nodes = new Set<string>([start])
  const edges = new Set<string>()
  const seen = new Set<string>()
  const queue = [start]
  while (queue.length > 0) {
    const id = queue.shift()!
    if (seen.has(id)) continue
    seen.add(id)
    if (id !== start && targets.has(id)) continue
    for (const dependency of dependsOn(id)) {
      if (!reaches(dependency)) continue
      nodes.add(dependency)
      edges.add(edgeKey(dependency, id))
      queue.push(dependency)
    }
  }
  return { nodes, edges }
}

/** An edge's key, as the page names its SVG paths. */
export function edgeKey(from: string, to: string): string {
  return `${from}->${to}`
}

/**
 * Stepping through the highlighted cards with `j` and `k` (`n` and `p` until then). The cursor is a card's id, never an index, like the ⚑ queue's
 *: a card joining the lens ahead of the one in view never moves a person off it. It stops at either end; from
 * nowhere (or a card that left the lens) it starts at the first.
 */
export function stepIds(ids: string[], current: string | null, direction: 1 | -1): string | null {
  if (ids.length === 0) return null
  const index = current === null ? -1 : ids.indexOf(current)
  if (index < 0) return ids[0]!
  return ids[Math.min(ids.length - 1, Math.max(0, index + direction))]!
}
