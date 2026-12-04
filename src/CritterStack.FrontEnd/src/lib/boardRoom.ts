/**
 * How tall the plan board's own scroller is (critterstack#13): its two scrollbars belong on screen. When the window has room for a
 * usable board under what stands above it (the header, the needs panel), the board ends at the window's bottom edge and the page
 * itself does not scroll. When it has not, the board takes the window's height under the sticky bars, which is what it has once the
 * page scrolls the board up to them. Pure: the page measures and passes the numbers.
 */
export const MIN_BOARD = 320

/**
 * @param windowHeight the window's inner height
 * @param topAtRest where the board's scroller starts on the page with the page scrolled to its top
 * @param stickyHeight what stands at the top of the window once the page scrolls: the needs bar, the views row, the board's tools
 * @param bottomGap what the page keeps under the board (its own bottom padding)
 */
export function boardRoom(windowHeight: number, topAtRest: number, stickyHeight: number, bottomGap: number, min: number = MIN_BOARD): number {
  const underBars = Math.max(min, Math.floor(windowHeight - stickyHeight))
  const atRest = Math.floor(windowHeight - topAtRest - bottomGap)
  return atRest >= min ? Math.min(atRest, underBars) : underBars
}
