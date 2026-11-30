import { describe, expect, it } from 'vitest'
import { mergeAfterLine, mergeRank, withMergeAfter } from '@/lib/mergeOrder'
import type { MergeOrder } from '@/stores/plans-store'

/**
 * stoat#267: weasel#792 merged ahead of weasel#790, which it depends on, and made the TFM move conflict. The server says the order; the card leads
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
