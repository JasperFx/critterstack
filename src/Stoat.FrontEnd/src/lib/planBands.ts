import type { PlacedNode } from '@/lib/dagLayout'

/**
 * The plan board in horizontal bands, one per repository (stoat#235). Each band stacks the cards of its repository, keeping
 * their order within a column. A band's header is that repository's runner and controls. Pure: the page turns bands into
 * pixels with the same row arithmetic it always used.
 *
 * Since stoat#238 a band is compact: it lays out only the dependency columns its own cards occupy, in the plan's column order,
 * so a card's x is its `slot` in its band. With the columns shared by the whole plan, a 207-card plan was about 11,000 px wide
 * and most of every band was empty. Within a band a card is still right of everything it depends on; across bands an edge
 * may run right to left, which `edgeCurve` draws as an S.
 */
export interface BandCard {
  id: string
  /** The card's dependency column in the whole plan, as `layoutDag` placed it. */
  col: number
  /** The card's column within its band: its x. */
  slot: number
  /** The card's row within its band. */
  row: number
}

export interface Band {
  /** The repository, spelled as the node's pill (`NodeStatusView.Repository`); null is the plan-level band. */
  repository: string | null
  cards: BandCard[]
  /** The band's tallest column, in cards: its height in rows. */
  rows: number
  /** How many columns the band uses: its width in cards. */
  cols: number
}

/**
 * The order the bands read in: the server's upstream-first `repositoryOrder` (stoat#240, JasperFx above Marten above Wolverine), else, from a server
 * that predates it, the runner rows' order.
 */
export function bandOrder(status: { repositoryOrder?: string[]; runners?: { repository: string | null }[] } | null | undefined): (string | null)[] {
  if (status?.repositoryOrder?.length) return status.repositoryOrder
  return (status?.runners ?? []).map((r) => r.repository)
}

/**
 * Cards grouped by repository, in `order` (the server's upstream-first order, see `bandOrder`), then any other
 * repository alphabetically (a borrowed card's, say), and the plan-level band last. Within a band each column keeps the order
 * `layoutDag` gave it, so its barycenter sort still keeps edges short.
 */
export function bandLayout(placed: PlacedNode[], repositoryOf: (id: string) => string | null, order: (string | null)[] = []): Band[] {
  const groups = new Map<string | null, PlacedNode[]>()
  for (const card of placed) {
    const repository = repositoryOf(card.id)
    groups.set(repository, [...(groups.get(repository) ?? []), card])
  }

  const known = order.filter((x): x is string => x !== null)
  const rank = (repository: string | null): [number, string] => {
    if (repository === null) return [2, '']
    const at = known.indexOf(repository)
    return at >= 0 ? [0, String(at).padStart(6, '0')] : [1, repository.toLowerCase()]
  }
  const keys = [...groups.keys()].sort((a, b) => {
    const [ra, ka] = rank(a)
    const [rb, kb] = rank(b)
    return ra - rb || ka.localeCompare(kb)
  })

  return keys.map((repository) => {
    const members = groups.get(repository)!
    const byCol = new Map<number, PlacedNode[]>()
    for (const card of members) byCol.set(card.col, [...(byCol.get(card.col) ?? []), card])

    const cards: BandCard[] = []
    let rows = 0
    const columns = [...byCol.entries()].sort((a, b) => a[0] - b[0])
    columns.forEach(([col, column], slot) => {
      column.sort((a, b) => a.row - b.row).forEach((card, row) => cards.push({ id: card.id, col, slot, row }))
      rows = Math.max(rows, column.length)
    })
    return { repository, cards, rows, cols: columns.length }
  })
}

/**
 * The bands folded to their header line. A person folds a band (`folded`, one at a time or Collapse all), under any lens; and a lens
 * folds a band with no card at full strength (highlighted, or on a trace), since it says nothing the person asked to see (stoat#238).
 * A band a person opened (`open`, one at a time or Expand all) never folds, and neither does one whose runner has callouts (`open`
 * carries those too): a give-up or a drift must stay in sight.
 */
export function collapsedBands(
  bands: readonly Band[],
  lit: ReadonlySet<string>,
  lensOn: boolean,
  open: ReadonlySet<string | null>,
  folded: ReadonlySet<string | null> = new Set(),
): Set<string | null> {
  const collapsed = new Set<string | null>()
  for (const band of bands) {
    if (open.has(band.repository)) continue
    if (folded.has(band.repository)) collapsed.add(band.repository)
    else if (lensOn && !band.cards.some((card) => lit.has(card.id))) collapsed.add(band.repository)
  }
  return collapsed
}

/** The board's width in cards: its widest band, counting only bands that show their cards. */
export function boardCols(bands: readonly Band[], collapsed: ReadonlySet<string | null>): number {
  return Math.max(1, ...bands.filter((b) => !collapsed.has(b.repository)).map((b) => b.cols))
}

/**
 * An edge from the right of one card to the left of the next. Forward, the usual gentle curve; backward (a dependency in another
 * band can sit in a later slot than its dependent once bands are compact), an S that leaves right and arrives from the left.
 */
export function edgeCurve(x1: number, y1: number, x2: number, y2: number): string {
  const reach = Math.max(40, Math.abs(x2 - x1) / 2)
  return `M ${x1} ${y1} C ${x1 + reach} ${y1}, ${x2 - reach} ${y2}, ${x2} ${y2}`
}

/** A band's name on its header: the repository without its owner, which every band of one plan shares. */
export function bandName(repository: string | null): string {
  if (repository === null) return 'plan-level'
  const slash = repository.indexOf('/')
  return slash >= 0 ? repository.slice(slash + 1) : repository
}

/** "approve all 4 in polecat": the band header's go-ahead, named for the band it covers. */
export function bandApproveLabel(count: number, repository: string | null): string {
  return `approve all ${count} in ${bandName(repository)}`
}
