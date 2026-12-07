import { describe, expect, it } from 'vitest'
import { mergeAfterLine, mergeRank, mergeRequestLine, withMergeAfter } from '@/lib/mergeOrder'
import type { MergeOrder } from '@/stores/plans-store'

/**
 * Weasel#792 merged ahead of weasel#790, which it depends on, and made the TFM move conflict. The server says the order; the card leads
 * its detail line with the words, in amber, on the line it already has.
 */
describe('mergeOrder', () => {
  const after: MergeOrder = {
    rank: 2,
    after: [{ node: 'weasel-tfm', pr: 790, url: 'https://github.com/JasperFx/weasel/pull/790', repository: 'JasperFx/weasel' }],
    words: 'after #790 (weasel-tfm): this depends on it',
  }

  it('a dependent’s merge says what it should follow first', () => {
    expect(mergeAfterLine({ mergeOrder: after })).toBe('after #790 (weasel-tfm): this depends on it')
    expect(withMergeAfter({ mergeOrder: after }, 'PR #792 open')).toBe('after #790 (weasel-tfm): this depends on it — PR #792 open')
    expect(mergeRank({ mergeOrder: after })).toBe(2)
  })

  it('a merge naming no open upstream says nothing, and one from an older server sorts last', () => {
    expect(mergeAfterLine({ mergeOrder: { rank: 0, after: [], words: null } })).toBeNull()
    expect(withMergeAfter({}, 'PR #796 open')).toBe('PR #796 open')
    expect(mergeRank({})).toBe(Number.MAX_SAFE_INTEGER)
  })
})

describe('a merge an agent asked critterstack for (critterstack#39)', () => {
  const request = { by: 'lead', requestedAt: '2026-12-07T00:00:00Z', pr: 5070 }

  it('says what a waiting request waits for, on the line the merge order uses', () => {
    expect(mergeAfterLine({ mergeRequest: { ...request, state: 'waiting', why: 'CI running on aaa1111' } })).toBe('⇉ merges when green: CI running on aaa1111')
  })

  it('says why critterstack stopped, so a person knows what to look at', () => {
    expect(mergeRequestLine({ ...request, state: 'refused', reason: 'gh pr merge refused: not mergeable' })).toBe('⇉ merge stopped: gh pr merge refused: not mergeable')
    expect(mergeRequestLine({ ...request, state: 'merging' })).toBe('⇉ merging #5070')
  })

  it('says nothing for a request that ended, or none', () => {
    expect(mergeRequestLine({ ...request, state: 'merged' })).toBeNull()
    expect(mergeRequestLine(null)).toBeNull()
  })
})
