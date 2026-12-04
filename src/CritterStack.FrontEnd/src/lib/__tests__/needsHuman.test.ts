import { describe, expect, it } from 'vitest'
import type { NodeStatus, PlanStatus } from '@/stores/plans-store'
import { buildNeedsHuman, type RosterSession } from '../needsHuman'

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: `Node ${id}`, status: 'open', ready: false, ref: null, detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null,
    checks: null, claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    plan: 'p', color: '#123', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

function plan(slug: string, nodes: NodeStatus[]): Record<string, PlanStatus> {
  return { [slug]: { slug, title: slug, color: '#123', nodes, ready: [] } as unknown as PlanStatus }
}

const session = (sessionId: string, state: string): RosterSession =>
  ({ sessionId, name: null, cwd: `/code/${sessionId}`, project: sessionId, repository: `o/${sessionId}`, state })

describe('needs a human', () => {
  it('lists a red gate whose findings wait on a person, as a review is listed', () => {
    const items = buildNeedsHuman(plan('p', [
      node('marten-gate', { kind: 'test-run-gate', status: 'findings', detail: '2 of 2 findings on its red wait for a person to accept or reject' }),
      node('green-gate', { kind: 'test-run-gate', status: 'failed' }),
    ]), [])
    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({ reason: 'review', key: 'findings/p/marten-gate', why: '2 of 2 findings on its red wait for a person to accept or reject' })
  })

  it('lists an open manual-review PR, linked to GitHub', () => {
    const items = buildNeedsHuman(plan('p', [node('fix', { kind: 'pr', ref: 'o/r#7', merge: 'manual-review', checks: 'failure' })]), [])
    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({ reason: 'review', href: 'https://github.com/o/r/issues/7', why: 'PR waiting for review — checks failing' })
  })

  it('lists a pull request that closes several nodes once, naming them (critterstack#46)', () => {
    const pr = { number: 6145, url: 'https://github.com/o/r/pull/6145', state: 'open', checks: 'success', checkCounts: null,
      failingChecks: [], review: null, mergeable: 'mergeable', mergeState: 'clean', headSha: 'a', mergedAt: null, base: 'main' }
    const closing = (id: string, rank: number) =>
      node(id, { status: 'pr-open', ref: `o/r#${rank}`, openPrs: [6145], merge: 'manual-review', prs: [pr], mergeOrder: { rank, after: [], words: null } } as never)
    const items = buildNeedsHuman(plan('p', [closing('wv-6128', 2), closing('wv-6126', 1), closing('wv-6127', 3)]), [])

    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({ reason: 'review', href: 'https://github.com/o/r/pull/6145', title: 'closes Node wv-6126, Node wv-6128, +1' })
  })

  it('says what stands in a review’s way when the status carries the PRs themselves', () => {
    const prs = [
      { number: 587, url: 'https://github.com/o/r/pull/587', state: 'open', checks: 'failure', checkCounts: null,
        failingChecks: ['test'], review: null, mergeable: 'conflicting', mergeState: 'dirty', headSha: 'a', mergedAt: null, base: 'main' },
      { number: 584, url: 'https://github.com/o/r/pull/584', state: 'merged', checks: 'success', checkCounts: null,
        failingChecks: [], review: null, mergeable: null, mergeState: null, headSha: 'b', mergedAt: 'x', base: 'main' },
    ]
    const items = buildNeedsHuman(plan('p', [node('rows', { status: 'pr-open', ref: 'o/r#3', openPrs: [587], merge: 'manual-review', prs })]), [])
    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({
      reason: 'review',
      href: 'https://github.com/o/r/pull/587',
      why: 'PR #587 closes this issue, not ready for review — conflicts with main, checks failing (test)',
    })
  })

  it('says how far a review’s CI has got, but only about a PR the counts belong to', () => {
    const failing = buildNeedsHuman(plan('p', [node('fix', { kind: 'pr', ref: 'o/r#7', merge: 'manual-review', checks: 'failure',
      checkCounts: { running: 1, passed: 4, failed: 1, total: 6 } })]), [])
    expect(failing[0].why).toBe('PR waiting for review — checks failing (1 of 6)')

    const running = buildNeedsHuman(plan('p', [node('bug', { status: 'pr-open', ref: 'o/r#3', openPrs: [9], merge: 'manual-review',
      checks: 'pending', checkCounts: { running: 2, passed: 3, failed: 0, total: 5 } })]), [])
    expect(running[0].why).toBe('PR #9 closes this issue, waiting for review — CI running (3 of 5 done)')

    // Two open PRs: the counts are one of them, so neither row claims them.
    const two = buildNeedsHuman(plan('p', [node('bug', { status: 'pr-open', ref: 'o/r#3', openPrs: [9, 10], merge: 'manual-review',
      checks: 'pending', checkCounts: { running: 2, passed: 3, failed: 0, total: 5 } })]), [])
    expect(two.map((i) => i.why).sort()).toEqual(['PR #10 closes this issue, waiting for review', 'PR #9 closes this issue, waiting for review'])
  })

  it('still asks for the review of a done issue whose PR is landing', () => {
    const items = buildNeedsHuman(plan('p', [node('weasel-tfm', { status: 'done', landing: { pr: 790 }, ref: 'o/r#789', openPrs: [790],
      merge: 'manual-review' })]), [])
    expect(items.map((i) => i.why)).toEqual(['PR #790 closes this issue, waiting for review'])
  })

  it('never offers a dependent’s merge ahead of its upstream’s open PR', () => {
    // weasel-deps comes first by key; the server ranks weasel-tfm's merge first and says what weasel-deps follows.
    const items = buildNeedsHuman(plan('p', [
      node('a-weasel-deps', { status: 'pr-open', ref: 'o/r#791', openPrs: [792], merge: 'manual-review',
        mergeOrder: { rank: 1, after: [{ node: 'weasel-tfm', pr: 790, url: 'https://github.com/o/r/pull/790' }], words: 'after #790 (weasel-tfm): this depends on it' } }),
      node('weasel-tfm', { status: 'done', landing: { pr: 790 }, ref: 'o/r#789', openPrs: [790], merge: 'manual-review',
        mergeOrder: { rank: 0, after: [], words: null } }),
    ]), [])
    expect(items.map((i) => i.why)).toEqual([
      'PR #790 closes this issue, waiting for review',
      'PR #792 closes this issue, waiting for review — after #790 (weasel-tfm): this depends on it',
    ])
  })

  it('leaves out a merge-on-green PR, which needs no person’s review', () => {
    expect(buildNeedsHuman(plan('p', [node('fix', { kind: 'pr', ref: 'o/r#7', merge: 'merge-on-green' })]), [])).toEqual([])
  })

  it('points an issue with an open closing PR at the PR, not the issue', () => {
    const items = buildNeedsHuman(
      plan('p', [node('bug', { status: 'pr-open', ref: 'o/r#3', openPrs: [9], merge: 'manual-review' })]), [])
    expect(items.map((i) => i.href)).toEqual(['https://github.com/o/r/pull/9'])
    expect(items[0].why).toContain('PR #9 closes this issue')
  })

  it('leaves out a PR an agent is still working, and one that is merged', () => {
    const items = buildNeedsHuman(plan('p', [
      node('working', { kind: 'pr', ref: 'o/r#1', merge: 'manual-review', status: 'claimed' }),
      node('merged', { kind: 'pr', ref: 'o/r#2', merge: 'manual-review', status: 'done' }),
    ]), [])
    expect(items).toEqual([])
  })

  it('lists a stalled claim with the agent page to go to, and its reason', () => {
    const items = buildNeedsHuman(
      plan('p', [node('held', { claimHealth: 'stalled', claimSession: 's1', claimHealthReason: 'idle for 20m' })]), [])
    expect(items[0]).toMatchObject({ reason: 'stalled', why: 'idle for 20m', to: { name: 'agent', params: { sessionId: 's1' } } })
  })

  it('leaves out a held claim and an orphaned one, which the lease frees by itself', () => {
    const items = buildNeedsHuman(plan('p', [
      node('a', { claimHealth: 'held' }),
      node('b', { claimHealth: 'orphaned' }),
    ]), [])
    expect(items).toEqual([])
  })

  it('puts an agent blocked on a prompt first, then stalled claims, then reviews', () => {
    const items = buildNeedsHuman(
      plan('p', [
        node('fix', { kind: 'pr', ref: 'o/r#7', merge: 'manual-review' }),
        node('held', { claimHealth: 'stalled' }),
      ]),
      [session('blocked', 'awaiting-input'), session('busy', 'running'), session('quiet', 'idle')],
    )
    expect(items.map((i) => i.reason)).toEqual(['prompt', 'stalled', 'review'])
    expect(items[0]).toMatchObject({ title: 'o/blocked', to: { name: 'agent', params: { sessionId: 'blocked' } } })
  })

  it('lists no ready node as waiting on a person: there is no go-ahead (critterstack#41)', () => {
    const items = buildNeedsHuman(plan('p', [
      node('design', { ready: true, needs: [], launch: { reason: 'next', detail: 'ready — nothing holds it, so an agent can claim it' } }),
    ]), [])
    expect(items).toEqual([])
  })

  it('lists what an agent parked in ask_person is waiting on, on the plan page', () => {
    const asking = { id: 'pass-safety', kind: 'test-run-gate', title: 'Pass safety', status: 'failed',
      question: { id: 'q1', text: 'Which default?', options: [], agent: 'claude', session: 's-1', askedAt: 'x' } }
    const items = buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [asking] } } as never, [])

    expect(items).toHaveLength(1)
    expect(items[0]).toMatchObject({ reason: 'question', why: 'claude asks: Which default?', to: { name: 'plan', params: { slug: 'p' } } })
  })

  it('leaves out a question the plan\'s live lead agent has: nobody human is waiting on it', () => {
    const asking = { id: 'pass-safety', kind: 'test-run-gate', title: 'Pass safety', status: 'failed', questionRoute: 'lead',
      question: { id: 'q1', text: 'Retry?', options: [], agent: 'claude', session: 's-1', askedAt: 'x', needs: 'agent' } }
    expect(buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [asking] } } as never, [])).toEqual([])

    // The lead is gone: the same question is the person's.
    const fallback = { ...asking, questionRoute: 'person' }
    expect(buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [fallback] } } as never, [])).toHaveLength(1)
  })
})

