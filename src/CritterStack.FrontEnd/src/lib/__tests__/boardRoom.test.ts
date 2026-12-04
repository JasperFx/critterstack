import { describe, expect, it } from 'vitest'
import { boardRoom, MIN_BOARD } from '@/lib/boardRoom'

/** The board's scroller fits the window, so both its scrollbars are on screen (critterstack#13). */
describe('the board in the window', () => {
  it('ends at the window\'s bottom edge when what stands above it leaves a usable board', () => {
    // A 900px window, the board starting 300px down the page, 20px kept under it.
    expect(boardRoom(900, 300, 96, 20)).toBe(580)
  })

  it('takes the window under the sticky bars when the room at rest is too small', () => {
    // A tall needs panel: the page scrolls the board up to the sticky bars, and the board then has the window under them.
    expect(boardRoom(900, 700, 96, 20)).toBe(804)
  })

  it('is never taller than the window under the sticky bars, and never shorter than a usable board', () => {
    expect(boardRoom(900, 0, 96, 0)).toBe(804)
    expect(boardRoom(300, 700, 96, 20)).toBe(MIN_BOARD)
  })
})
