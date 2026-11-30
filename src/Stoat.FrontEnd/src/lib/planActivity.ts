import type { NodeStatus, PlanStatus, PlanSummary } from '@/stores/plans-store'

/** Who holds a plan's nodes (stoat#72), by the name each claimant gave, read straight off the pushed node statuses. */
export interface PlanAgent {
  agent: string
  nodes: string[]
}

export function agentsOn(status: Pick<PlanStatus, 'nodes'>): PlanAgent[] {
  const byName = new Map<string, PlanAgent>()
  for (const node of status.nodes as NodeStatus[]) {
    if (!node.claimedBy) continue
    const known = byName.get(node.claimedBy)
    if (known) known.nodes.push(node.id)
    else byName.set(node.claimedBy, { agent: node.claimedBy, nodes: [node.id] })
  }
  return [...byName.values()].sort((a, b) => a.agent.localeCompare(b.agent))
}

/**
 * The plans list's order (stoat#71): most recently active first. A plan with no derived status
 * (an invalid document, or one not loaded yet) goes after every one that has one, by title, so
 * the order never jumps about while statuses arrive.
 */
export function byRecentActivity(
  summaries: readonly PlanSummary[],
  statusOf: (slug: string) => Pick<PlanStatus, 'lastActivityAt'> | null,
): PlanSummary[] {
  const at = (plan: PlanSummary) => {
    const iso = statusOf(plan.slug)?.lastActivityAt
    return iso ? Date.parse(iso) : null
  }
  return [...summaries].sort((a, b) => {
    const x = at(a)
    const y = at(b)
    if (x !== null && y !== null && x !== y) return y - x
    if (x !== null && y === null) return -1
    if (x === null && y !== null) return 1
    return a.title.localeCompare(b.title)
  })
}