// A node a person does is an action for them, once it is ready and not before.
describe('a node a person does', () => {
  it('asks for them once it is ready, saying what it unblocks', () => {
    const items = buildNeedsHuman(plan('p', [node('review', { forPerson: true, ready: true, unblocks: 6, title: 'Review the Event Model' })]), [])

    expect(items.map((x) => [x.reason, x.title, x.why])).toEqual([['person', 'Review the Event Model', 'ready for you · unblocks 6 steps']])
  })

  it('stays quiet until then, and once it is done', () => {
    expect(buildNeedsHuman(plan('p', [node('a', { forPerson: true, ready: false }), node('b', { forPerson: true, ready: true, status: 'done' })]), [])).toEqual([])
  })
})

// A partial waits on a person, and says what was left out.
describe('a partial', () => {
  it('asks a person, in its own words', () => {
    const items = buildNeedsHuman(plan('p', [node('page', { status: 'partial', detail: 'partial: 2 of 5 — left out: the state page' })]), [])

    expect(items.map((x) => [x.reason, x.why])).toEqual([['partial', 'partial: 2 of 5 — left out: the state page']])
  })
})

describe('needs a human: a merge only once the PR is ready for review (critterstack#61)', () => {
  const pr = (number: number, overrides: Record<string, unknown> = {}) => ({
    number, url: `https://github.com/JasperFx/wolverine/pull/${number}`, state: 'open', checks: 'success', checkCounts: null, failingChecks: [],
    review: null, mergeable: 'mergeable', mergeState: null, headSha: null, mergedAt: null, base: 'main', ...overrides,
  })

  it('never asks a person to review a PR the server says owes no merge: red CI, a conflict or a draft', () => {
    const items = buildNeedsHuman(plan('p', [
      node('red', { status: 'pr-open', merge: 'manual-review', needs: [], prs: [pr(6160, { checks: 'failure' })] }),
      node('rebase', { kind: 'pr', status: 'open', merge: 'manual-review', needs: [], prs: [pr(5710, { mergeable: 'conflicting' })] }),
    ]), [])
    expect(items).toEqual([])
  })

  it('leads a PR closing several issues with the PR’s own title, then how many it closes', () => {
    const shared = pr(6160, { title: '7.0 fixes: Oracle dead-letter duplicates' })
    const items = buildNeedsHuman(plan('p', ['a', 'b', 'c'].map((id) => node(id, { status: 'pr-open', merge: 'manual-review', needs: ['merge'], prs: [shared] }))), [])
    expect(items).toHaveLength(1)
    expect(items[0]!.title).toBe('PR #6160: 7.0 fixes: Oracle dead-letter duplicates')
    expect(items[0]!.why).toBe('closes 3 issues, waiting for review')
  })
})
