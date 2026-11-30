import { describe, expect, it } from 'vitest'
import { claimAlarm, detailText, detailTitle, detailWarns, gateRow, liveProgress, progressWidth } from '@/lib/cardProgress'
import type { NodeStatus } from '@/stores/plans-store'

/** The card's progress helpers (stoat#273): what NodeCardBody draws, from a NodeStatus and the run store's lookup alone. */
function node(overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id: 'n', kind: 'issue', title: 'N', status: 'open', ready: false, ref: null, detail: null, observedTitle: null, assignees: null,
    openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null, claimedBy: null, note: null, claimHealth: null,
    claimHealthReason: null, claimSession: null, approvedForAgents: null, merge: null, plan: 'p', color: '#000', unblocks: 0, unblocksPlans: [],
    ...overrides,
  }
}

const snapshot = { runId: 'run-1', done: 3, total: 12, inFlight: 1, stalled: 0, longest: null }

describe('cardProgress', () => {
  it('reads a running step the run store has never seen from the snapshot the status carried', () => {
    const gate = node({ kind: 'test-run-gate', status: 'running', steps: [{ id: 'core', title: null, run: null, state: 'running', exitCode: null, at: null, runId: 'run-1', progress: snapshot }] })
    const asked: string[] = []
    const progress = liveProgress(gate, (id) => { asked.push(id); return undefined })
    expect(asked).toEqual(['run-1'])
    expect(progress?.done).toBe(3)
    expect(progressWidth(progress!)).toBe('25%')
    expect(gateRow(gate, progress)).toBe(true)
  })

  it('has no live count for anything but a running gate', () => {
    expect(liveProgress(node({ status: 'running' }), () => undefined)).toBeNull()
    expect(liveProgress(node({ kind: 'test-run-gate', status: 'done' }), () => undefined)).toBeNull()
    expect(gateRow(node({ kind: 'test-run-gate' }), null)).toBe(false)
  })

  it('badges only a stalled or orphaned claim', () => {
    expect(['held', 'stalled', 'orphaned', 'unlinked', null].map((h) => claimAlarm(node({ claimHealth: h })))).toEqual([null, 'stalled', 'orphaned', null, null])
  })

  it('leads the detail with the red base a merge broke, and warns', () => {
    const broke = node({
      status: 'done', detail: 'closed by #802',
      brokeBase: { repo: 'o/r', branch: 'main', commit: 'def5678901', pr: 802, url: 'u', checks: ['build'], tests: [], since: '2026-11-12T07:00:00Z' },
    })
    expect(detailText(broke)).toMatch(/^merged #802 · main red since def5678/)
    expect(detailTitle(broke).split('\n').length).toBeGreaterThan(1)
    expect(detailWarns(broke)).toBe(true)
    expect(detailWarns(node({ detail: 'open' }))).toBe(false)
  })
})
