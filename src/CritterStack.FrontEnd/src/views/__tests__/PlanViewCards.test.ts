import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { Component } from 'vue'
import type { NodeStatus, PlanStatus, PullRequest } from '@/stores/plans-store'

// Through a glob, as PlanView.test.ts does: PlanView is DOM code and this file is checked under the vitest config's `lib: []`.
const PlanView = Object.values(import.meta.glob<Component>('../PlanView.vue', { eager: true, import: 'default' }))[0]!

/**
 * The plan board's card, pinned whole: the card's progress parts moved into NodeCardBody.vue, and the board
 * must render the same before and after. Each fixture is a card with something the body draws: an issue with its PR
 * (CI counts), a running gate with steps (the live bar, the step chips, a failure kind), a stalled claim
 * with a question, a borrowed node, a landing node, a broke-base node, a stale gate and a person's node.
 */
enableAutoUnmount(afterEach)

const Dummy = { template: '<div />' }

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: `Title of ${id}`, status: 'open', ready: false, ref: null, detail: null, observedTitle: null,
    assignees: null, openPrs: null, observedAt: '2026-11-12T09:00:00Z', dependsOn: [], runId: null, checks: null,
    claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    merge: null, plan: 'train', color: '#0ea5e9', unblocks: 0, unblocksPlans: [],
    ...overrides,
  }
}

function pr(number: number, overrides: Partial<PullRequest> = {}): PullRequest {
  return {
    number, url: `https://github.com/JasperFx/marten/pull/${number}`, state: 'open', checks: 'failure',
    checkCounts: { running: 1, passed: 3, failed: 1, total: 5 }, failingChecks: ['build'], review: null,
    mergeable: 'MERGEABLE', mergeState: 'BLOCKED', headSha: 'abc1234', mergedAt: null, base: 'main',
    ...overrides,
  }
}

const NODES: NodeStatus[] = [
  node('pr-issue', {
    status: 'pr-open', ref: 'JasperFx/marten#3400', openPrs: [3401], checks: 'failure',
    checkCounts: { running: 1, passed: 3, failed: 1, total: 5 }, prs: [pr(3401)], merge: 'manual-review',
    claimedBy: 'claude', claimSession: 'sess-held',
    localGates: [{ name: 'CommitGate', command: './build.sh CommitGate', role: 'commit', primary: false, standsIn: false, state: 'passed', rerun: 'critterstack gate run train/pr-issue', commit: 'abc1234', sentence: 'CommitGate passed on abc1234' }],
    mergeOrder: { rank: 2, after: [{ node: 'pr-first', pr: 3399, url: 'https://github.com/JasperFx/marten/pull/3399' }], words: 'after #3399 (pr-first): this depends on it' },
    stance: 'moving', stanceWhy: 'an agent is on it',
  }),
  node('gate-run', {
    kind: 'test-run-gate', status: 'running', title: 'The release gate, every suite on every framework', detail: 'step http running',
    steps: [
      { id: 'core', title: 'Core tests', run: 'dotnet test core', state: 'passed', exitCode: 0, at: '2026-11-12T08:30:00Z', evidence: 'exec' },
      { id: 'http', title: null, run: 'dotnet test http', state: 'running', exitCode: null, at: null, evidence: 'run', runId: 'run-9', progress: { runId: 'run-9', done: 37, total: 120, inFlight: 4, stalled: 2, longest: null } },
      { id: 'build', title: null, run: 'dotnet build', state: 'failed', exitCode: 1, at: '2026-11-12T08:31:00Z', evidence: 'exec', failure: 'build', reason: 'error NETSDK1005' },
      { id: 'docs', title: null, run: 'npm run docs', state: 'failed', exitCode: 1, at: '2026-11-12T08:32:00Z', evidence: 'exec', failure: 'tests', failedTests: 3 },
    ],
  }),
  node('stalled', {
    status: 'claimed', ref: 'JasperFx/marten#3500', claimedBy: 'codex', claimHealth: 'stalled',
    claimHealthReason: 'its session is alive but idle', claimSession: 'sess-stalled', stance: 'broken', stanceWhy: 'the agent stalled',
    question: { id: 'q1', text: 'Which schema?', options: ['public', 'critterstack'], agent: 'codex', session: 'sess-stalled', askedAt: '2026-11-12T08:40:00Z', recommended: 'public' },
    questionRoute: 'person', claimWhere: 'cloud', claimLink: 'https://claude.ai/code/session-1',
  }),
  node('landing', {
    status: 'done', ref: 'JasperFx/marten#789', landing: { pr: 790 }, prs: [pr(790, { checks: 'success', checkCounts: { running: 0, passed: 5, failed: 0, total: 5 }, failingChecks: [] })],
    merge: 'merge-on-green',
  }),
  node('broke-base', {
    status: 'done', ref: 'JasperFx/marten#801', detail: 'closed by #802',
    brokeBase: { repo: 'JasperFx/marten', branch: 'main', commit: 'def5678901', pr: 802, url: 'https://github.com/JasperFx/marten/pull/802', checks: ['build'], tests: ['Marten.Specs/Append'], since: '2026-11-12T07:00:00Z' },
    stance: 'broken', stanceWhy: 'merged a red main',
  }),
  node('stale-gate', {
    kind: 'test-run-gate', status: 'stale', detail: 'its pass is stale: it passed with uncommitted changes in the tree', stalePass: 'dirty',
    proof: { commit: '96b9202aa', dirty: true },
    steps: [{ id: 'core', title: null, run: 'dotnet test core', state: 'stale', exitCode: 0, at: '2026-11-12T06:00:00Z', evidence: 'exec' }],
  }),
  node('person-step', {
    kind: 'person', status: 'open', ready: true, forPerson: true, stance: 'you', stanceWhy: 'yours to do', dependsOn: ['landing'],
    personNote: { nodeId: 'person-step', text: 'call the NuGet folks', links: [], by: 'jeremy', at: '2026-11-12T08:00:00Z' },
  }),
  node('waits', {
    status: 'open', ref: 'JasperFx/wolverine#4000', dependsOn: ['stalled'], stance: 'waiting',
    blockedBy: [{ id: 'stalled', plan: 'train', stance: 'broken', why: 'the agent stalled', holds: 2 }], blockedByTotal: 1,
    versionSkew: ['pins JasperFx 2.100.0 below 2.100.1'], detail: 'waiting for stalled',
  }),
  node('held-ready', {
    status: 'open', ready: true, ref: 'JasperFx/wolverine#4001', launch: { reason: 'exclusive', detail: 'ready, but the machine is reserved for stress/stress' },
    slice: 'place-order', kind: 'slice',
  }),
  node('gate-gone', { kind: 'test-run-gate', status: 'failed', failure: 'abandoned', detail: 'abandoned' }),
]

