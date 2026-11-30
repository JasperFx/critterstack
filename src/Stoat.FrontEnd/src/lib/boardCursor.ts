/**
 * Where the keyboard's focus goes on the plan page (stoat#251): one cursor, a card's id, never an index, like the ⚑ queue's
 * (stoat#223), so a card joining ahead of the one in view never moves a person off it and the cursor survives a pushed refresh.
 * Pure, so the page only says which ids are where.
 */

/**
 * The next id after `current` in `order` that `wanted` accepts, wrapping round; `current` itself only when it is the one.
 * From nowhere (or a card no longer in the order) it starts at the top, or the bottom going back.
 */
export function nextWhere(order: string[], current: string | null, wanted: (id: string) => boolean, direction: 1 | -1): string | null {
  if (order.length === 0) return null
  const at = current === null ? -1 : order.indexOf(current)
  const start = at < 0 ? (direction === 1 ? -1 : order.length) : at
  for (let step = 1; step <= order.length; step++) {
    const index = (((start + direction * step) % order.length) + order.length) % order.length
    if (wanted(order[index]!)) return order[index]!
  }
  return null
}

/** A placed card: its band (in the board's band order), its column slot in that band, and its row. */
export interface BoardCell {
  id: string
  band: number
  slot: number
  row: number
}

export type Direction = 'left' | 'right' | 'up' | 'down'

/**
 * The card an arrow key lands on. Left and right stay in the band: the nearest column that way, then the nearest row. Up and
 * down stay in the column, and past the band's edge go on to the next band that has cards, its nearest column, from the edge
 * they came in at. Null at the board's edge.
 */
export function spatialMove(cells: BoardCell[], current: string | null, direction: Direction): string | null {
  const here = cells.find((c) => c.id === current)
  if (!here) return cells[0]?.id ?? null

  const nearest = (candidates: BoardCell[], by: (c: BoardCell) => number[]): BoardCell | undefined =>
    [...candidates].sort((a, b) => {
      const x = by(a)
      const y = by(b)
      for (let i = 0; i < x.length; i++) if (x[i] !== y[i]) return x[i]! - y[i]!
      return 0
    })[0]

  if (direction === 'left' || direction === 'right') {
    const sign = direction === 'right' ? 1 : -1
    const ahead = cells.filter((c) => c.band === here.band && (c.slot - here.slot) * sign > 0)
    return nearest(ahead, (c) => [Math.abs(c.slot - here.slot), Math.abs(c.row - here.row)])?.id ?? null
  }

  const sign = direction === 'down' ? 1 : -1
  const inColumn = cells.filter((c) => c.band === here.band && c.slot === here.slot && (c.row - here.row) * sign > 0)
  const next = nearest(inColumn, (c) => [Math.abs(c.row - here.row)])
  if (next) return next.id

  const bands = [...new Set(cells.map((c) => c.band))].sort((a, b) => (a - b) * sign).filter((b) => (b - here.band) * sign > 0)
  const band = bands[0]
  if (band === undefined) return null
  const there = cells.filter((c) => c.band === band)
  return nearest(there, (c) => [Math.abs(c.slot - here.slot), sign === 1 ? c.row : -c.row])?.id ?? null
}

/** Where the focus has been, for `[` and `]`: JetBrains' Back and Forward, by card. */
export interface FocusHistory {
  back: string[]
  forward: string[]
}

const DEPTH = 50

export function emptyHistory(): FocusHistory {
  return { back: [], forward: [] }
}

/** Moving the focus somewhere new from `from`: it goes on the back stack, and the way forward is gone. */
export function visit(history: FocusHistory, from: string | null, to: string): FocusHistory {
  if (from === null || from === to) return history
  return { back: [...history.back, from].slice(-DEPTH), forward: [] }
}

/** One step back (`[`) or forward (`]`) from `current`: the card to go to and the history after, or null at the end. */
export function travel(history: FocusHistory, current: string | null, way: 'back' | 'forward'): { id: string; history: FocusHistory } | null {
  const from = way === 'back' ? history.back : history.forward
  const id = from[from.length - 1]
  if (id === undefined) return null
  const rest = from.slice(0, -1)
  const other = current === null ? (way === 'back' ? history.forward : history.back) : [...(way === 'back' ? history.forward : history.back), current]
  return way === 'back' ? { id, history: { back: rest, forward: other } } : { id, history: { back: other, forward: rest } }
}

/** Which of a card's root blockers `b` goes to next: the first, then round the list on each press from one of them. */
export function nextBlocker(blockers: string[], current: string | null): string | null {
  if (blockers.length === 0) return null
  const at = current === null ? -1 : blockers.indexOf(current)
  return blockers[(at + 1) % blockers.length]!
}
