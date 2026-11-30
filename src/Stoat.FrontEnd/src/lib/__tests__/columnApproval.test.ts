import { describe, expect, it } from 'vitest'
import type { NodeStatus } from '@/stores/plans-store'
import { approvalPrompt, cardApprovals, skippedMessage, withdrawalPrompt } from '@/lib/columnApproval'

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: id, status: 'open', ready: true, ref: null, detail: null, observedTitle: null,
    assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null, claimedBy: null,
    note: null, claimHealth: null, claimHealthReason: null, claimSession: null, approvedForAgents: null,
    plan: 'bobcat-1-0', color: '#000', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

const approved = { by: 'jeremy', at: '2026-10-16T10:00:00Z' }

describe('cardApprovals', () => {
  it('collects a set\'s approvable and approved cards in board order, and only the plan\'s own', () => {
    const nodes = [
      node('results-json', { approvable: true }),
      node('cell-converters', { approvable: true }),
      node('step-logs', { approvedForAgents: approved }),
      node('done', { status: 'done', approvedForAgents: approved }),
      node('unbound', { status: 'unrealized' }),
      node('borrowed', { plan: 'jasperfx', approvable: true }),
      node('later', { approvable: true }),
    ]
    const placed = [
      { id: 'cell-converters', col: 0, row: 1 },
      { id: 'results-json', col: 0, row: 0 },
      { id: 'step-logs', col: 0, row: 2 },
      { id: 'done', col: 0, row: 3 },
      { id: 'unbound', col: 0, row: 4 },
      { id: 'jasperfx/borrowed', col: 1, row: 0 },
      { id: 'later', col: 2, row: 0 },
    ]
    const byId = new Map(nodes.map((n) => [n.plan === 'bobcat-1-0' ? n.id : `${n.plan}/${n.id}`, n]))

    expect(cardApprovals(placed, byId, 'bobcat-1-0')).toEqual({ approvable: ['results-json', 'cell-converters', 'later'], approved: ['step-logs'] })
  })

  it('reads approvable from the server and never decides it here', () => {
    // An issue that looks approvable by every field the page could see, but the server said no.
    const byId = new Map([['x', node('x', { approvable: false })]])
    expect(cardApprovals([{ id: 'x', col: 0, row: 0 }], byId, 'bobcat-1-0')).toEqual({ approvable: [], approved: [] })
  })
})

describe('the prompts', () => {
  it('name every card', () => {
    expect(approvalPrompt(['results-json', 'cell-converters'])).toBe('Approve 2 cards for agents: results-json, cell-converters?')
    expect(approvalPrompt(['one'])).toBe('Approve 1 card for agents: one?')
    expect(withdrawalPrompt(['a', 'b'])).toContain('from 2 cards: a, b?')
  })

  it('say what the server skipped, and nothing when it skipped nothing', () => {
    expect(skippedMessage([{ node: 'html', reason: 'already done' }])).toBe('Not approved: html (already done)')
    expect(skippedMessage([])).toBeNull()
    expect(skippedMessage(undefined)).toBeNull()
  })
})
