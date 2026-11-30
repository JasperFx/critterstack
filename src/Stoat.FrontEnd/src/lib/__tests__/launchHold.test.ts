import { describe, expect, it } from 'vitest'
import { launchHold } from '@/lib/launchHold'

describe('launchHold', () => {
  it('says nothing for a node nothing holds, a node that is not ready, or one with no launch', () => {
    expect(launchHold({ ready: true, launch: { reason: 'next', detail: 'x' } })).toBeNull()
    expect(launchHold({ ready: true, launch: { reason: 'go-ahead', detail: 'x' } })).toBeNull()
    expect(launchHold({ ready: false, launch: { reason: 'exclusive', detail: 'x' } })).toBeNull()
    expect(launchHold({ ready: true, launch: null })).toBeNull()
  })

  it('badges a node an exclusive node holds back, and the exclusive node waiting for the machine to drain (stoat#221)', () => {
    const held = launchHold({ ready: true, launch: { reason: 'exclusive', detail: 'ready, but the machine is reserved for stress/stress, which is running alone' } })
    expect(held).toEqual({ kind: 'paused', label: 'machine reserved', title: 'ready, but the machine is reserved for stress/stress, which is running alone' })

    const draining = launchHold({ ready: true, launch: { reason: 'draining', detail: 'ready, and waiting for the machine to drain' } })
    expect(draining?.label).toBe('waiting to run alone')
  })

  it('badges a heavy node waiting for another plan\'s heavy work, and says who holds it (stoat#191)', () => {
    const detail = 'ready, and waiting on heavy, held by polecat/pc-gate for 41 minutes'
    const hold = launchHold({ ready: true, launch: { reason: 'machine-resource', detail } })
    expect(hold).toEqual({ kind: 'slot', label: 'waiting for heavy work', title: detail })
  })
})
