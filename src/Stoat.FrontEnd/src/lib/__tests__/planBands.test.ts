import { describe, expect, it } from 'vitest'
import { bandApproveLabel, bandLayout, bandName, bandOrder, boardCols, collapsedBands, edgeCurve } from '@/lib/planBands'

describe('the plan board in bands', () => {
  const repositories: Record<string, string | null> = {
    sdk: null,
    'jfx-pack': 'JasperFx/jasperfx',
    'marten-take': 'JasperFx/marten',
    'polecat-take': 'JasperFx/polecat',
    'marten-gate': 'JasperFx/marten',
    'borrowed/x': 'JasperFx/weasel',
  }

  it('keeps every card in its column and stacks each repository in its own band, in the plan\'s repository order', () => {
    const bands = bandLayout(
      [
        { id: 'sdk', col: 0, row: 0 },
        { id: 'jfx-pack', col: 0, row: 1 },
        { id: 'marten-take', col: 1, row: 0 },
        { id: 'polecat-take', col: 1, row: 1 },
        { id: 'marten-gate', col: 1, row: 2 },
        { id: 'borrowed/x', col: 0, row: 2 },
      ],
      (id) => repositories[id] ?? null,
      ['JasperFx/marten', 'JasperFx/jasperfx', 'JasperFx/polecat', null],
    )

    // The plan's order first, then any other repository, then the plan-level band.
    expect(bands.map((b) => b.repository)).toEqual(['JasperFx/marten', 'JasperFx/jasperfx', 'JasperFx/polecat', 'JasperFx/weasel', null])
    expect(bands[0]).toEqual({
      repository: 'JasperFx/marten',
      cards: [{ id: 'marten-take', col: 1, slot: 0, row: 0 }, { id: 'marten-gate', col: 1, slot: 0, row: 1 }],
      rows: 2,
      cols: 1,
    })
    expect(bands[4]).toEqual({ repository: null, cards: [{ id: 'sdk', col: 0, slot: 0, row: 0 }], rows: 1, cols: 1 })
  })

  it('lays a band out on only the columns its own cards use, in the plan\'s column order', () => {
    // ai-skills on critter-stack-net11: its cards sat in plan columns 15, 16 and 29, about 4,700 px from the left edge.
    const [band] = bandLayout(
      [
        { id: 'skill-unions', col: 15, row: 0 },
        { id: 'skill-marten', col: 16, row: 3 },
        { id: 'skill-wolverine', col: 16, row: 1 },
        { id: 'skill-release', col: 29, row: 0 },
      ],
      () => 'JasperFx/ai-skills',
    )

    expect(band.cols).toBe(3)
    expect(band.cards.map((c) => [c.id, c.slot, c.row])).toEqual([
      ['skill-unions', 0, 0],
      ['skill-wolverine', 1, 0],
      ['skill-marten', 1, 1],
      ['skill-release', 2, 0],
    ])
  })

  it('makes the board as wide as its widest open band', () => {
    const bands = bandLayout(
      [
        { id: 'a', col: 0, row: 0 },
        { id: 'b', col: 4, row: 0 },
        { id: 'c', col: 9, row: 0 },
        { id: 'd', col: 2, row: 0 },
      ],
      (id) => (id === 'd' ? 'JasperFx/weasel' : 'JasperFx/wolverine'),
    )

    expect(boardCols(bands, new Set())).toBe(3)
    expect(boardCols(bands, new Set(['JasperFx/wolverine']))).toBe(1)
    expect(boardCols([], new Set())).toBe(1)
  })
})

