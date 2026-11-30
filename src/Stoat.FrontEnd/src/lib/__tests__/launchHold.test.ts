import { describe, expect, it } from 'vitest'
import { launchHold, type PlanRunner } from '@/lib/planRunners'

// stoat#176: a ready card under a paused runner says so, instead of "ready" with nothing coming.

function runner(state: string, paused: PlanRunner['paused'] = null, connected = true): PlanRunner {
  return {
    runnerId: 'ui-1', plan: 'ui', projectDir: '/code/bobcat', repository: 'JasperFx/bobcat', host: 'box', pid: 1,
    state, connected, registeredAt: '2026-10-26T14:00:00Z', lastSeenAt: '2026-10-26T14:12:00Z',
    running: [], callouts: [], detail: null, commands: [], paused, parallel: 2,
  }
}

describe('launchHold', () => {
  it('badges a ready node the status says the pause holds', () => {
    const hold = launchHold({ ready: true, launch: { reason: 'paused', detail: 'ready, and held by the pause: runner paused by stoat-ui at 2026-10-26 14:12Z' } }, null)
    expect(hold?.kind).toBe('paused')
    expect(hold?.label).toBe('paused')
    expect(hold?.title).toContain('stoat-ui')
  })

  it('badges a node the pushed status still calls next once the polled runner reads paused, naming who paused it', () => {
    const hold = launchHold({ ready: true, launch: { reason: 'next', detail: 'ready — the runner launches it on its next poll' } },
      runner('paused', { by: 'jeremy', at: '2026-10-26T14:12:00Z' }))
    expect(hold?.kind).toBe('paused')
    expect(hold?.title).toContain('paused by jeremy')
  })

  it('says nothing for a node the runner launches next, a node that is not ready, or one with no launch', () => {
    expect(launchHold({ ready: true, launch: { reason: 'next', detail: 'x' } }, runner('running'))).toBeNull()
    expect(launchHold({ ready: false, launch: { reason: 'paused', detail: 'x' } }, runner('paused'))).toBeNull()
    expect(launchHold({ ready: true, launch: null }, runner('paused'))).toBeNull()
  })

  it('a disconnected runner reading paused holds nothing the status does not', () => {
    expect(launchHold({ ready: true, launch: { reason: 'next', detail: 'x' } }, runner('paused', null, false))).toBeNull()
  })

  it('badges a node waiting for a slot', () => {
    const hold = launchHold({ ready: true, launch: { reason: 'waiting-for-slot', detail: 'ready, waiting for a slot (2/2 in use)' } }, runner('running'))
    expect(hold).toEqual({ kind: 'slot', label: 'waiting for a slot', title: 'ready, waiting for a slot (2/2 in use)' })
  })

  it('badges a node an exclusive node holds back, and the exclusive node waiting for the machine to drain (stoat#221)', () => {
    const held = launchHold({ ready: true, launch: { reason: 'exclusive', detail: 'ready, but the machine is reserved for stress/stress, which is running alone' } }, runner('running'))
    expect(held).toEqual({ kind: 'paused', label: 'machine reserved', title: 'ready, but the machine is reserved for stress/stress, which is running alone' })

    const draining = launchHold({ ready: true, launch: { reason: 'draining', detail: 'ready, and waiting for the machine to drain' } }, runner('running'))
    expect(draining?.label).toBe('waiting to run alone')
  })

  it('badges a heavy node waiting for another plan\'s heavy work, and says who holds it (stoat#191)', () => {
    const detail = 'ready, and waiting on heavy, held by polecat/pc-gate for 41 minutes'
    const hold = launchHold({ ready: true, launch: { reason: 'machine-resource', detail } }, runner('running'))
    expect(hold).toEqual({ kind: 'slot', label: 'waiting for heavy work', title: detail })
  })
})
