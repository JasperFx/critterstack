import { describe, expect, it } from 'vitest'
import { buildReadyBoard, leverageLabel } from '../readyBoard'
import type { NodeStatus, PlanStatus } from '@/stores/plans-store'

function node(id: string, plan: string, color: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id,
    kind: 'issue',
    title: id,
    status: 'open',
    ready: false,
    ref: null,
    detail: null,
    observedTitle: null,
    assignees: null,
    openPrs: null,
    observedAt: null,
    dependsOn: [],
    runId: null,
    checks: null,
    claimedBy: null,
    note: null,
    claimHealth: null,
    claimHealthReason: null,
    claimSession: null,
    plan,
    color,
    unblocks: 0,
    unblocksPlans: [],
    ...overrides,
  }
}

function plan(slug: string, color: string, nodes: NodeStatus[]): PlanStatus {
  return { slug, title: slug.toUpperCase(), color, nodes, ready: nodes.filter((n) => n.ready).map((n) => n.id), borrowed: [] }
}

describe('readyBoard', () => {
  const statuses: Record<string, PlanStatus> = {
    // The upstream release train: its one open fix unblocks everything downstream.
    up: plan('up', '#2563eb', [
      node('fix', 'up', '#2563eb', { ready: true, unblocks: 4, unblocksPlans: ['cw', 'wolv'] }),
      node('publish', 'up', '#2563eb', { kind: 'publish', status: 'waiting', unblocks: 3, unblocksPlans: ['cw', 'wolv'] }),
    ]),
    cw: plan('cw', '#16a34a', [
      node('consume', 'cw', '#16a34a', { kind: 'consume', status: 'waiting', unblocks: 1 }),
      node('gate', 'cw', '#16a34a', { kind: 'test-run-gate', status: 'waiting' }),
      node('docs', 'cw', '#16a34a', { ready: true }),
      node('done-thing', 'cw', '#16a34a', { status: 'done' }),
    ]),
    wolv: plan('wolv', '#d97706', [node('consume', 'wolv', '#d97706', { kind: 'consume', status: 'waiting' })]),
  }

  it('lists every plan with its colour and counts', () => {
    const board = buildReadyBoard(statuses)
    expect(board.plans.map((p) => [p.slug, p.color, p.ready, p.total])).toEqual([
      ['cw', '#16a34a', 1, 4],
      ['up', '#2563eb', 1, 2],
      ['wolv', '#d97706', 0, 1],
    ])
  })

  it('orders ready work by leverage, then plan', () => {
    const board = buildReadyBoard(statuses)
    expect(board.ready.map((r) => `${r.plan}/${r.node.id}`)).toEqual(['up/fix', 'cw/docs'])
    expect(board.ready[0].color).toBe('#2563eb')
  })

  it('surfaces the not-done junctions with the most downstream weight as blocking', () => {
    const board = buildReadyBoard(statuses)
    // done nodes and leaves never block; the publish (3) outranks the consume (1)
    expect(board.blocking.map((r) => `${r.plan}/${r.node.id}`)).toEqual(['up/publish', 'cw/consume'])
  })

  it('counts a done node still landing its PR as a junction (stoat#261)', () => {
    const landing = plan('weasel', '#0ea5e9', [node('weasel-tfm', 'weasel', '#0ea5e9', { status: 'done', landing: { pr: 790 }, unblocks: 5 })])
    const landed = plan('weasel', '#0ea5e9', [node('weasel-tfm', 'weasel', '#0ea5e9', { status: 'done', unblocks: 5 })])

    expect(buildReadyBoard({ weasel: landing }).blocking.map((r) => r.node.id)).toEqual(['weasel-tfm'])
    expect(buildReadyBoard({ weasel: landed }).blocking).toEqual([])
  })

  it('labels leverage in words', () => {
    expect(leverageLabel(node('x', 'p', '#000'))).toBeNull()
    expect(leverageLabel(node('x', 'p', '#000', { unblocks: 1 }))).toBe('unblocks 1 step')
    expect(leverageLabel(node('x', 'p', '#000', { unblocks: 4, unblocksPlans: ['a', 'b'] }))).toBe(
      'unblocks 4 steps across 2 other plans',
    )
  })
})
