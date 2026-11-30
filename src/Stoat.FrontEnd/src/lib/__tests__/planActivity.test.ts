import { describe, expect, it } from 'vitest'
import { agentsOn, byRecentActivity } from '../planActivity'
import type { NodeStatus, PlanSummary } from '@/stores/plans-store'

function node(id: string, claim?: { by: string; session?: string | null; health?: string | null }): NodeStatus {
  return {
    id, kind: 'issue', title: id, status: 'open', ready: false, ref: null, detail: null, observedTitle: null,
    assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null,
    claimedBy: claim?.by ?? null, note: null, claimHealth: claim?.health ?? null, claimHealthReason: null,
    claimSession: claim?.session ?? null, plan: 'p', color: '#000', unblocks: 0, unblocksPlans: [],
  } as NodeStatus
}

describe('agentsOn', () => {
  it('lists each agent once, with every node it holds', () => {
    const agents = agentsOn({
      nodes: [node('a', { by: 'codex', session: 's-1', health: 'held' }), node('b', { by: 'codex', session: 's-1', health: 'held' }), node('c')],
    })
    expect(agents).toEqual([{ sessionId: 's-1', agent: 'codex', health: 'held', nodes: ['a', 'b'] }])
  })

  it('reports an agent by its worst claim — one orphaned node makes an orphaning agent', () => {
    const [agent] = agentsOn({
      nodes: [node('a', { by: 'codex', session: 's-1', health: 'held' }), node('b', { by: 'codex', session: 's-1', health: 'orphaned' })],
    })
    expect(agent!.health).toBe('orphaned')
  })

  it('keeps an unlinked claim, by the name the agent gave, with no session to link to', () => {
    expect(agentsOn({ nodes: [node('a', { by: 'remote-bot' })] })).toEqual([
      { sessionId: null, agent: 'remote-bot', health: 'unlinked', nodes: ['a'] },
    ])
  })

  it('puts the agents worth a look first', () => {
    const agents = agentsOn({
      nodes: [node('a', { by: 'alpha', session: 's-1', health: 'held' }), node('b', { by: 'zulu', session: 's-2', health: 'stalled' })],
    })
    expect(agents.map((a) => a.agent)).toEqual(['zulu', 'alpha'])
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
