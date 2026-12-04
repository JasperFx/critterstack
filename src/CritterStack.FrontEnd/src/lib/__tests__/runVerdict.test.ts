import { describe, expect, it } from 'vitest'
import { ranNothing, verdictWords } from '../runVerdict'

const counts = (passed: number, failed = 0, passedOnRetry = 0, indeterminate = 0) =>
  ({ passed, failed, passedOnRetry, indeterminate, acceptanceFailing: null })

describe('ranNothing (bobcat#906)', () => {
  it('is a finished run whose counts say no test passed, failed, passed on retry or came out indeterminate', () => {
    expect(ranNothing({ finished: true, orphaned: false, counts: counts(0) })).toBe(true)
    expect(ranNothing({ finished: true, orphaned: false, counts: counts(1) })).toBe(false)
    expect(ranNothing({ finished: true, orphaned: false, counts: counts(0, 0, 1) })).toBe(false)
    expect(ranNothing({ finished: true, orphaned: false, counts: counts(0, 0, 0, 1) })).toBe(false)
  })

  it('never judges a run still going, an orphaned one or one whose counts nobody sent', () => {
    expect(ranNothing({ finished: false, orphaned: false, counts: counts(0) })).toBe(false)
    expect(ranNothing({ finished: true, orphaned: true, counts: counts(0) })).toBe(false)
    expect(ranNothing({ finished: true, orphaned: false, counts: null })).toBe(false)
  })

  it('says the server’s empty verdict in words, and every other verdict as itself', () => {
    expect(verdictWords('empty')).toBe('no tests ran')
    expect(verdictWords('passed')).toBe('passed')
  })
})