const BORROWED: NodeStatus[] = [
  node('publish-core', { kind: 'publish', status: 'open', ref: 'nuget.org/JasperFx', plan: 'jasperfx', color: '#f97316', unblocks: 2, unblocksPlans: ['train'] }),
]

function status(): PlanStatus {
  return {
    slug: 'train', title: 'Release train', color: '#0ea5e9', nodes: NODES, ready: ['person-step', 'held-ready'], borrowed: BORROWED,
    lastActivityAt: '2026-11-12T09:00:00Z', live: true, repositories: [],
  }
}

const WARNINGS = {
  sources: [],
  warnings: [{
    warning: { key: 'k1', tool: 'bobcat-import', kind: 'callout', code: 'slice-differs-from-board', slice: 'place-order', message: 'the board gives it a new event', path: null, fix: null, aggregates: [], events: [], examples: [], chapters: [] },
    source: 'bobcat', reportedAt: '2026-11-12T08:00:00Z', dismissed: null,
  }],
}

function json(code: number, value: unknown) {
  return Promise.resolve({ ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(value), text: () => Promise.resolve(String(value)) } as Response)
}

async function render() {
  vi.stubGlobal('fetch', (url: string) => {
    if (url === '/api/plans/train/status') return json(200, status())
    if (url === '/api/plans') return json(200, [])
    if (url === '/api/event-model-warnings') return json(200, WARNINGS)
    if (url.endsWith('/timeline') || url.endsWith('/history')) return json(200, [])
    return json(404, {})
  })
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/plans/:slug', name: 'plan', component: Dummy, props: true },
      { path: '/plans/:slug/nodes/:nodeId', name: 'plan-node', component: Dummy, props: true },
      { path: '/plans', name: 'plans', component: Dummy },
      { path: '/agents/:sessionId', name: 'agent', component: Dummy },
      { path: '/event-model', name: 'event-model', component: Dummy },
    ],
  })
  await router.push('/plans/train')
  await router.isReady()
  const wrapper = mount(PlanView, { props: { slug: 'train' }, global: { plugins: [router], stubs: { teleport: true, ElSelect: true, ElOption: true } } })
  await flushPromises()
  return wrapper
}

/** A card as the DOM has it, less what moving markup between components changes and a browser never shows: the scoped-style
 * attributes (`data-v-…`, one per component) and the template's comments. */
// A clock time is in the local time zone of whoever runs the tests: the snapshot written in Central read 02:00 where CI, on UTC, read 08:00.
function normalized(html: string): string {
  return html.replace(/ data-v-[0-9a-f]+(-s)?(="")?/g, '').replace(/<!--[\s\S]*?-->/g, '').replace(/\b\d{1,2}:\d{2}( [AP]M)?/g, 'hh:mm')
    // An indicator's tooltip (critterstack#68) teleports to a popper container numbered per run.
    .replace(/el-popper-container-\d+/g, 'el-popper-container')
}

