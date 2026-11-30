import { afterEach, describe, expect, it } from 'vitest'
import {
  edgeKey,
  inLens,
  landsOnFirstCard,
  lensCounts,
  lensOf,
  lensParam,
  loadStalledDefault,
  openingLens,
  saveStalledDefault,
  stepIds,
  traceOf,
} from '@/lib/planLens'

describe('the plan lens (stoat#234)', () => {
  afterEach(() => localStorage.clear())

  it('reads a lens from the query, and leaves All out of the URL', () => {
    expect(lensOf('you')).toBe('you')
    expect(lensOf('stuck')).toBe('stuck')
    expect(lensOf('moving')).toBe('moving')
    expect(lensOf(undefined)).toBe('all')
    expect(lensOf('nonsense')).toBe('all')
    expect(lensParam('all')).toBeUndefined()
    expect(lensParam('you')).toBe('you')
  })

  it('puts broken and held together under Stuck, and a done card in no lens but All', () => {
    expect(inLens({ stance: 'you' }, 'you')).toBe(true)
    expect(inLens({ stance: 'broken' }, 'stuck')).toBe(true)
    expect(inLens({ stance: 'held' }, 'stuck')).toBe(true)
    expect(inLens({ stance: 'waiting' }, 'stuck')).toBe(false)
    expect(inLens({ stance: 'moving' }, 'moving')).toBe(true)
    expect(inLens({ stance: null }, 'you')).toBe(false)
    expect(inLens({ stance: null }, 'all')).toBe(true)

    expect(lensCounts([{ stance: 'you' }, { stance: 'broken' }, { stance: 'held' }, { stance: 'waiting' }, { stance: null }]))
      .toEqual({ all: 5, you: 1, stuck: 2, moving: 0 })
  })

  it('a stalled plan never opens with the cards that need you hidden among the rest, unless the person turned that off', () => {
    expect(openingLens(undefined, true, true, 3)).toBe('you')
    expect(openingLens(undefined, true, false, 3)).toBeNull()
    expect(openingLens(undefined, false, true, 3)).toBeNull()
    // The URL already says: a shared link, or a person's own pick, is never overridden.
    expect(openingLens('moving', true, true, 3)).toBeNull()
  })

  it('never opens a plan in a lens that would mute every card', () => {
    expect(openingLens(undefined, true, true, 0)).toBeNull()
  })

  it('lands on the first card when a page opens in a lens on the board, never under All or over a zoomed node (stoat#238)', () => {
    expect(landsOnFirstCard('you', 'graph', undefined)).toBe(true)
    expect(landsOnFirstCard('stuck', 'graph', null)).toBe(true)
    expect(landsOnFirstCard('all', 'graph', undefined)).toBe(false)
    expect(landsOnFirstCard('you', 'activity', undefined)).toBe(false)
    expect(landsOnFirstCard('you', 'graph', 'p0-sdk')).toBe(false)
  })

  it('remembers the stalled default per browser, on unless turned off', () => {
    expect(loadStalledDefault()).toBe(true)
    saveStalledDefault(false)
    expect(loadStalledDefault()).toBe(false)
    saveStalledDefault(true)
    expect(loadStalledDefault()).toBe(true)
  })

  it('traces a card to its root blockers along the paths that reach them, and nothing else', () => {
    // sdk ← tooling ← core ← pack ← card, and docs ← card, where sdk is the root blocker and docs is done and leads nowhere.
    const deps: Record<string, string[]> = { card: ['pack', 'docs'], pack: ['core'], core: ['tooling'], tooling: ['sdk'], sdk: [], docs: [] }
    const trace = traceOf('card', (id) => deps[id] ?? [], ['sdk'])

    expect([...trace.nodes].sort()).toEqual(['card', 'core', 'pack', 'sdk', 'tooling'])
    expect([...trace.edges].sort()).toEqual([
      edgeKey('core', 'pack'), edgeKey('pack', 'card'), edgeKey('sdk', 'tooling'), edgeKey('tooling', 'core'),
    ].sort())
  })

  it('lights nothing beyond the card for a blocker the page does not draw', () => {
    const trace = traceOf('card', (id) => (id === 'card' ? ['pack'] : []), ['elsewhere/sdk'])
    expect([...trace.nodes]).toEqual(['card'])
    expect(trace.edges.size).toBe(0)
  })

  it('steps by id, stopping at either end, and starts at the first from nowhere', () => {
    const ids = ['a', 'b', 'c']
    expect(stepIds(ids, null, 1)).toBe('a')
    expect(stepIds(ids, 'a', 1)).toBe('b')
    expect(stepIds(ids, 'c', 1)).toBe('c')
    expect(stepIds(ids, 'a', -1)).toBe('a')
    expect(stepIds(ids, 'gone', 1)).toBe('a')
    expect(stepIds([], 'a', 1)).toBeNull()
  })
})
