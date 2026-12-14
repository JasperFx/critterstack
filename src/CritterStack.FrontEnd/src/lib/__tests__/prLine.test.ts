import { describe, expect, it } from 'vitest'
import type { PullRequest } from '@/stores/plans-store'
import { movePart, prAction, prLine, prLineText } from '../prLine'

function pr(overrides: Partial<PullRequest> = {}): PullRequest {
  return {
    number: 587, url: 'https://github.com/JasperFx/bobcat/pull/587', state: 'open', checks: 'success',
    checkCounts: { running: 0, passed: 6, failed: 0, total: 6 }, failingChecks: [], review: null, mergeable: 'mergeable',
    mergeState: 'clean', headSha: 'abc1234', mergedAt: null, base: 'main', ...overrides,
  }
}

describe('the PR line', () => {
  it('reads a green, approved PR at a glance', () => {
    expect(prLineText(pr({ review: 'approved' }))).toBe('⇄ #587  open · CI ✓ 6/6 · review: approved')
  })

  it('names the failing check, which is what tells a person where to look', () => {
    const line = prLine(pr({ number: 585, state: 'draft', checks: 'failure', failingChecks: ['test'],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line.map((x) => x.text)).toEqual(['draft', 'CI ✕ 1 failed (test)'])
    expect(line[1].tone).toBe('failed')
  })

  it('says how a failed check ended when it was not a plain failure, so a cancelled job reads apart from a failing test', () => {
    const line = prLine(pr({ checks: 'failure', failingChecks: ['test', 'long-suite'],
      failedChecks: [{ name: 'test', conclusion: 'failure' }, { name: 'long-suite', conclusion: 'timed_out' }],
      checkCounts: { running: 0, passed: 4, failed: 2, total: 6 } }))
    expect(line[1].text).toBe('CI ✕ 2 failed (test, long-suite timed out)')
    expect(line[1].title).toBe('failing: test (failure), long-suite (timed out)')
  })

  it('reads passed when every failed check is one the repository lets end cancelled, and says which (critterstack#44)', () => {
    const line = prLine(pr({ checks: 'success', observedChecks: 'failure', failingChecks: ['CIRabbitMQ'],
      failedChecks: [{ name: 'CIRabbitMQ', conclusion: 'cancelled' }], mayCancel: [{ name: 'CIRabbitMQ', conclusion: 'cancelled' }],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line[1].tone).toBe('passed')
    expect(line[1].text).toContain('CI ✓')
    expect(line[1].text).toContain('(CIRabbitMQ cancelled, may cancel)')
  })

  it('reads passed when every failed check is one the repository lets fail, and still names it (critterstack#88)', () => {
    const line = prLine(pr({ checks: 'success', observedChecks: 'failure', failingChecks: ['ready-to-run (runtime-async watch)'],
      failedChecks: [{ name: 'ready-to-run (runtime-async watch)', conclusion: 'failure' }],
      mayFail: [{ name: 'ready-to-run (runtime-async watch)', conclusion: 'failure' }],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line[1].tone).toBe('passed')
    expect(line[1].text).toContain('CI ✓')
    expect(line[1].text).toContain('(ready-to-run (runtime-async watch) failure, may fail)')
  })

  it('says both lists when a PR passes on a check that may cancel and one that may fail', () => {
    const line = prLine(pr({ checks: 'success', observedChecks: 'failure', failingChecks: ['CIRabbitMQ', 'watch'],
      failedChecks: [{ name: 'CIRabbitMQ', conclusion: 'cancelled' }, { name: 'watch', conclusion: 'failure' }],
      mayCancel: [{ name: 'CIRabbitMQ', conclusion: 'cancelled' }], mayFail: [{ name: 'watch', conclusion: 'failure' }],
      checkCounts: { running: 0, passed: 4, failed: 2, total: 6 } }))
    expect(line[1].text).toContain('(CIRabbitMQ cancelled, may cancel; watch failure, may fail)')
  })

  it('still fails a PR with a failed check beside one that may cancel', () => {
    const line = prLine(pr({ checks: 'failure', failingChecks: ['test', 'CIRabbitMQ'],
      failedChecks: [{ name: 'test', conclusion: 'failure' }, { name: 'CIRabbitMQ', conclusion: 'cancelled' }],
      mayCancel: [{ name: 'CIRabbitMQ', conclusion: 'cancelled' }], checkCounts: { running: 0, passed: 4, failed: 2, total: 6 } }))
    expect(line[1].tone).toBe('failed')
  })

  it('says a conflict before CI, because a conflicting PR cannot merge however green it is', () => {
    const line = prLine(pr({ mergeable: 'conflicting', mergeState: 'dirty' }))
    expect(line.map((x) => x.text)).toEqual(['open', 'conflicts with main', 'CI ✓ 6/6'])
    expect(line[1].tone).toBe('failed')
    expect(prLine(pr({ mergeState: 'behind' }))[1].text).toBe('behind main')
  })

  it('keeps a merged PR as one line with when, and shows a closed-unmerged one in red', () => {
    const now = new Date('2026-10-16T18:00:00')
    const merged = prLine(pr({ state: 'merged', mergedAt: new Date('2026-10-16T16:28:00').toISOString() }), now)
    expect(merged).toEqual([{ text: 'merged 16:28', tone: 'passed' }])
    expect(prLine(pr({ state: 'closed' }))).toEqual([{ text: 'closed unmerged', tone: 'failed' }])
  })

  it('leaves CI out when the PR has none, rather than calling it pending', () => {
    expect(prLineText(pr({ checks: null, checkCounts: null }))).toBe('⇄ #587  open')
  })

  it('names the failing test when the check does, so nobody goes digging through warnings for it', () => {
    const line = prLine(pr({ checks: 'failure', failingChecks: ['test'], failingTests: ['RunBoard.shows_retries'],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line[1].text).toBe('CI ✕ 1 failed (test: RunBoard.shows_retries)')
  })

  it("says main is red, not this PR, when every check failing here fails on main too", () => {
    const line = prLine(pr({
      checks: 'failure', failingChecks: ['test'], checkCounts: { running: 0, passed: 5, failed: 1, total: 6 }, redOnBase: true,
      baseRed: { branch: 'main', checks: ['test'], tests: ['Retries.count_twice'], since: '1a2b3c4d', sinceHeadline: 'Merge #639', sinceAt: '2026-10-16T19:00:00Z' },
    }))
    expect(line[1].text).toBe('main is red (Retries.count_twice), not this PR')
    expect(line[1].tone).toBe('running')
    expect(line[1].title).toContain("since 1a2b3c4 'Merge #639'")
  })
})


// An open PR is a card's next action, and it says whose move it is.
describe('prAction', () => {
  it('leads with the open PR and its link', () => {
    expect(prAction([pr()], 'manual-review')).toEqual({
      label: 'Open PR #587', href: 'https://github.com/JasperFx/bobcat/pull/587', move: 'Needs your merge', tone: null,
    })
  })

  it('never says a person is waited on for a PR that merges on green', () => {
    expect(prAction([pr()], 'merge-on-green')!.move).toBe('Merges on green')
  })

  it('says what is holding a PR before it says whose move it is', () => {
    expect(prAction([pr({ mergeable: 'conflicting' })], 'manual-review')!.move).toBe('Conflicts: needs a rebase')
    expect(prAction([pr({ checks: 'failure', checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } })])!.move).toBe('CI failing')
    expect(prAction([pr({ checks: 'pending', checkCounts: { running: 2, passed: 4, failed: 0, total: 6 } })])!.move).toBe('CI running')
    expect(prAction([pr({ state: 'draft' })])!.move).toBe('Draft: not ready yet')
    expect(prAction([pr({ review: 'changes_requested' })])!.move).toBe('Changes requested')
  })

  it('leaves a merged or closed PR to the quiet line', () => {
    expect(prAction([pr({ state: 'merged' })])).toBeNull()
    expect(prAction([pr({ state: 'closed' })])).toBeNull()
    expect(prAction(null)).toBeNull()
  })

  it('finds the open PR among older ones', () => {
    expect(prAction([pr({ number: 1, state: 'merged' }), pr({ number: 2 })])!.label).toBe('Open PR #2')
  })
})

describe('a PR in a repository with CI off on purpose', () => {
  const off = { by: 'jeremy', at: '2026-11-05T15:00:00Z', reason: 'Actions queue', sentence: 'CI is off on purpose, set by jeremy: Actions queue' }

  it('says CI off where a PR with no checks would say nothing, so it never reads as waiting for them', () => {
    const parts = prLine(pr({ checks: null, checkCounts: null }), new Date(), off)
    expect(parts.find((x) => x.text === 'CI off')).toMatchObject({ tone: 'muted', title: off.sentence })
    expect(prLine(pr({ checks: null, checkCounts: null })).some((x) => x.text === 'CI off')).toBe(false)
  })

  it('still says what the checks said when some ran anyway', () => {
    expect(prLine(pr({ checks: 'success' }), new Date(), off).some((x) => x.text === 'CI off')).toBe(false)
  })
})

describe('a conflict resolution with CI off', () => {
  const off = { by: 'jeremy', at: '2026-11-12T09:00:00Z', reason: 'Actions queue', sentence: 'CI is off on purpose, set by jeremy: Actions queue' }
  const resolved = pr({ checks: null, checkCounts: null, headSha: '1a2b3c4d5e6f70', resolvedAt: '1a2b3c4d5e6f70', resolvedUntested: true })

  it('says the head was resolved and not tested, in the place CI off would go, on the same line', () => {
    expect(prLineText(resolved, new Date(), off)).toBe('⇄ #587  open · resolved at 1a2b3c4, not tested')
    expect(prLine(resolved, new Date(), off)[1]).toMatchObject({ tone: 'running' })
    expect(prLine(resolved, new Date(), off)[1].title).toContain(off.sentence)
    expect(prAction([resolved], 'merge-on-green')!.move).toBe('Resolution not tested')
  })

  it('says CI off again once the commit gate passed on the head', () => {
    expect(prLineText({ ...resolved, resolvedUntested: false }, new Date(), off)).toBe('⇄ #587  open · CI off')
    expect(prAction([{ ...resolved, resolvedUntested: false }], 'merge-on-green')!.move).toBe('Merges on green')
  })

  it('reads a green PR the same as ever with CI on, resolution or not', () => {
    expect(prLineText(pr({ resolvedAt: '1a2b3c4d5e6f70', resolvedUntested: false }))).toBe('⇄ #587  open · CI ✓ 6/6')
  })
})

describe('the PR said once (critterstack#64)', () => {
  it('names only the failing checks in the Table, with the tests in the part’s tip', () => {
    const red = pr({ checks: 'failure', failingChecks: ['CISqlite'], failingTests: ['SqliteTests.SqliteMessageStore_with_IdAndDestination_Identity'],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } })
    const ci = prLine(red, new Date(), null, true)[1]!
    expect(ci.text).toBe('CI ✕ 1 failed (CISqlite)')
    expect(ci.title).toContain('SqliteTests.SqliteMessageStore_with_IdAndDestination_Identity')
  })

  it('adds whose move it is only where the line does not already say it', () => {
    expect(movePart(pr(), 'manual-review')).toEqual({ text: 'your merge', tone: null })
    expect(movePart(pr(), 'merge-on-green')).toEqual({ text: 'merges on green', tone: 'muted' })
    expect(movePart(pr({ checks: 'failure' }), 'manual-review')).toBeNull()
    expect(movePart(pr({ mergeable: 'conflicting' }), 'manual-review')).toBeNull()
    expect(movePart(pr({ state: 'merged' }), 'manual-review')).toBeNull()
  })
})
