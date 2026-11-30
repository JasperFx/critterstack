import { describe, expect, it } from 'vitest'
import { proofLine, proofWarns, withProof } from '@/lib/gateProof'

/** stoat#228: a done gate says which commit it proved, and whether the tree was dirty when it did. */
describe('proofLine', () => {
  const gate = { kind: 'test-run-gate', status: 'done', proof: { commit: '96b9202abcdef', dirty: true } }

  it('a gate whose proof is dirty never shows a bare check', () => {
    expect(proofLine(gate)).toBe('proven at 96b9202 · dirty')
    expect(proofWarns(gate)).toBe(true)
    expect(withProof(gate, 'all 1 steps passed under critterstack gate exec')).toBe(
      'proven at 96b9202 · dirty — all 1 steps passed under critterstack gate exec',
    )
  })

  it('says the commit of a clean pass, and warns of nothing', () => {
    const clean = { ...gate, proof: { commit: '96b9202abcdef', dirty: false } }
    expect(proofLine(clean)).toBe('proven at 96b9202')
    expect(proofWarns(clean)).toBe(false)
  })

  it('is only a done gate with a proof', () => {
    expect(proofLine({ ...gate, status: 'stale' })).toBeNull()
    expect(proofLine({ ...gate, kind: 'issue' })).toBeNull()
    expect(proofLine({ kind: 'test-run-gate', status: 'done', proof: null })).toBeNull()
    expect(withProof({ kind: 'issue', status: 'done' }, 'closed')).toBe('closed')
  })
})
