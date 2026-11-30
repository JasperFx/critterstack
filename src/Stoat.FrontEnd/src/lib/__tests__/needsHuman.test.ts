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
  it('lists a red gate whose findings wait on a person, as a review is listed (stoat#270)', () => {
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

  it('says what stands in a review’s way when the status carries the PRs themselves (stoat#130, #132)', () => {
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

  it('puts an agent’s PR the runner could not get fixed in front of a person (stoat#129)', () => {
    const items = buildNeedsHuman(plan('p', [node('rows', { status: 'pr-open' })]), [], [{
      runnerId: 'r', plan: 'p', projectDir: '/x', repository: null, host: 'h', pid: 1, state: 'running', connected: true,
      registeredAt: 'x', lastSeenAt: 'x', running: [], detail: null, commands: [],
      callouts: [{ kind: 'fix', node: 'rows', detail: 'CI red on #585 (test) after 2 fix attempts — needs a person', at: 'x' }],
    } as never])
    expect(items[0]).toMatchObject({ reason: 'fix', why: 'CI red on #585 (test) after 2 fix attempts — needs a person' })
  })

  it('lists agents a usage limit stopped as information, and a red main as a fix (stoat#143, #144)', () => {
    const items = buildNeedsHuman(plan('p', []), [], [{
      runnerId: 'r', plan: 'p', projectDir: '/x', repository: null, host: 'h', pid: 1, state: 'limited', connected: true,
      registeredAt: 'x', lastSeenAt: 'x', running: [], detail: null, commands: [],
      callouts: [
        { kind: 'usage-limit', node: null, detail: '5 agents stopped on a usage limit; resumed at 16:02', at: 'x' },
        { kind: 'main-red', node: null, detail: 'main is red since 1a2b3c4', at: 'x' },
      ],
    } as never])
    expect(items.find((x) => x.why.includes('usage limit'))).toMatchObject({ reason: 'limit', info: true })
    expect(items.find((x) => x.why.includes('main is red'))).toMatchObject({ reason: 'fix', info: false })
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

  it('still asks for the review of a done issue whose PR is landing (stoat#261)', () => {
    const items = buildNeedsHuman(plan('p', [node('weasel-tfm', { status: 'done', landing: { pr: 790 }, ref: 'o/r#789', openPrs: [790],
      merge: 'manual-review' })]), [])
    expect(items.map((i) => i.why)).toEqual(['PR #790 closes this issue, waiting for review'])
  })

  it('never offers a dependent’s merge ahead of its upstream’s open PR (stoat#267)', () => {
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

  it('leaves out a merge-on-green PR, because the plan runner merges it on green', () => {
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

  describe('a plan runner\'s callouts (stoat#102)', () => {
    const runner = (overrides = {}) => ({
      runnerId: 'outbox-1', plan: 'p', projectDir: '/code/x', repository: null, host: 'box', pid: 1,
      state: 'running', connected: true, registeredAt: 'x', lastSeenAt: 'x', running: [], detail: null, commands: [],
      callouts: [
        { kind: 'give-up', node: 'core-mode', detail: 'given up after 2 attempt(s)', at: 'x' },
        { kind: 'unmergeable', node: 'marten', detail: 'did not land: conflicts in Outbox.cs', at: 'x' },
        { kind: 'go-ahead', node: 'design', detail: 'waiting for a go-ahead', at: 'x' },
        { kind: 'review', node: 'fix', detail: 'a PR is open', at: 'x' },
      ],
      ...overrides,
    })

    it('lists what an unattended run is parked on, under its own reasons, and leaves reviews to the statuses', () => {
      const items = buildNeedsHuman({}, [], [runner()])

      expect(items.map((x) => x.reason)).toEqual(['give-up', 'conflict', 'go-ahead'])
      expect(items[1].why).toContain('conflicts in Outbox.cs')
      expect(items[0].to).toEqual({ name: 'plan', params: { slug: 'p' } })
    })

    it('puts a merge-on-green PR the runner could not merge in front of a person, with why', () => {
      const items = buildNeedsHuman({}, [], [runner({
        callouts: [{ kind: 'merge', node: 'fix', detail: "JasperFx/wolverine#12's CI is failing — auto-merge waits for green", at: 'x' }],
      })])

      expect(items).toHaveLength(1)
      expect(items[0].reason).toBe('merge')
      expect(items[0].why).toContain('CI is failing')
    })

    it('carries the way back into the agent that ran a node, and never onto a go-ahead (stoat#113)', () => {
      const resume = { session: 's-1', worktree: '/code/x-core-mode', command: 'cd /code/x-core-mode && claude --resume s-1' }
      const items = buildNeedsHuman({}, [], [runner({
        callouts: [
          { kind: 'give-up', node: 'core-mode', detail: 'given up', at: 'x', resume },
          { kind: 'go-ahead', node: 'design', detail: 'waiting for a go-ahead', at: 'x', resume: null },
        ],
      })])

      expect(items.map((x) => [x.reason, x.resume])).toEqual([['give-up', resume], ['go-ahead', null]])
    })

    it('puts the resume of the agent that opened a PR on its review row', () => {
      const resume = { session: 's-1', worktree: '/code/x-core-mode', command: 'cd /code/x-core-mode && claude --resume s-1' }
      const fix = {
        id: 'fix', kind: 'issue', title: 'Fix it', status: 'pr-open', merge: 'manual-review', ref: 'JasperFx/wolverine#7', openPrs: [12],
      }
      const statuses = { p: { slug: 'p', color: '#0ea5e9', nodes: [fix] } } as never
      const items = buildNeedsHuman(statuses, [], [runner({ callouts: [{ kind: 'review', node: 'fix', detail: 'a PR is open', at: 'x', resume }] })])

      expect(items).toHaveLength(1)
      expect(items[0]).toMatchObject({ reason: 'review', resume })
    })

    it('puts an agent\'s question near the top, with its words and the way back into it (stoat#115)', () => {
      const resume = { session: 's-1', worktree: '/code/x-pass-safety', command: 'cd /code/x-pass-safety && claude --resume s-1' }
      const items = buildNeedsHuman({}, [], [runner({
        callouts: [
          { kind: 'give-up', node: 'core-mode', detail: 'given up', at: 'x' },
          { kind: 'question', node: 'pass-safety', detail: 'Question for a person: 5 or 15?', at: 'x', resume, asked: true },
        ],
      })])

      expect(items.map((x) => x.reason)).toEqual(['question', 'give-up'])
      expect(items[0]).toMatchObject({ why: 'Question for a person: 5 or 15?', resume })
    })

    it('puts a base the integration branch would conflict with in front of a person (stoat#118)', () => {
      const items = buildNeedsHuman({}, [], [runner({
        callouts: [{ kind: 'drift', node: null, detail: 'merging origin/main (2 commits the integration branch lacks) would conflict in IEndpointPolicy.cs', at: 'x' }],
      })])

      expect(items).toHaveLength(1)
      expect(items[0]).toMatchObject({ reason: 'drift', title: 'p', why: expect.stringContaining('IEndpointPolicy.cs') })
    })

    it('lists what an agent parked in ask_person is waiting on, with no resume: it is alive (stoat#114)', () => {
      const asking = { id: 'pass-safety', kind: 'test-run-gate', title: 'Pass safety', status: 'failed',
        question: { id: 'q1', text: 'Which default?', options: [], agent: 'claude', session: 's-1', askedAt: 'x' } }
      const items = buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [asking] } } as never, [], [])

      expect(items).toHaveLength(1)
      expect(items[0]).toMatchObject({ reason: 'question', why: 'claude asks: Which default?', resume: null, to: { name: 'plan', params: { slug: 'p' } } })
    })

    it("lists an exited agent's question kept on the plan with no runner up, said as the agent's, not the runner's (stoat#230)", () => {
      const kept = { id: 'fisher-519', kind: 'test-run-gate', title: 'Fisher 519', status: 'waiting', questionSource: 'runner', questionAsked: true,
        questionRoute: 'person', question: { id: 'q1', text: 'Keep the overload?', options: [], agent: 'stoat-runner', session: 's-1', askedAt: 'x' } }
      const items = buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [kept] } } as never, [], [])

      expect(items).toHaveLength(1)
      expect(items[0]).toMatchObject({ reason: 'question', node: 'fisher-519', why: 'its agent asked, then exited: Keep the overload?' })
    })

    it('leaves out a question the plan\'s live lead agent has: nobody human is waiting on it (stoat#120)', () => {
      const asking = { id: 'pass-safety', kind: 'test-run-gate', title: 'Pass safety', status: 'failed', questionRoute: 'lead',
        question: { id: 'q1', text: 'Retry?', options: [], agent: 'claude', session: 's-1', askedAt: 'x', needs: 'agent' } }
      expect(buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [asking] } } as never, [], [])).toEqual([])

      // The lead is gone: the same question is the person's.
      const fallback = { ...asking, questionRoute: 'person' }
      expect(buildNeedsHuman({ p: { slug: 'p', color: '#0ea5e9', nodes: [fallback] } } as never, [], [])).toHaveLength(1)
    })

    it('says nothing for a runner that is gone: its callouts describe a loop nobody is running', () => {
      expect(buildNeedsHuman({}, [], [runner({ connected: false })])).toEqual([])
    })
  })
})

// stoat#199: a node a person does is an action for them, once it is ready and not before.
describe('a node a person does', () => {
  it('asks for them once it is ready, saying what it unblocks', () => {
    const items = buildNeedsHuman(plan('p', [node('review', { forPerson: true, ready: true, unblocks: 6, title: 'Review the Event Model' })]), [])

    expect(items.map((x) => [x.reason, x.title, x.why])).toEqual([['person', 'Review the Event Model', 'ready for you. Unblocks 6 nodes']])
  })

  it('stays quiet until then, and once it is done', () => {
    expect(buildNeedsHuman(plan('p', [node('a', { forPerson: true, ready: false }), node('b', { forPerson: true, ready: true, status: 'done' })]), [])).toEqual([])
  })
})

// stoat#200: a partial waits on a person, and says what was left out.
describe('a partial', () => {
  it('asks a person, in its own words', () => {
    const items = buildNeedsHuman(plan('p', [node('page', { status: 'partial', detail: 'partial: 2 of 5 — left out: the state page' })]), [])

    expect(items.map((x) => [x.reason, x.why])).toEqual([['partial', 'partial: 2 of 5 — left out: the state page']])
  })
})
