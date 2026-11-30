/**
 * A version diamond on a consume node's pin (stoat#231): an upstream release in the plan needs this package at a higher
 * version than this repository pins, so NuGet lifts it under the projects that take that release. The server's own
 * sentences; the card leads with them, so a one-line clamp still shows the warning, and never changes the status.
 */

interface SkewedNode {
  versionSkew?: string[] | null
}

/** The card's warning line, `⚠ Polecat 5.49.0 needs JasperFx ≥ 2.100.1; …`, or null when the pin is not skewed. */
export function skewLine(node: SkewedNode): string | null {
  return node.versionSkew?.length ? `⚠ ${node.versionSkew.join(' · ')}` : null
}

/** The card's detail line: the warning first, then what the evidence said. */
export function withSkew(node: SkewedNode, said: string): string {
  const line = skewLine(node)
  return line === null ? said : said ? `${line} — ${said}` : line
}
