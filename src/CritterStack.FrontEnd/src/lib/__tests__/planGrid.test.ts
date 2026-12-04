import { describe, expect, it } from 'vitest'
import { BULK_ACTIONS, filterRows, planRows, runBulk, summarize, type BulkAction } from '../planGrid'
import type { NodeStatus, PlanStatus, PlanSummary } from '@/stores/plans-store'

function summary(slug: string, title = slug, nodes = 3): PlanSummary {
  return { slug, title, color: '#123456', source: 'store', sourcePath: null, valid: true, nodes, errors: [], loadedAt: '' }
}

function node(id: string, status: string, claimedBy: string | null = null): NodeStatus {
  return { id, status, claimedBy } as NodeStatus
}

function status(nodes: NodeStatus[], ready: string[] = [], extra: Partial<PlanStatus> = {}): PlanStatus {
  return { slug: 's', title: 's', color: '#000', nodes, ready, borrowed: [], ...extra }
}

const archive = BULK_ACTIONS.find((a) => a.id === 'archive')!

function respond(status: number, body: unknown = {}): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } })
}

describe('planRows', () => {
  it('reads done, ready and claimed off the pushed status', () => {
    const [row] = planRows([summary('a')], () =>
      status([node('x', 'done'), node('y', 'waiting', 'codex'), node('z', 'open')], ['z'], {
        live: true,
        lastActivityAt: '2026-10-10T12:00:00Z',
      }),
    )

    expect(row).toMatchObject({ slug: 'a', nodes: 3, done: 1, ready: 1, claimed: 1, live: true, lastActivityAt: '2026-10-10T12:00:00Z' })
    expect(row!.progress).toBeCloseTo(1 / 3)
  })

  it('says nothing it does not know before the status arrives', () => {
    const [row] = planRows([summary('a', 'A', 7)], () => null)
    expect(row).toMatchObject({ nodes: 7, done: null, ready: null, claimed: null, live: false, progress: null })
  })

  it('gives an empty plan no progress rather than dividing by zero', () => {
    expect(planRows([summary('a', 'A', 0)], () => status([]))[0]!.progress).toBeNull()
  })
})

describe('filterRows', () => {
  const rows = planRows([summary('crittercrush-v3', 'CritterCrush v3'), summary('fisher-parity', 'Fisher parity')], () => null)

  it('matches every word against the title and the slug', () => {
    expect(filterRows(rows, 'critter v3').map((r) => r.slug)).toEqual(['crittercrush-v3'])
    expect(filterRows(rows, 'PARITY').map((r) => r.slug)).toEqual(['fisher-parity'])
  })

  it('shows everything for an empty filter', () => {
    expect(filterRows(rows, '  ')).toHaveLength(2)
  })
})

describe('archive in bulk', () => {
  it('archives each plan through the same endpoint the single archive uses', async () => {
    const calls: string[] = []
    const fetchImpl = (async (url: string, init?: RequestInit) => {
      calls.push(`${init?.method} ${url}`)
      return respond(200)
    }) as typeof fetch

    const outcomes = await runBulk(archive, ['a', 'b/c'], fetchImpl)

    expect(outcomes.every((o) => o.ok)).toBe(true)
    expect(calls).toEqual(['DELETE /api/plans/a?by=critterstack-ui', 'DELETE /api/plans/b%2Fc?by=critterstack-ui'])
  })

  it('reports one plan failing without hiding the others', async () => {
    const fetchImpl = (async (url: string) =>
      url.includes('/gone') ? respond(404, { errors: ["no plan 'gone'"] }) : respond(200)) as typeof fetch

    const outcomes = await runBulk(archive, ['a', 'gone', 'b'], fetchImpl)

    expect(outcomes).toEqual([
      { slug: 'a', ok: true },
      { slug: 'gone', ok: false, reason: "no plan 'gone'" },
      { slug: 'b', ok: true },
    ])
    expect(summarize(archive, outcomes)).toBe('Archived 2 plans; could not archive 1 plan.')
  })

  it('turns a network failure into a reason, not a thrown run', async () => {
    const fetchImpl = (async () => {
      throw new Error('connection refused')
    }) as typeof fetch

    expect(await runBulk(archive, ['a'], fetchImpl)).toEqual([{ slug: 'a', ok: false, reason: 'connection refused' }])
  })

  it('says what happened in one line', () => {
    expect(summarize(archive, [{ slug: 'a', ok: true }])).toBe('Archived 1 plan.')
    expect(summarize(archive, [{ slug: 'a', ok: false }])).toBe('Could not archive 1 plan.')
  })

  it('every action says what it does and whether it removes the plan from the page', () => {
    for (const action of BULK_ACTIONS as BulkAction[]) {
      expect(action.label.length).toBeGreaterThan(0)
      expect(action.done.length).toBeGreaterThan(0)
      expect(action.consequence.length).toBeGreaterThan(0)
      expect(typeof action.removes).toBe('boolean')
    }
  })
})
