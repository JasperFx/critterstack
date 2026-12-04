import { describe, expect, it } from 'vitest'
import { lastSaidWords } from '../lastSaid'

describe('lastSaidWords (critterstack#66)', () => {
  it('says when the agent last said its line, and nothing with no line', () => {
    const now = Date.parse('2026-12-03T12:04:00Z')
    expect(lastSaidWords({ text: 'Batch 8 is pushed (8a33dcc..27c3e56).', at: '2026-12-03T12:00:00Z' }, now)).toMatch(/^said .+: Batch 8 is pushed \(8a33dcc\.\.27c3e56\)\.$/)
    expect(lastSaidWords(null, now)).toBeNull()
    expect(lastSaidWords({ text: '', at: '2026-12-03T12:00:00Z' }, now)).toBeNull()
  })
})
