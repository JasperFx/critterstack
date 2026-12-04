import { describe, expect, it } from 'vitest'
import { buildReadyBoard, chipWords, leverageLabel, mergingCloses, mergingTitle, mergingWords } from '../readyBoard'
import type { NodeStatus, PlanStatus, PullRequest } from '@/stores/plans-store'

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

  it('counts a done node still landing its PR as a junction', () => {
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

function pr(number: number, overrides: Partial<PullRequest> = {}): PullRequest {
  return {
    number, url: `https://github.com/JasperFx/wolverine/pull/${number}`, state: 'open', checks: 'success', checkCounts: null, failingChecks: [],
    review: null, mergeable: 'mergeable', mergeState: null, headSha: null, mergedAt: null, base: 'main', ...overrides,
  }
}

describe('readyBoard: ready now and merging (critterstack#61)', () => {
  it('keeps a person’s step out of Ready now: it is listed once, under Needs a human', () => {
    const board = buildReadyBoard({ p: plan('p', '#123', [node('review', 'p', '#123', { kind: 'review', ready: true, forPerson: true }), node('fix', 'p', '#123', { ready: true })]) })
    expect(board.ready.map((x) => x.node.id)).toEqual(['fix'])
  })

  it('lists one row per open PR, naming the issues it closes, with its CI and mergeability', () => {
    const shared = pr(6160, { checks: 'failure', title: '7.0 fixes: Oracle dead-letter duplicates' })
    const board = buildReadyBoard({
      p: plan('p', '#123', [
        node('wv-6153', 'p', '#123', { status: 'pr-open', prs: [shared] }),
        node('wv-6154', 'p', '#123', { status: 'pr-open', prs: [shared] }),
        node('wv-6155', 'p', '#123', { status: 'pr-open', prs: [shared] }),
        node('marten-5710', 'p', '#123', { kind: 'pr', status: 'open', prs: [pr(5710, { mergeable: 'conflicting', base: 'master' })] }),
        node('closed', 'p', '#123', { status: 'done', prs: [pr(1, { state: 'merged' })] }),
      ]),
    })

    expect(board.merging.map((x) => x.pr.number)).toEqual([6160, 5710])
    const [six, rebase] = board.merging
    expect(mergingTitle(six!)).toBe('PR #6160: 7.0 fixes: Oracle dead-letter duplicates')
    expect(mergingCloses(six!)).toBe('closes wv-6153, wv-6154 and 1 more')
    expect(mergingWords(six!.pr)).toEqual(['CI failing'])
    expect(mergingWords(rebase!.pr)).toEqual(['conflicts with master'])
    expect(mergingCloses(rebase!)).toBeNull()
    expect(mergingWords(pr(9, { checks: 'pending' }))).toEqual(['CI running'])
    expect(mergingWords(pr(9))).toEqual(['ready for review'])
  })
})

describe('readyBoard: plan chips (critterstack#64)', () => {
  it('says what each count counts: ready, and done as the Plans page counts it', () => {
    const board = buildReadyBoard({ p: plan('p', '#123', [node('a', 'p', '#123', { ready: true }), node('b', 'p', '#123', { status: 'done' }), node('c', 'p', '#123')]) })
    expect(chipWords(board.plans[0]!)).toBe('1 ready · 1/3 done')
  })
})
