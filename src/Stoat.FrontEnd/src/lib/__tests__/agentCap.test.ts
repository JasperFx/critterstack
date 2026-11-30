import { describe, expect, it } from 'vitest'
import { capLabel } from '@/lib/agentCap'

describe('capLabel', () => {
  it('says how much of the cap is in use', () => {
    expect(capLabel({ cap: 1, inUse: 1 })).toBe('1 of 1 agent')
    expect(capLabel({ cap: 3, inUse: 2 })).toBe('2 of 3 agents')
  })

  it('says when there is none', () => {
    expect(capLabel(null)).toBe('no agent cap')
  })
})
