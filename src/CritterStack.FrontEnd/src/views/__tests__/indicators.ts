/**
 * Every status indicator has a tip (critterstack#68): IndicatorTip carries it on `data-tip`, never a native title. A page's test lists
 * the classes its indicators wear, and this answers every one found on the page with no tip, so a new indicator without one fails.
 */
interface Found {
  element: { closest(selector: string): { getAttribute(name: string): string | null } | null; getAttribute(name: string): string | null }
  text(): string
}

export function untipped(root: { findAll(selector: string): Found[] }, selectors: string[]): string[] {
  return selectors.flatMap((selector) =>
    root.findAll(selector)
      .filter((x) => !x.element.closest('[data-tip]')?.getAttribute('data-tip'))
      .map((x) => `${selector} "${x.text().trim()}"`))
}

/** How many of them the page drew, so a test never passes on a page that drew none. */
export function drawn(root: { findAll(selector: string): Found[] }, selectors: string[]): number {
  return selectors.reduce((sum, selector) => sum + root.findAll(selector).length, 0)
}
