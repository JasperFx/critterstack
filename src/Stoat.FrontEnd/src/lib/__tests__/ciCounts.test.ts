import { describe, expect, it } from 'vitest'
import { ciRunning, ciShort, ciWords } from '../ciCounts'

describe('ciCounts', () => {
  it('reads an all-green PR as n/n', () => {
    expect(ciShort({ running: 0, passed: 4, failed: 0, total: 4 })).toBe('4/4')
  })

  it('shows what passed, failed and is running of the total, leaving out the zeros', () => {
    expect(ciShort({ running: 2, passed: 1, failed: 1, total: 4 })).toBe('1✓ 1✕ 2⟳ /4')
    expect(ciShort({ running: 3, passed: 0, failed: 0, total: 3 })).toBe('3⟳ /3')
  })

  it('says the counts in words for a tooltip', () => {
    expect(ciWords({ running: 2, passed: 1, failed: 1, total: 4 })).toBe('1 passed, 1 failed, 2 running of 4 checks')
    expect(ciWords({ running: 0, passed: 4, failed: 0, total: 4 })).toBe('4 passed of 4 checks')
  })

  it('knows CI is still running from the counts, else from the verdict', () => {
    expect(ciRunning({ checks: 'pending', checkCounts: { running: 0, passed: 3, failed: 0, total: 3 } })).toBe(false)
    expect(ciRunning({ checks: 'failure', checkCounts: { running: 1, passed: 1, failed: 1, total: 3 } })).toBe(true)
    expect(ciRunning({ checks: 'pending', checkCounts: null })).toBe(true)
    expect(ciRunning({ checks: 'success' })).toBe(false)
  })
})
