import { describe, expect, it } from 'vitest'
import type { PullRequest } from '@/stores/plans-store'
import { prAction, prLine, prLineText } from '../prLine'

function pr(overrides: Partial<PullRequest> = {}): PullRequest {
  return {
    number: 587, url: 'https://github.com/JasperFx/bobcat/pull/587', state: 'open', checks: 'success',
    checkCounts: { running: 0, passed: 6, failed: 0, total: 6 }, failingChecks: [], review: null, mergeable: 'mergeable',
    mergeState: 'clean', headSha: 'abc1234', mergedAt: null, base: 'main', ...overrides,
  }
}

describe('the PR line (stoat#130)', () => {
  it('reads a green, approved PR at a glance', () => {
    expect(prLineText(pr({ review: 'approved' }))).toBe('⇄ #587  open · CI ✓ 6/6 · review: approved')
  })

  it('names the failing check, which is what tells a person where to look (stoat#129)', () => {
    const line = prLine(pr({ number: 585, state: 'draft', checks: 'failure', failingChecks: ['test'],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line.map((x) => x.text)).toEqual(['draft', 'CI ✕ 1 failed (test)'])
    expect(line[1].tone).toBe('failed')
  })

  it('says a conflict before CI, because a conflicting PR cannot merge however green it is (stoat#132)', () => {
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

  it('names the failing test when the check does, so nobody goes digging through warnings for it (stoat#143)', () => {
    const line = prLine(pr({ checks: 'failure', failingChecks: ['test'], failingTests: ['RunBoard.shows_retries'],
      checkCounts: { running: 0, passed: 5, failed: 1, total: 6 } }))
    expect(line[1].text).toBe('CI ✕ 1 failed (test: RunBoard.shows_retries)')
  })

  it("says main is red, not this PR, when every check failing here fails on main too (stoat#143)", () => {
    const line = prLine(pr({
      checks: 'failure', failingChecks: ['test'], checkCounts: { running: 0, passed: 5, failed: 1, total: 6 }, redOnBase: true,
      baseRed: { branch: 'main', checks: ['test'], tests: ['Retries.count_twice'], since: '1a2b3c4d', sinceHeadline: 'Merge #639', sinceAt: '2026-10-16T19:00:00Z' },
    }))
    expect(line[1].text).toBe('main is red (Retries.count_twice), not this PR')
    expect(line[1].tone).toBe('running')
    expect(line[1].title).toContain("since 1a2b3c4 'Merge #639'")
  })
})


// stoat#195: an open PR is a card's next action, and it says whose move it is.
describe('prAction', () => {
  it('leads with the open PR and its link', () => {
    expect(prAction([pr()], 'manual-review')).toEqual({
      label: 'Open PR #587', href: 'https://github.com/JasperFx/bobcat/pull/587', move: 'Needs your merge', tone: null,
    })
  })

  it('never says a person is waited on for a PR the runner merges', () => {
    expect(prAction([pr()], 'merge-on-green')!.move).toBe('The runner will merge it')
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

describe('a PR in a repository with CI off on purpose (stoat#224)', () => {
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

describe('a conflict resolution with CI off (stoat#268)', () => {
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
    expect(prAction([{ ...resolved, resolvedUntested: false }], 'merge-on-green')!.move).toBe('The runner will merge it')
  })

  it('reads a green PR the same as ever with CI on, resolution or not', () => {
    expect(prLineText(pr({ resolvedAt: '1a2b3c4d5e6f70', resolvedUntested: false }))).toBe('⇄ #587  open · CI ✓ 6/6')
  })
})

describe('the fix budgets on the PR line (stoat#262)', () => {
  const budget = { fix: { used: 2, max: 2, pr: 587 }, rebase: { used: 1, max: 5, pr: 587 }, spent: [] }

  it('says rebase 1/5 and fix 2/2 on the line of the PR they were spent on, red once spent', () => {
    const line = prLine(pr({ mergeable: 'conflicting', mergeState: 'dirty' }), new Date(), null, budget)
    expect(line.map((x) => x.text)).toEqual(['open', 'conflicts with main', 'CI ✓ 6/6', 'rebase 1/5', 'fix 2/2'])
    expect(line[3].tone).toBe('running')
    expect(line[4].tone).toBe('failed')
    expect(prLineText(pr(), new Date(), null, { ...budget, fix: null })).toBe('⇄ #587  open · CI ✓ 6/6 · rebase 1/5')
  })

  it('says nothing on another PR, a merged one, or with no budget', () => {
    expect(prLineText(pr({ number: 590 }), new Date(), null, budget)).toBe('⇄ #590  open · CI ✓ 6/6')
    expect(prLine(pr({ state: 'merged' }), new Date(), null, budget).map((x) => x.text)).toEqual(['merged'])
    expect(prLineText(pr(), new Date(), null, null)).toBe('⇄ #587  open · CI ✓ 6/6')
  })
})
