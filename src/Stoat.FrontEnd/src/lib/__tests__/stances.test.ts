import { describe, expect, it } from 'vitest'
import { blockerLine, withBlockers } from '@/lib/stances'

describe('a waiting card names its root blocker (stoat#233)', () => {
  it('leads with the first blocker, its class and why', () => {
    const node = { stance: 'waiting' as const, blockedBy: [{ id: 'p0-sdk', plan: 'net11', stance: 'you' as const, why: 'your go-ahead', holds: 142 }], blockedByTotal: 1 }

    expect(blockerLine(node)).toBe('waits on p0-sdk (✋ your go-ahead)')
    expect(withBlockers(node, 'no run observed')).toBe('waits on p0-sdk (✋ your go-ahead) — no run observed')
  })

  it('says how many others there were', () => {
    const blocker = { id: 'net11/p0-sdk', plan: 'net11', stance: 'held' as const, why: 'machine reserved', holds: 3 }

    expect(blockerLine({ blockedBy: [blocker], blockedByTotal: 4 })).toBe('waits on net11/p0-sdk (⏸ machine reserved) + 3 more')
  })

  it('leaves a card that names none as it was', () => {
    expect(blockerLine({ stance: 'moving' })).toBeNull()
    expect(withBlockers({}, 'running')).toBe('running')
  })
})
