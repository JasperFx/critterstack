import { describe, expect, it } from 'vitest'
import { liveAgents, mergePolicyIcon, PersonIcon, runningAgents, workingClaims } from '@/lib/machineControls'

describe('the machine in the top bar (stoat#236)', () => {
  it('counts the agents running now, and the live ones apart', () => {
    const sessions = [{ state: 'running' }, { state: 'running' }, { state: 'idle' }, { state: 'awaiting-input' }, { state: 'stopped' }]
    expect(runningAgents(sessions)).toBe(2)
    expect(liveAgents(sessions)).toBe(4)
  })

  it('counts a live claim whose agent is there as working, once per node, and never a stalled, orphaned or lapsed one (stoat#238)', () => {
    const now = Date.parse('2026-11-06T20:00:00Z')
    const live = '2026-11-06T20:30:00Z'
    const claim = (node: string, health: string, expiresAt = live) => ({ plan: 'train', node, health, expiresAt })
    expect(workingClaims({
      sessions: [
        { state: 'running', claims: [claim('wv-gate', 'held'), claim('pc-gate', 'stalled')] },
        { state: 'stopped', claims: [claim('fx-gate', 'orphaned')] },
        { state: 'running', claims: [claim('wv-gate', 'held'), claim('old', 'held', '2026-11-06T19:00:00Z')] },
      ],
      unlinkedClaims: [claim('marten-gate', 'unlinked')],
    }, now)).toBe(2)
    // This conversation, running and working no plan, is a session, never a claim.
    expect(workingClaims({ sessions: [{ state: 'running' }] }, now)).toBe(0)
    expect(workingClaims({}, now)).toBe(0)
  })

  it('gives merge policy icons of its own, never the person-step icon (stoat#238)', () => {
    expect(mergePolicyIcon('manual-review')).toBe('🔎')
    expect(mergePolicyIcon('merge-on-green')).toBe('🤖')
    expect(mergePolicyIcon(null)).toBe('🔎')
    expect([mergePolicyIcon('manual-review'), mergePolicyIcon('merge-on-green')]).not.toContain(PersonIcon)
  })
})