function cards(wrapper: Awaited<ReturnType<typeof render>>) {
  return new Map(wrapper.findAll('.bm-node').map((c) => [c.attributes('data-node-id')!, c]))
}

describe('the plan board card', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-12T09:30:00Z'))
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    localStorage.clear()
  })

  it('the plan boards card renders the same before and after the body is extracted', async () => {
    const page = await render()
    const all = cards(page)
    expect([...all.keys()].sort()).toEqual(['broke-base', 'gate-gone', 'gate-run', 'held-ready', 'jasperfx/publish-core', 'landing', 'person-step', 'pr-issue', 'stale-gate', 'stalled', 'waits'])
    for (const [id, card] of all) expect(normalized(card.element.outerHTML)).toMatchSnapshot(id)
  })

  it('a cards height never changes because its body moved', async () => {
    const heights = Object.fromEntries([...cards(await render())].map(([id, c]) => [id, c.attributes('style')!.match(/height: (\d+)px/)![1]]))
    // cardHeight's arithmetic (CARD_H 118, a long title +17, a claim +17, a PR line +15, the merge order beneath it +15), each as tall as the
    // tallest card in its row of its band: as PlanView placed them before the body moved.
    expect(heights).toEqual({
      'pr-issue': '165', 'gate-run': '135', 'stalled': '135', 'landing': '133', 'broke-base': '118', 'stale-gate': '118',
      'person-step': '135', 'waits': '165', 'held-ready': '118', 'gate-gone': '118', 'jasperfx/publish-core': '118',
    })
  })

  it('pins what each fixture shows, so the snapshot cannot quietly hold an empty card', async () => {
    const all = cards(await render())
    const prIssue = all.get('pr-issue')!
    expect(prIssue.find('.bm-node-status').text()).toBe('pr-open')
    expect(prIssue.find('[data-test="pr-line"]').text()).toContain('#3401')
    // The PR once (critterstack#64): no action badge, the merge order beneath its line.
    expect(prIssue.find('[data-test="pr-action"]').exists()).toBe(false)
    expect(prIssue.find('[data-test="pr-after"]').text()).toBe('after #3399 (pr-first): this depends on it')

    const gate = all.get('gate-run')!
    expect(gate.find('[data-testid="gate-live"]').exists()).toBe(true)
    expect(gate.find('.bm-node-progress').text()).toContain('37')
    expect(gate.find('.bm-node-progress').classes()).toContain('is-stalled')
    // As the board has it today: the chip's leading space is lost to the template's whitespace condensing (pinned, not fixed, here).
    expect(gate.findAll('.bm-node-step').map((s) => s.text())).toEqual(['core', 'http', 'build build ✕', 'docs tests ✕ 3'])
    expect(gate.find('[data-failure="build"]').classes()).toContain('is-failure-build')
    expect(gate.find('.bm-node-detail').classes()).toContain('is-short')

    const stalled = all.get('stalled')!
    expect(stalled.find('.bm-claim-health').text()).toBe('stalled')
    expect(stalled.find('.bm-node-question').text()).toBe('? answer')
    expect(stalled.find('[data-testid="cloud-claim"]').attributes('href')).toBe('https://claude.ai/code/session-1')
    expect(stalled.find('[data-test="node-stance"]').classes()).toContain('is-broken')

    const borrowed = all.get('jasperfx/publish-core')!
    expect(borrowed.attributes('data-borrowed')).toBe('true')
    expect(borrowed.find('.bm-node-owner').text()).toBe('jasperfx /')
    expect(borrowed.find('.bm-node-edit').exists()).toBe(false)

    expect(all.get('landing')!.find('[data-testid="node-landing"]').text()).toBe('· landing #790')
    expect(all.get('broke-base')!.find('.bm-node-detail').text()).toContain('merged #802')
    expect(all.get('stale-gate')!.find('.bm-node-step').classes()).toContain('is-stale')
    expect(all.get('stale-gate')!.find('[data-test="accept-stale"]').exists()).toBe(true)
    expect(all.get('person-step')!.find('[data-testid="person-step"]').exists()).toBe(true)
    expect(all.get('person-step')!.find('.bm-node-person-note').exists()).toBe(true)
    expect(all.get('waits')!.find('.bm-node-detail').text()).toContain('waits on stalled')
    expect(all.get('held-ready')!.find('[data-testid="launch-hold"]').text()).toBe('machine reserved')
    expect(all.get('held-ready')!.find('[data-testid="slice-warnings-badge"]').text()).toBe('⚠ 1')
    expect(all.get('gate-gone')!.find('[data-failure="abandoned"]').text()).toBe('gone ✕')
  })
})
