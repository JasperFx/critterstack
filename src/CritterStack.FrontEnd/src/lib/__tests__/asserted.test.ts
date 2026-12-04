import { describe, expect, it } from 'vitest'
import { assertedFact, assertedLabel, assertedTitle, type AssertedObservation } from '@/lib/asserted'

const merge: AssertedObservation = {
  kind: 'pr-merged', subject: 'JasperFx/wolverine#5475', by: 'net11-lead', at: '2026-11-30T14:00:00Z', state: 'pending', note: 'merged on green',
}

/** A supervisor's asserted observation on a card: whose word it is, and what the sweep made of it. */
describe('asserted observations', () => {
  it('says the fact in a few words', () => {
    expect(assertedFact(merge)).toBe('#5475 merged')
    expect(assertedFact({ ...merge, kind: 'issue-closed', subject: 'JasperFx/wolverine#12' })).toBe('#12 closed')
    expect(assertedFact({ ...merge, kind: 'package-published', subject: 'nuget.org/WolverineFx@7.0.0', version: '7.0.0' })).toBe('WolverineFx 7.0.0 published')
  })

  it('marks a pending assertion as an agent\'s word that still counts', () => {
    expect(assertedLabel(merge)).toBe('≈ #5475 merged')
    expect(assertedTitle(merge)).toBe(
      'net11-lead said #5475 merged at 2026-11-30T14:00:00Z: merged on green. Asserted, not yet observed: it counts until the next sweep confirms or contradicts it.')
  })

  it('says what the sweep saw when it contradicted one, and that it no longer counts', () => {
    const contradicted = { ...merge, state: 'contradicted', judgedAt: '2026-11-30T14:01:00Z', detail: 'the sweep read JasperFx/wolverine#5475 and saw it open' }
    expect(assertedLabel(contradicted)).toBe('✗ #5475 merged?')
    expect(assertedTitle(contradicted)).toContain('Contradicted at 2026-11-30T14:01:00Z: the sweep read JasperFx/wolverine#5475 and saw it open. It no longer counts.')
  })
})
