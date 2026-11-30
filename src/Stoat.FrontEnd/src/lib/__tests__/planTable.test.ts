import { describe, expect, it } from 'vitest'
import { stillSelected, tableGroupOf, tableRows, toggled, toggledAll } from '@/lib/planTable'

type Row = Parameters<typeof tableGroupOf>[0]

function row(overrides: Partial<Row> = {}): Row {
  return { stance: 'waiting', needs: [], question: null, status: 'open', claimedBy: null, prs: null, openPrs: null, claimHealth: null, kind: 'issue', checks: null, ...overrides } as Row
}

describe('the plan as a table (stoat#243)', () => {
  it('puts what needs a person or is stuck first', () => {
    expect(tableGroupOf(row({ stance: 'you' }))).toBe('attention')
    expect(tableGroupOf(row({ stance: 'broken' }))).toBe('attention')
    expect(tableGroupOf(row({ stance: 'held' }))).toBe('attention')
    expect(tableGroupOf(row({ stance: null, needs: ['go-ahead'] }))).toBe('attention')
    expect(tableGroupOf(row({ question: { id: 'q' } as never }))).toBe('attention')
  })

  it('then what is being worked: a live claim, a running gate, an open PR', () => {
    expect(tableGroupOf(row({ stance: 'moving' }))).toBe('active')
    expect(tableGroupOf(row({ claimHealth: 'held', claimedBy: 'claude' }))).toBe('active')
    expect(tableGroupOf(row({ stance: null, status: 'running', kind: 'test-run-gate' }))).toBe('active')
    expect(tableGroupOf(row({ prs: [{ state: 'open' }] as never }))).toBe('active')
  })

  it('a done card with a merged PR is the rest', () => {
    expect(tableGroupOf(row({ stance: null, status: 'done', prs: [{ state: 'merged' }] as never }))).toBe('rest')
    expect(tableGroupOf(row())).toBe('rest')
  })

  it('a done card still landing its PR is being worked, never the rest (stoat#261)', () => {
    expect(tableGroupOf(row({ stance: null, status: 'done', landing: { pr: 790 }, prs: [{ state: 'open' }] as never }))).toBe('active')
    expect(tableGroupOf(row({ stance: 'you', status: 'done', landing: { pr: 790 }, needs: ['merge'] }))).toBe('attention')
  })

  it('keeps the board\'s reading order inside each group', () => {
    const nodes = new Map<string, Row>([
      ['a', row()],
      ['b', row({ stance: 'you' })],
      ['c', row({ stance: 'moving' })],
      ['d', row({ stance: 'broken' })],
      ['e', row()],
    ])
    expect(tableRows(['a', 'b', 'c', 'd', 'e'], nodes)).toEqual([
      { group: 'attention', ids: ['b', 'd'] },
      { group: 'active', ids: ['c'] },
      { group: 'rest', ids: ['a', 'e'] },
    ])
    expect(tableRows(['a', 'b', 'c', 'd', 'e'], nodes, (id) => id !== 'b')[0]!.ids).toEqual(['d'])
  })

  it('selects one row, all in view, or clears when all were selected', () => {
    expect([...toggled(new Set(['a']), 'b')]).toEqual(['a', 'b'])
    expect([...toggled(new Set(['a']), 'a')]).toEqual([])
    expect([...toggledAll(new Set(['a']), ['a', 'b'])]).toEqual(['a', 'b'])
    expect([...toggledAll(new Set(['a', 'b']), ['a', 'b'])]).toEqual([])
  })

  it('a bulk action never reaches a row that left the table', () => {
    expect([...stillSelected(new Set(['a', 'gone']), ['a', 'b'])]).toEqual(['a'])
    const same = new Set(['a'])
    expect(stillSelected(same, ['a'])).toBe(same)
  })
})