describe('bands folded under a lens', () => {
  const bands = bandLayout(
    [
      { id: 'wv-sdk', col: 0, row: 0 },
      { id: 'wv-take', col: 1, row: 0 },
      { id: 'weasel-take', col: 1, row: 1 },
      { id: 'sdk', col: 0, row: 1 },
    ],
    (id) => (id.startsWith('wv') ? 'JasperFx/wolverine' : id.startsWith('weasel') ? 'JasperFx/weasel' : null),
  )

  it('folds every band with no card at full strength, and only under a lens', () => {
    expect(collapsedBands(bands, new Set(['wv-sdk']), true, new Set())).toEqual(new Set(['JasperFx/weasel', null]))
    expect(collapsedBands(bands, new Set(['wv-sdk']), false, new Set())).toEqual(new Set())
  })

  it('never folds a band a person opened', () => {
    expect(collapsedBands(bands, new Set(['wv-sdk']), true, new Set(['JasperFx/weasel']))).toEqual(new Set([null]))
  })

  it('folds the bands a person folded under any lens, All included (Collapse all)', () => {
    const everyBand = new Set(bands.map((b) => b.repository))
    expect(collapsedBands(bands, new Set(), false, new Set(), everyBand)).toEqual(everyBand)
    expect(collapsedBands(bands, new Set(['wv-sdk']), true, new Set(), new Set(['JasperFx/wolverine']))).toContain('JasperFx/wolverine')
  })

  it('never folds a band a person opened or one calling out, even after Collapse all', () => {
    const everyBand = new Set(bands.map((b) => b.repository))
    expect(collapsedBands(bands, new Set(), false, new Set(['JasperFx/weasel']), everyBand)).not.toContain('JasperFx/weasel')
  })

  it('opens every band under a lens once a person opened them all (Expand all)', () => {
    const everyBand = new Set(bands.map((b) => b.repository))
    expect(collapsedBands(bands, new Set(['wv-sdk']), true, everyBand)).toEqual(new Set())
  })

  it('counts a traced card as lit, so a trace never runs into a folded band', () => {
    expect(collapsedBands(bands, new Set(['wv-sdk', 'sdk']), true, new Set())).toEqual(new Set(['JasperFx/weasel']))
  })
})

describe('an edge between two cards', () => {
  it('runs forward as a gentle curve between the two cards', () => {
    expect(edgeCurve(260, 50, 572, 150)).toBe('M 260 50 C 416 50, 416 150, 572 150')
  })

  it('runs backward as an S that leaves to the right and arrives from the left', () => {
    // A dependency in another band can sit in a later slot than its dependent once bands are compact.
    expect(edgeCurve(572, 50, 0, 900)).toBe('M 572 50 C 858 50, -286 900, 0 900')
  })

  it('never bends tighter than 40 px, however close the cards are', () => {
    expect(edgeCurve(260, 10, 272, 10)).toBe('M 260 10 C 300 10, 232 10, 272 10')
  })

  it('names a band without its owner, and the plan-level one plainly', () => {
    expect(bandName('JasperFx/polecat')).toBe('polecat')
    expect(bandName(null)).toBe('plan-level')
    expect(bandApproveLabel(4, 'JasperFx/polecat')).toBe('approve all 4 in polecat')
  })
})

describe('the bands read upstream first', () => {
  it("takes the server's repositoryOrder", () => {
    const status = { repositoryOrder: ['JasperFx/jasperfx', 'JasperFx/marten', 'JasperFx/wolverine'] }
    expect(bandOrder(status)).toEqual(['JasperFx/jasperfx', 'JasperFx/marten', 'JasperFx/wolverine'])
  })

  it('names no order when the status carries none', () => {
    expect(bandOrder({})).toEqual([])
    expect(bandOrder(null)).toEqual([])
  })

  it('keeps a band for a repository whose every card is folded away, in its place in the order', () => {
    const bands = bandLayout(
      [{ id: 'marten-take', col: 1, row: 0 }],
      () => 'JasperFx/marten',
      ['JasperFx/jasperfx', 'JasperFx/marten'],
      ['JasperFx/jasperfx'],
    )
    expect(bands.map((b) => b.repository)).toEqual(['JasperFx/jasperfx', 'JasperFx/marten'])
    expect(bands[0]).toEqual({ repository: 'JasperFx/jasperfx', cards: [], rows: 0, cols: 0 })
  })
})
