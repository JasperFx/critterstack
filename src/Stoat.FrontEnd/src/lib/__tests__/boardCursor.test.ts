import { describe, expect, it } from 'vitest'
import { emptyHistory, nextBlocker, nextWhere, spatialMove, travel, visit, type BoardCell } from '@/lib/boardCursor'

describe('the board cursor (stoat#251)', () => {
  const order = ['a', 'b', 'c', 'd', 'e']
  const wanted = (ids: string[]) => (id: string) => ids.includes(id)

  it('n goes to the next card that needs you after the focus, wrapping round', () => {
    expect(nextWhere(order, 'b', wanted(['a', 'd']), 1)).toBe('d')
    expect(nextWhere(order, 'd', wanted(['a', 'd']), 1)).toBe('a')
    expect(nextWhere(order, 'b', wanted(['a', 'd']), -1)).toBe('a')
    expect(nextWhere(order, 'a', wanted(['a', 'd']), -1)).toBe('d')
  })

  it('starts at the top from nowhere, and stays on the one card when it is the only one', () => {
    expect(nextWhere(order, null, wanted(['c']), 1)).toBe('c')
    expect(nextWhere(order, 'gone', wanted(['e']), -1)).toBe('e')
    expect(nextWhere(order, 'c', wanted(['c']), 1)).toBe('c')
  })

  it('says nothing needs you when nothing does', () => {
    expect(nextWhere(order, 'a', wanted([]), 1)).toBeNull()
    expect(nextWhere([], null, wanted(['a']), 1)).toBeNull()
  })

  // Two bands. Band 0: a(0,0) b(1,0) c(1,1) d(3,0). Band 1: e(0,0) f(2,0).
  const cells: BoardCell[] = [
    { id: 'a', band: 0, slot: 0, row: 0 },
    { id: 'b', band: 0, slot: 1, row: 0 },
    { id: 'c', band: 0, slot: 1, row: 1 },
    { id: 'd', band: 0, slot: 3, row: 0 },
    { id: 'e', band: 1, slot: 0, row: 0 },
    { id: 'f', band: 1, slot: 2, row: 0 },
  ]

  it('left and right go to the nearest column that way in the band, never into another band', () => {
    expect(spatialMove(cells, 'a', 'right')).toBe('b')
    expect(spatialMove(cells, 'c', 'right')).toBe('d')
    expect(spatialMove(cells, 'd', 'left')).toBe('b')
    expect(spatialMove(cells, 'd', 'right')).toBeNull()
    expect(spatialMove(cells, 'e', 'left')).toBeNull()
  })

  it('up and down stay in the column, then go on to the next band from its near edge', () => {
    expect(spatialMove(cells, 'b', 'down')).toBe('c')
    expect(spatialMove(cells, 'c', 'up')).toBe('b')
    expect(spatialMove(cells, 'c', 'down')).toBe('e')
    expect(spatialMove(cells, 'd', 'down')).toBe('f')
    expect(spatialMove(cells, 'a', 'down')).toBe('e')
    expect(spatialMove(cells, 'e', 'up')).toBe('a')
    expect(spatialMove(cells, 'a', 'up')).toBeNull()
  })

  it('an arrow from nowhere lands on the first card', () => {
    expect(spatialMove(cells, null, 'down')).toBe('a')
  })

  it('[ and ] go back and forward through where the focus has been', () => {
    let history = emptyHistory()
    history = visit(history, null, 'a')
    history = visit(history, 'a', 'b')
    history = visit(history, 'b', 'c')

    const back = travel(history, 'c', 'back')!
    expect(back.id).toBe('b')
    const again = travel(back.history, 'b', 'back')!
    expect(again.id).toBe('a')
    expect(travel(again.history, 'a', 'back')).toBeNull()

    const forward = travel(again.history, 'a', 'forward')!
    expect(forward.id).toBe('b')
    expect(travel(forward.history, 'b', 'forward')!.id).toBe('c')
  })

  it('moving somewhere new forgets the way forward', () => {
    let history = visit(visit(emptyHistory(), 'a', 'b'), 'b', 'c')
    history = travel(history, 'c', 'back')!.history
    history = visit(history, 'b', 'z')
    expect(travel(history, 'z', 'forward')).toBeNull()
  })

  it('b goes round a card\'s blockers, one press at a time', () => {
    expect(nextBlocker(['x', 'y'], null)).toBe('x')
    expect(nextBlocker(['x', 'y'], 'x')).toBe('y')
    expect(nextBlocker(['x', 'y'], 'y')).toBe('x')
    expect(nextBlocker([], null)).toBeNull()
  })
})
