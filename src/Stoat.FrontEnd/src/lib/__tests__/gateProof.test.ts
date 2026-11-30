import { describe, expect, it } from 'vitest'
import { proofLine, proofWarns, withProof } from '@/lib/gateProof'

/**
 * stoat#228: a done gate says which commit it proved. jfx-gate on nov-5-releases passed at 96b9202 with uncommitted
 * changes, 22 commits behind main, and its card showed a bare ✓.
 */
describe('proofLine', () => {
  const gate = { kind: 'test-run-gate', status: 'done', proof: { commit: '96b9202abcdef', dirty: true, branch: 'main', behind: 22 } }

  it('a gate whose proof is behind its release branch never shows a bare check', () => {
    expect(proofLine(gate)).toBe('proven at 96b9202 · dirty · 22 behind main')
    expect(proofWarns(gate)).toBe(true)
    expect(withProof(gate, 'all 1 steps passed under stoat gate exec')).toBe(
      'proven at 96b9202 · dirty · 22 behind main — all 1 steps passed under stoat gate exec',
    )
  })

  it('says the commit before a runner has measured it, and warns only for what it knows', () => {
    const unmeasured = { ...gate, proof: { commit: '96b9202abcdef', dirty: false } }
    expect(proofLine(unmeasured)).toBe('proven at 96b9202')
    expect(proofWarns(unmeasured)).toBe(false)

    const atTip = { ...gate, proof: { commit: '96b9202abcdef', dirty: false, branch: 'main', behind: 0 } }
    expect(proofLine(atTip)).toBe('proven at 96b9202')
    expect(proofWarns(atTip)).toBe(false)
  })

  it('is only a done gate with a proof', () => {
    expect(proofLine({ ...gate, status: 'stale' })).toBeNull()
    expect(proofLine({ ...gate, kind: 'issue' })).toBeNull()
    expect(proofLine({ kind: 'test-run-gate', status: 'done', proof: null })).toBeNull()
    expect(withProof({ kind: 'issue', status: 'done' }, 'closed')).toBe('closed')
  })
})
