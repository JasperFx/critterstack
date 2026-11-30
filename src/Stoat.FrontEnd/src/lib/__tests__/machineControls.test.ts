import { describe, expect, it } from 'vitest'
import {
  liveAgents, machineHeld, machineLimit, machineLimitLabel, mergePolicyIcon, PersonIcon, runningAgents, workingClaims,
} from '@/lib/machineControls'
import type { PlanStatus, SessionLimit } from '@/stores/plans-store'

const limit = (over: Partial<SessionLimit> = {}): SessionLimit => ({
  scope: 'machine', limit: 3, inUse: 1, by: 'jeremy', at: '2026-11-06T12:00:00Z', full: false, sentence: '', ...over,
})

const status = (limits: SessionLimit[]): PlanStatus => ({ limits } as unknown as PlanStatus)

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

  it('reads the machine limit from whichever plan status carries it, and none when no status does', () => {
    expect(machineLimit({ a: status([limit({ scope: 'JasperFx/marten' })]), b: status([limit()]) })?.scope).toBe('machine')
    expect(machineLimit({ a: status([limit({ scope: 'JasperFx/marten' })]), b: null })).toBeNull()
  })

  it('gives merge policy icons of its own, never the person-step icon (stoat#238)', () => {
    expect(mergePolicyIcon('manual-review')).toBe('🔎')
    expect(mergePolicyIcon('merge-on-green')).toBe('🤖')
    expect(mergePolicyIcon(null)).toBe('🔎')
    expect([mergePolicyIcon('manual-review'), mergePolicyIcon('merge-on-green')]).not.toContain(PersonIcon)
  })

  it('says a hold as on, a limit as its use, and the limit a release brings back', () => {
    expect(machineHeld(limit({ limit: 0 }))).toBe(true)
    expect(machineHeld(null)).toBe(false)
    expect(machineLimitLabel(null)).toBe('∞')
    expect(machineLimitLabel(limit())).toBe('1 of 3')
    expect(machineLimitLabel(limit({ limit: 0, previous: 4 }))).toBe('limit 4 when released')
  })
})
