import type { NodeStatus, PlanStatus, PlanSummary } from '@/stores/plans-store'

/**
 * The agents working one plan (stoat#72) — a per-plan projection of what the roster already
 * decided, read straight off the pushed node statuses, so it is as live as the DAG is.
 */
export interface PlanAgent {
  /** Session id when the roster correlated one — the key of /agents/{sessionId}. */
  sessionId: string | null
  agent: string
  /** The most alarming health across this agent's claims on the plan. */
  health: string
  nodes: string[]
}

// Worst first: an agent holding two nodes, one of them orphaned, is an orphaning agent.
const SEVERITY = ['orphaned', 'stalled', 'unknown', 'unlinked', 'held']

function rank(health: string): number {
  const index = SEVERITY.indexOf(health)
  return index === -1 ? SEVERITY.length : index
}

function worse(a: string, b: string): string {
  return rank(a) <= rank(b) ? a : b
}

export function agentsOn(status: Pick<PlanStatus, 'nodes'>): PlanAgent[] {
  const byKey = new Map<string, PlanAgent>()
  for (const node of status.nodes as NodeStatus[]) {
    if (!node.claimedBy) continue
    // A correlated session is the identity; an unlinked claim has only the agent's own name.
    const key = node.claimSession ?? `agent:${node.claimedBy}`
    const health = node.claimHealth ?? 'unlinked'
    const known = byKey.get(key)
    if (known) {
      known.nodes.push(node.id)
      known.health = worse(known.health, health)
    } else {
      byKey.set(key, { sessionId: node.claimSession, agent: node.claimedBy, health, nodes: [node.id] })
    }
  }
  // The ones worth a look first, then by name.
  return [...byKey.values()].sort((a, b) => rank(a.health) - rank(b.health) || a.agent.localeCompare(b.agent))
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
