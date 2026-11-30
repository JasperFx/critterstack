import { describe, expect, it } from 'vitest'
import { activityWords, ciCell, lastActivityAt, needsPerson, stillSelected, tableGroupOf, tableRows, toggled, toggledAll } from '@/lib/planTable'

type Row = Parameters<typeof tableGroupOf>[0]

function row(overrides: Partial<Row> = {}): Row {
  return { stance: 'waiting', needs: [], question: null, status: 'open', claimedBy: null, prs: null, openPrs: null, claimHealth: null, kind: 'issue', checks: null, ...overrides } as Row
}

describe('the plan as a table', () => {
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

  it('a done card still landing its PR is being worked, never the rest', () => {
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

  it('puts what needs a person ahead of what is only stuck, whatever the reading order', () => {
    const nodes = new Map<string, Row>([
      ['red', row({ stance: 'broken' })],
      ['held', row({ stance: 'held' })],
      ['merge', row({ stance: 'you', needs: ['merge'] })],
      ['asks', row({ stance: 'broken', question: { id: 'q' } as never })],
    ])
    expect(tableRows(['red', 'held', 'merge', 'asks'], nodes)[0]).toEqual({ group: 'attention', ids: ['merge', 'asks', 'red', 'held'] })
  })

  it('a question the plan\'s lead has is not a person\'s to answer first', () => {
    expect(needsPerson({ stance: 'broken', needs: [], question: { id: 'q' } as never, questionRoute: 'lead' })).toBe(false)
    expect(needsPerson({ stance: 'broken', needs: [], question: { id: 'q' } as never, questionRoute: 'person' })).toBe(true)
    expect(needsPerson({ stance: 'waiting', needs: ['go-ahead'], question: null })).toBe(true)
  })

  it('a card\'s last activity is the newest moment its status carries, and says so in words', () => {
    const at = lastActivityAt({
      activityAt: '2026-11-30T09:00:00Z',
      observedAt: '2026-11-30T08:00:00Z',
      approvedForAgents: { by: 'jeremy', at: '2026-11-30T10:00:00Z' },
      personNote: null,
      markedDone: null,
      partialAccepted: null,
      partial: null,
    })
    expect(at).toBe('2026-11-30T10:00:00Z')
    expect(lastActivityAt({ activityAt: null, observedAt: null, approvedForAgents: null, personNote: null, markedDone: null, partialAccepted: null, partial: null })).toBeNull()

    const now = Date.parse('2026-11-30T12:00:00Z')
    expect(activityWords(null, now)).toBe('—')
    expect(activityWords('2026-11-30T11:59:30Z', now)).toBe('just now')
    expect(activityWords('2026-11-30T11:55:00Z', now)).toBe('5m ago')
    expect(activityWords('2026-11-30T09:46:00Z', now)).toBe('2h 14m ago')
    expect(activityWords('2026-11-27T12:00:00Z', now)).toBe('3d ago')
  })

  it('a card with checks and no PR line says its CI in the PR and CI cell; one with PRs says it on each line', () => {
    expect(ciCell({ checks: 'failure', checkCounts: null, prs: null })).toMatchObject({ text: '✕ CI', tone: 'failed' })
    expect(ciCell({ checks: 'success', checkCounts: null, prs: [{ state: 'open' }] as never })).toBeNull()
    expect(ciCell({ checks: null, checkCounts: null, prs: null })).toBeNull()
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
