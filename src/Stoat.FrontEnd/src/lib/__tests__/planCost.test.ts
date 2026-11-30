import { describe, expect, it } from 'vitest'
import { costLabel, tokens } from '@/lib/planCost'

// stoat#183: tokens for a person, since a worker's cache reads run to hundreds of millions.
describe('tokens', () => {
  it('keeps a small count whole and shortens the rest', () => {
    expect(tokens(840)).toBe('840')
    expect(tokens(12_400)).toBe('12.4K')
    expect(tokens(270_100_000)).toBe('270.1M')
  })
})

// stoat#178: a plan's running cost on its page, from the per-attempt cost the runner reports.
describe('costLabel', () => {
  it('says the total and how many attempts it is over', () => {
    expect(costLabel({ spentUsd: 22.98, costedAttempts: 2 })).toBe('$22.98 · 2 attempts')
    expect(costLabel({ spentUsd: 0.5, costedAttempts: 1 })).toBe('$0.50 · 1 attempt')
  })

  it('says nothing before any attempt reported a cost', () => {
    expect(costLabel({ spentUsd: null, costedAttempts: 0 })).toBeNull()
    expect(costLabel({})).toBeNull()
    expect(costLabel(null)).toBeNull()
  })
})
