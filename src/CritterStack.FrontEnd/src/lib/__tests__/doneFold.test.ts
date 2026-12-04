import { describe, expect, it } from 'vitest'
import { doneParam, foldedDone, foldedWords, isFinished, loadShowDone, saveShowDone, showsDone, type Foldable } from '@/lib/doneFold'

/**
 * Finished work folded out of the graph (critterstack#13): with Done off, a done card that feeds no unfinished work folds, one that
 * does stays as context, and the page says how many folded.
 */
function card(overrides: Partial<Foldable> = {}): Foldable {
  return { status: 'done', landing: null, needs: [], stance: null, ...overrides }
}

describe('folding finished work', () => {
  it('a done card is finished only when nothing is landing and nobody owes it anything', () => {
    expect(isFinished(card())).toBe(true)
    expect(isFinished(card({ status: 'open' }))).toBe(false)
    expect(isFinished(card({ landing: { pr: 790 } }))).toBe(false)
    expect(isFinished(card({ needs: ['align'] }))).toBe(false)
    expect(isFinished(card({ stance: 'you' }))).toBe(false)
    expect(isFinished(card({ stance: 'broken' }))).toBe(false)
  })

  it('folds a done card that feeds no unfinished work, and keeps a done card unfinished work depends on', () => {
    // old → base → work (open), and lone stands on its own.
    const nodes = new Map<string, Foldable>([
      ['old', card()],
      ['base', card()],
      ['work', card({ status: 'open' })],
      ['lone', card()],
    ])
    const deps: Record<string, string[]> = { base: ['old'], work: ['base'] }

    const folded = foldedDone([...nodes.keys()], nodes, (id) => deps[id] ?? [])

    expect([...folded].sort()).toEqual(['lone', 'old'])
    expect(folded.has('base')).toBe(false)
    expect(folded.has('work')).toBe(false)
  })

  it('never folds a done card that something still owing a person depends on, nor that card itself', () => {
    const nodes = new Map<string, Foldable>([
      ['publish', card()],
      ['pin', card({ needs: ['align'], stance: 'you' })],
    ])
    const folded = foldedDone([...nodes.keys()], nodes, (id) => (id === 'pin' ? ['publish'] : []))
    expect(folded.size).toBe(0)
  })

  it('a dependency the page does not draw changes nothing', () => {
    const nodes = new Map<string, Foldable>([['done', card()]])
    expect([...foldedDone(['done'], nodes, () => ['elsewhere/gone'])]).toEqual(['done'])
  })

  it('folds done cards unless this browser turned Done on, and a link\'s ?done= wins for its page', () => {
    expect(showsDone(undefined, false)).toBe(false)
    expect(showsDone(undefined, true)).toBe(true)
    expect(showsDone('on', false)).toBe(true)
    expect(showsDone('off', true)).toBe(false)
    expect(doneParam(true)).toBe('on')
    expect(doneParam(false)).toBe('off')
  })

  it('remembers the choice in this browser, off until a person turns it on', () => {
    localStorage.clear()
    expect(loadShowDone()).toBe(false)
    saveShowDone(true)
    expect(loadShowDone()).toBe(true)
    saveShowDone(false)
    expect(loadShowDone()).toBe(false)
    localStorage.clear()
  })

  it('says how many folded, and nothing when none did', () => {
    expect(foldedWords(0)).toBeNull()
    expect(foldedWords(1)).toBe('1 done card folded: it feeds no unfinished work')
    expect(foldedWords(12)).toBe('12 done cards folded: none of them feeds unfinished work')
  })
})
