import type { NodeBlocker, Stance } from '@/stores/plans-store'

/**
 * A card's class and its root blockers (stoat#233), as the server stamped them: the five icons, and the line a waiting card leads its detail
 * with, so a one-line clamp still says what it is ultimately waiting on. The lens that highlights and mutes by class is #234's.
 */

export const stanceIcons: Record<Stance, string> = {
  you: '✋',
  broken: '⨯',
  held: '⏸',
  moving: '⟳',
  waiting: '⧗',
}

interface BlockedNode {
  stance?: Stance | null
  blockedBy?: NodeBlocker[] | null
  blockedByTotal?: number | null
}

/** `waits on p0-sdk (✋ your go-ahead)`, `+ 2 more` when there were others, or null when the card names no root blocker. */
export function blockerLine(node: BlockedNode): string | null {
  const first = node.blockedBy?.[0]
  if (!first) return null

  const others = (node.blockedByTotal ?? node.blockedBy!.length) - 1
  return `waits on ${first.id} (${stanceIcons[first.stance]} ${first.why})${others > 0 ? ` + ${others} more` : ''}`
}

/** The card's detail line: what it is ultimately waiting on first, then what the evidence said. */
export function withBlockers(node: BlockedNode, said: string): string {
  const line = blockerLine(node)
  return line === null ? said : said ? `${line} — ${said}` : line
}
