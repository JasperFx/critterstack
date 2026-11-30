import { describe, expect, it } from 'vitest'
import { agentsOn, byRecentActivity } from '../planActivity'
import type { NodeStatus, PlanSummary } from '@/stores/plans-store'

function node(id: string, by?: string): NodeStatus {
  return {
    id, kind: 'issue', title: id, status: 'open', ready: false, ref: null, detail: null, observedTitle: null,
    assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null,
    claimedBy: by ?? null, note: null, claimSession: null, plan: 'p', color: '#000', unblocks: 0, unblocksPlans: [],
  } as NodeStatus
}

describe('agentsOn', () => {
  it('lists each agent once, by the name it claimed under, with every node it holds, by name', () => {
    const agents = agentsOn({ nodes: [node('a', 'zulu'), node('b', 'codex'), node('c', 'codex'), node('d')] })
    expect(agents).toEqual([
      { agent: 'codex', nodes: ['b', 'c'] },
      { agent: 'zulu', nodes: ['a'] },
    ])
  })
})

describe('byRecentActivity', () => {
  const plan = (slug: string, title = slug) => ({ slug, title }) as PlanSummary
  const at: Record<string, string | null> = {
    old: '2026-10-01T08:00:00Z',
    new: '2026-10-01T12:00:00Z',
    mid: '2026-10-01T10:00:00Z',
  }

  it('orders by most recent activity, and puts plans with no status after them by title', () => {
    const ordered = byRecentActivity([plan('old'), plan('broken-b'), plan('new'), plan('broken-a'), plan('mid')],
      (slug) => (slug in at ? { lastActivityAt: at[slug] } : null))
    expect(ordered.map((p) => p.slug)).toEqual(['new', 'mid', 'old', 'broken-a', 'broken-b'])
  })
})
