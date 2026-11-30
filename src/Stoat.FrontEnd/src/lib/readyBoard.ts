import type { NodeStatus, PlanStatus } from '@/stores/plans-store'

/**
 * The cross-plan ready board, derived client-side from every plan's pushed status — the
 * same payloads the DAG pages fold, so the board needs no endpoint of its own and stays
 * live for free. Pure and deterministic, so it is unit-testable without a DOM.
 *
 * Leverage (`unblocks`) is computed server-side across plans (PlanStatus.ForAll); the board
 * only sorts by it. "Blocked on" is the not-done, not-ready nodes with the most of it — the
 * junctions everything is waiting on, which is the thing a human opening Stoat wants to see
 * without opening any plan.
 */

export interface BoardRow {
  /** Home plan slug — what the row is coloured by. */
  plan: string
  planTitle: string
  color: string
  node: NodeStatus
}

export interface BoardPlan {
  slug: string
  title: string
  color: string
  ready: number
  total: number
}

export interface ReadyBoard {
  plans: BoardPlan[]
  ready: BoardRow[]
  blocking: BoardRow[]
}

const TERMINAL = new Set(['done', 'missing'])

export function buildReadyBoard(statuses: Record<string, PlanStatus>, blockingLimit = 8): ReadyBoard {
  const all = Object.values(statuses).sort((a, b) => a.slug.localeCompare(b.slug))

  const plans: BoardPlan[] = all.map((s) => ({
    slug: s.slug,
    title: s.title,
    color: s.color,
    ready: s.nodes.filter((n) => n.ready).length,
    total: s.nodes.length,
  }))

  const rows: BoardRow[] = all.flatMap((s) =>
    s.nodes.map((node) => ({ plan: s.slug, planTitle: s.title, color: s.color, node })),
  )

  const ready = rows
    .filter((r) => r.node.ready)
    .sort((a, b) => b.node.unblocks - a.node.unblocks || a.plan.localeCompare(b.plan) || a.node.id.localeCompare(b.node.id))

  const blocking = rows
    // A done node still landing its PR (stoat#261) is a junction too: what depends on it waits for the merge.
    .filter((r) => !r.node.ready && (!TERMINAL.has(r.node.status) || !!r.node.landing) && r.node.unblocks > 0)
    .sort((a, b) => b.node.unblocks - a.node.unblocks || a.plan.localeCompare(b.plan) || a.node.id.localeCompare(b.node.id))
    .slice(0, blockingLimit)

  return { plans, ready, blocking }
}

/** "unblocks 4 across 2 other plans" — or nothing, when a node is a leaf. */
export function leverageLabel(node: NodeStatus): string | null {
  if (node.unblocks === 0) return null
  const others = node.unblocksPlans.length
  const steps = `${node.unblocks} step${node.unblocks === 1 ? '' : 's'}`
  return others === 0 ? `unblocks ${steps}` : `unblocks ${steps} across ${others} other plan${others === 1 ? '' : 's'}`
}
