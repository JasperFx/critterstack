import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import NodeDetailDialog from '../NodeDetailDialog.vue'
import { usePlansStore, type NodeStatus, type PlanStatus } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'
import type { NodeDetail, NodeGitHub } from '@/lib/nodeDetail'

/**
 * A card zoomed in. The wire is stubbed with the shapes NodeDetails.cs and GitHubProse.cs serve; what is
 * pinned is what the modal makes of them: the readiness and binding up top, GitHub's Markdown rendered without ever
 * injecting HTML, a failing check's log tail, neighbours that zoom, the card's actions, and live updates.
 */
enableAutoUnmount(afterEach)

const routerLinkStub = { template: '<a class="router-link"><slot /></a>', props: ['to'] }

function node(overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id: 'fix', kind: 'issue', title: 'Send the outbox inline', status: 'claimed', ready: true, ref: 'JasperFx/wolverine#5030',
    detail: null, observedTitle: null, assignees: null, openPrs: [5044], observedAt: null, dependsOn: [], runId: null,
    checks: 'failure', claimedBy: 'claude', note: 'rebasing', claimHealth: 'held', claimHealthReason: null, claimSession: 'sess-1',
    merge: 'manual-review', plan: 'outbox', color: '#0ea5e9',
    unblocks: 2, unblocksPlans: ['release'], ...overrides,
  }
}

function detail(overrides: Partial<NodeDetail> = {}): NodeDetail {
  return {
    node: node(),
    readiness: 'ready, and claude holds it',
    url: 'https://github.com/JasperFx/wolverine/issues/5030',
    brief: 'Send it **inline**.',
    repository: 'JasperFx/wolverine',
    dependsOn: [],
    unblocks: [
      { plan: 'outbox', id: 'green', title: 'Green', kind: 'test-run-gate', status: 'waiting', ready: false },
      { plan: 'release', id: 'ship', title: 'Ship', kind: 'test-run-gate', status: 'waiting', ready: false },
    ],
    claim: {
      agent: 'claude', claimedAt: '2026-10-16T09:00:00Z', expiresAt: '2026-10-16T09:30:00Z', lastActivityAt: '2026-10-16T09:10:00Z',
      live: true, released: false, session: 'sess-1', note: 'rebasing on main', steps: [],
    },
    questions: [{ id: 'q1', text: 'Rebase or merge?', options: ['rebase', 'merge'], agent: 'claude', session: 'sess-1', askedAt: '2026-10-16T09:05:00Z' }],
    notes: [{ nodeId: 'fix', text: 'Merged by hand in #5044.', links: [], by: 'jeremy', at: '2026-10-16T09:20:00Z' }],
    gateRuns: [],
    timeline: [{ at: '2026-10-16T09:00:00Z', source: 'claim', provenance: 'asserted', node: 'fix', summary: 'claimed by claude', by: 'claude', session: 'sess-1', link: null, tone: null }],
    recall: { repository: 'JasperFx/wolverine', repositoryNotes: [], memories: [{ memoryId: 'm1', title: 'CI needs the fleet', scope: 'repository/JasperFx/wolverine', kind: 'reference', updatedAt: '2026-10-15T00:00:00Z' }] },
    ...overrides,
  }
}

const gitHub: NodeGitHub = {
  ref: 'JasperFx/wolverine#5030',
  issue: {
    number: 5030, title: 'Outbox sends inline', body: 'The **outbox** <script>alert(1)</script>', url: 'https://github.com/JasperFx/wolverine/issues/5030',
    state: 'open', labels: ['bug'], milestone: '6.0', author: 'jeremydmiller', commentCount: 5,
    comments: [1, 2, 3, 4, 5].map((n) => ({ author: 'claude', body: `comment ${n}`, at: '2026-10-15T10:00:00Z', url: null })),
  },
  pullRequests: [{
    number: 5044, title: 'Send the outbox inline', body: 'Fixes #5030', url: 'https://github.com/JasperFx/wolverine/pull/5044', state: 'open',
    review: 'review_required', mergeable: 'conflicting', mergeState: 'dirty', additions: 120, deletions: 14, changedFiles: 6,
    base: 'main', head: 'inline', commentCount: 0, comments: [],
    checks: [
      { name: 'test', state: 'failed', url: 'https://github.com/x', summary: 'OutboxTests', annotations: ['src/OutboxTests.cs:42: Expected 1 but was 0'], logTail: 'Failed OutboxTests.sends\nError: exit 1' },
      { name: 'build', state: 'passed', url: null, summary: null, annotations: [], logTail: null },
    ],
  }],
  fetchedAt: '2026-10-16T09:30:00Z',
  unavailable: null,
}

let answers: { detail: NodeDetail; gitHub: NodeGitHub }
let requests: { url: string; method: string; body: unknown }[]

function respond(status: number, body: unknown) {
  return Promise.resolve({ ok: status >= 200 && status < 300, status, json: () => Promise.resolve(body) } as Response)
}

function stubFetch() {
  requests = []
  vi.stubGlobal('fetch', (url: string, init?: { method?: string; body?: string }) => {
    requests.push({ url, method: init?.method ?? 'GET', body: init?.body ? JSON.parse(init.body) : undefined })
    if (url.startsWith('/api/plans/outbox/nodes/fix/github')) return respond(200, answers.gitHub)
    if (url === '/api/plans/outbox/nodes/fix') return respond(200, answers.detail)
    if (url === '/api/plans/outbox/status') return respond(200, null)
    return respond(200, {})
  })
}

async function render(open = true) {
  const wrapper = mount(NodeDetailDialog, {
    props: { slug: 'outbox', nodeId: 'fix', open },
    global: { stubs: { teleport: true, RouterLink: routerLinkStub } },
  })
  await flushPromises()
  return wrapper
}

describe('NodeDetailDialog', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    answers = { detail: detail(), gitHub }
    stubFetch()
    localStorage.setItem('critterstack.by', 'jeremy')
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
    localStorage.clear()
  })

  it('heads with the id, status, why it is ready and the binding as a link', async () => {
    const modal = await render()

    expect(modal.find('.bm-nd-id').text()).toBe('fix')
    expect(modal.find('.bm-nd-status').text()).toBe('claimed')
    expect(modal.find('[data-test="readiness"]').text()).toBe('ready, and claude holds it')
    expect(modal.find('[data-test="binding"]').attributes('href')).toBe('https://github.com/JasperFx/wolverine/issues/5030')
    expect(modal.find('.bm-nd-title').text()).toBe('Send the outbox inline')
  })

  it('reads the detail and the GitHub text, and nothing at all while closed', async () => {
    await render(false)
    expect(requests).toEqual([])

    await render()
    // The node's progress (critterstack#51) is the third read: only the progress tied to this node.
    expect(requests.map((r) => r.url)).toEqual(['/api/plans/outbox/nodes/fix', '/api/plans/outbox/nodes/fix/github', '/api/progress?plan=outbox&node=fix'])
  })

  it('renders GitHub Markdown without injecting its HTML', async () => {
    const modal = await render()
    const issue = modal.find('[data-test="issue"]')

    expect(issue.find('strong').text()).toBe('outbox')
    expect(issue.find('script').exists()).toBe(false)
    expect(issue.text()).toContain('<script>alert(1)</script>')
  })

  it('shows the most recent comments and the rest on asking', async () => {
    const modal = await render()
    const shown = () => modal.findAll('[data-test="issue"] .bm-nd-comment').map((c) => c.text())

    expect(shown().map((t) => t.slice(-9))).toEqual(['comment 3', 'comment 4', 'comment 5'])
    await modal.find('[data-test="issue"] .bm-nd-more').trigger('click')
    expect(shown()).toHaveLength(5)
  })

  it('explains a failing check with its annotations and the tail of its log', async () => {
    const modal = await render()
    const pr = modal.find('[data-test="pull-request"]')

    expect(pr.text()).toContain('+120 −14 in 6 files')
    expect(pr.text()).toContain('conflicts with main')
    const [failing, passing] = pr.findAll('[data-test="check"]')
    expect(failing!.find('[data-test="log-tail"]').text()).toBe('Failed OutboxTests.sends\nError: exit 1')
    expect(failing!.text()).toContain('src/OutboxTests.cs:42: Expected 1 but was 0')
    expect(passing!.find('[data-test="log-tail"]').exists()).toBe(false)
  })

  it('says why there is no GitHub text rather than showing nothing', async () => {
    answers.gitHub = { ref: null, issue: null, pullRequests: [], fetchedAt: null, unavailable: 'no GitHub token' }
    const modal = await render()

    expect(modal.find('[data-test="github-unavailable"]').text()).toBe('no GitHub token')
  })

  it('shows what is happening now: the claim, the report and the open question', async () => {
    const modal = await render()
    const now = modal.find('[data-test="now"]')

    expect(now.find('[data-test="claim"]').text()).toContain('⚑ claude')
    expect(now.find('[data-test="report"]').text()).toBe('“rebasing on main”')
    expect(now.find('[data-test="open-question"]').text()).toContain('Rebase or merge?')
  })

  it('zooms to a neighbour, across plans', async () => {
    const modal = await render()
    const unblocks = modal.findAll('[data-test="unblocks"]')

    expect(unblocks.map((b) => b.text())).toEqual(['green waiting', 'release/ship waiting'])
    await unblocks[1]!.trigger('click')
    expect(modal.emitted('zoom')).toEqual([['release', 'ship']])
  })

  it('repeats the card\'s actions as the person, and offers no go-ahead (critterstack#41)', async () => {
    answers = { detail: detail({ node: node({ merge: 'merge-on-green' }) }), gitHub }
    const modal = await render()
    expect(modal.find('.bm-nd-approve').exists()).toBe(false)

    await modal.find('.bm-nd-merge').trigger('click')
    await flushPromises()

    expect(requests.find((r) => r.method === 'POST')).toEqual({
      url: '/api/plans/outbox/nodes/fix/merge', method: 'POST', body: { merge: 'manual-review', by: 'jeremy' },
    })
    expect(modal.emitted('changed')).toHaveLength(1)
  })

  it('stays live: a pushed change to the card shows at once and reloads the detail', async () => {
    const plans = usePlansStore()
    const status = (n: NodeStatus): PlanStatus => ({ slug: 'outbox', title: 'Outbox', color: '#0ea5e9', nodes: [n], ready: [], borrowed: [] })
    plans.applyStatus('outbox', status(node()))
    const modal = await render()
    const reads = () => requests.filter((r) => r.url === '/api/plans/outbox/nodes/fix').length
    expect(reads()).toBe(1)

    plans.applyStatus('outbox', status(node({ status: 'pr-open', claimedBy: null })))
    await flushPromises()

    expect(modal.find('.bm-nd-status').text()).toBe('pr-open')
    expect(reads()).toBe(2)
  })

  /** A test-run gate zoomed in — its steps as a list, each step's run, the bar while one is in flight. */
  describe('a test-run gate', () => {
    const RUNNING = '9a1f1a1e-0000-0000-0000-000000000002'
    const FINISHED = '9a1f1a1e-0000-0000-0000-000000000001'

    function gate(overrides: Partial<NodeStatus> = {}): NodeStatus {
      return node({
        kind: 'test-run-gate', status: 'running', ready: false, ref: null, openPrs: null, claimedBy: null, claimSession: null, claimHealth: null,
        detail: 'step postgres running in Bobcat runs — 1 of 3 steps passed',
        steps: [
          { id: 'core', title: 'CoreTests', run: 'dotnet test --project src/CoreTests', state: 'passed', exitCode: 0, at: '2026-10-16T09:00:00Z', evidence: 'run', runId: FINISHED, rerun: 'critterstack gate exec outbox/fix --step core -- dotnet test --project src/CoreTests' },
          { id: 'postgres', title: null, run: 'dotnet test --project src/PostgresqlTests', state: 'running', exitCode: null, at: '2026-10-16T09:05:00Z', evidence: 'run', runId: RUNNING, rerun: 'critterstack gate exec outbox/fix --step postgres -- dotnet test --project src/PostgresqlTests', progress: { runId: RUNNING, done: 5, total: 120, inFlight: 1, stalled: 0, longest: null } },
          { id: 'docs', title: null, run: null, state: 'pending', exitCode: null, at: null, rerun: null },
        ],
        ...overrides,
      })
    }

    function seedRuns() {
      const runs = useRunsStore()
      runs.handleRunStarted({ runId: FINISHED, suite: 'CoreTests', repository: '/repo', branch: 'main', mode: 'supervised', startedAt: '2026-10-16T08:58:30Z', totalScenarios: 120 })
      runs.handleRunFinished({ runId: FINISHED, exitCode: 0, passed: 118, failed: 0, passedOnRetry: 2, indeterminate: 0, finishedAt: '2026-10-16T09:00:00Z', droppedEvents: 37 })
      runs.handleRunStarted({ runId: RUNNING, suite: 'PostgresqlTests', repository: '/repo', branch: 'main', mode: 'supervised', startedAt: '2026-10-16T09:05:00Z', totalScenarios: 275 })
      runs.handleRunProgress({
        runId: RUNNING, elapsedMs: 252_000, completed: 143, total: 275, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
        longestRunningMs: null, peakWorkerRssBytes: null, at: '2026-10-16T09:09:12Z', passed: 140, failed: 3, retried: 2, workersBusy: 4,
      })
      return runs
    }

    it('lists each step with its state, the running one’s bar from the run store, and the exact re-run command', async () => {
      answers = { detail: detail({ node: gate() }), gitHub }
      seedRuns()
      const modal = await render()

      const steps = modal.findAll('[data-test="gate-step"]')
      expect(steps.map((s) => s.find('[data-test="step-state"]').text())).toEqual(['passed', 'running', 'pending'])
      expect(modal.find('[data-test="gate-tally"]').text()).toBe('1 passed, 0 failed, 1 running, 1 pending')

      // The running step's bar follows the run store, which SignalR keeps current: the split is the heartbeat's.
      const running = steps[1]!
      expect(running.find('[data-testid="gate-progress"]').exists()).toBe(true)
      expect(running.find('.bm-gate-bar-count').text()).toBe('143 / 275')
      expect(running.find('[data-testid="gate-progress-split"]').text()).toBe('140 passed · 3 failed · 2 retried · 4 workers busy')
      expect(running.find('[data-test="step-rerun"]').text()).toBe('critterstack gate exec outbox/fix --step postgres -- dotnet test --project src/PostgresqlTests')

      // A finished step keeps its result: its run card, its duration, and the gap its publisher admitted to.
      const finished = steps[0]!
      expect(finished.find('[data-testid="gate-progress"]').exists()).toBe(false)
      expect(finished.find('[data-test="step-run"] a').text()).toBe('CoreTests passed (118 clean, 2 on retry)')
      expect(finished.find('[data-test="step-run"] a').attributes('href')).toBe('/runs/' + FINISHED)
      expect(finished.find('[data-test="step-run"]').text()).toContain('1m30s')
      expect(finished.find('[data-test="step-incomplete"]').text()).toBe('per-test detail incomplete — 37 events dropped on the way here')

      // A step that declares no command gets the shape, not a command.
      expect(steps[2]!.find('[data-test="step-rerun"]').exists()).toBe(false)
      expect(steps[2]!.text()).toContain('critterstack gate exec outbox/fix --step docs -- <command>')
    })

    it('lists a card per unit for a step that ran a Bobcat Gate, the running unit with its own bar', async () => {
      const units = [
        { name: 'CoreTests.net10.0', runId: FINISHED, suite: 'CoreTests', state: 'passed', exitCode: 0, at: '2026-10-16T08:58:30Z' },
        { name: 'PostgresqlTests.net9.0', runId: RUNNING, suite: 'PostgresqlTests', state: 'running', exitCode: null, at: '2026-10-16T09:05:00Z' },
        { name: 'Http.Tests.net10.0', runId: '9a1f1a1e-0000-0000-0000-000000000003', suite: 'Http.Tests', state: 'failed', exitCode: 1, at: '2026-10-16T09:01:00Z' },
      ]
      const node = gate()
      node.steps = [{ ...node.steps![1]!, runId: null, progress: null, units, reason: '2 of 3 units finished, 1 failed: Http.Tests.net10.0' }]
      answers = { detail: detail({ node }), gitHub }
      seedRuns()
      const modal = await render()

      const step = modal.find('[data-test="gate-step"]')
      expect(step.find('[data-test="step-run"]').exists()).toBe(false)
      const cards = step.findAll('[data-test="step-unit"]')
      expect(cards.map((c) => c.find('a').text())).toEqual([
        'CoreTests.net10.0 passed (118 clean, 2 on retry)', 'PostgresqlTests.net9.0 running', 'Http.Tests.net10.0 failed (exit 1)',
      ])
      expect(cards[1]!.find('.bm-gate-bar-count').text()).toBe('143 / 275')
      expect(cards[0]!.find('[data-testid="gate-progress"]').exists()).toBe(false)
      expect(step.find('[data-test="step-reason"]').text()).toBe('2 of 3 units finished, 1 failed: Http.Tests.net10.0')
    })

    it('gives a gate with no steps a card per unit', async () => {
      const units = [
        { name: 'CoreTests.net10.0', runId: FINISHED, suite: 'CoreTests', state: 'passed', exitCode: 0, at: '2026-10-16T08:58:30Z' },
        { name: 'Http.Tests.net10.0', runId: '9a1f1a1e-0000-0000-0000-000000000003', suite: 'Http.Tests', state: 'failed', exitCode: 1, at: '2026-10-16T09:01:00Z' },
      ]
      answers = { detail: detail({ node: { ...gate(), steps: null, units } }), gitHub }
      seedRuns()
      const modal = await render()

      expect(modal.findAll('[data-test="gate-unit"]').map((c) => c.find('a').text())).toEqual([
        'CoreTests.net10.0 passed (118 clean, 2 on retry)', 'Http.Tests.net10.0 failed (exit 1)',
      ])
    })

    it('draws the running step’s bar from the server snapshot when the run store has not seen the run', async () => {
      answers = { detail: detail({ node: gate() }), gitHub }
      const modal = await render()

      const running = modal.findAll('[data-test="gate-step"]')[1]!
      expect(running.find('.bm-gate-bar-count').text()).toBe('5 / 120')
      expect(running.find('[data-testid="gate-progress-split"]').exists()).toBe(false)
    })

    it('moves the bar as run_progress arrives, with no reload', async () => {
      answers = { detail: detail({ node: gate() }), gitHub }
      const runs = seedRuns()
      const modal = await render()

      runs.handleRunProgress({
        runId: RUNNING, elapsedMs: 300_000, completed: 200, total: 275, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
        longestRunningMs: null, peakWorkerRssBytes: null, at: '2026-10-16T09:10:00Z', passed: 196, failed: 4, retried: 2, workersBusy: 4,
      })
      await flushPromises()

      expect(modal.findAll('[data-test="gate-step"]')[1]!.find('.bm-gate-bar-count').text()).toBe('200 / 275')
    })

    it('says why a failed exec step failed, and how long it took', async () => {
      answers = {
        detail: detail({
          node: gate({
            status: 'failed', detail: 'step core exited 1 after 7s: error NETSDK1005 (critterstack gate exec)',
            steps: [{ id: 'core', title: null, run: 'dotnet test', state: 'failed', exitCode: 1, at: '2026-10-16T09:00:00Z', evidence: 'exec', reason: 'exited 1 after 7s: error NETSDK1005', durationMs: 7000, rerun: 'critterstack gate exec outbox/fix --step core -- dotnet test' }],
          }),
        }),
        gitHub,
      }
      const modal = await render()

      const step = modal.find('[data-test="gate-step"]')
      expect(step.find('[data-test="step-state"]').text()).toBe('failed')
      expect(step.find('[data-test="step-reason"]').text()).toBe('exited 1 after 7s: error NETSDK1005')
      expect(step.find('[data-test="step-duration"]').text()).toBe('7s')
      expect(step.text()).toContain('gate exec')
    })

    it('shows a gate with no steps its one run: the bar while it runs, the card once it has finished', async () => {
      answers = { detail: detail({ node: gate({ steps: null, runId: RUNNING, detail: 'PostgresqlTests running', progress: { runId: RUNNING, done: 5, total: 275, inFlight: 1, stalled: 0, longest: null } }) }), gitHub }
      seedRuns()
      const modal = await render()

      expect(modal.findAll('[data-test="gate-step"]')).toHaveLength(0)
      expect(modal.find('[data-test="gate"] .bm-gate-bar-count').text()).toBe('143 / 275')
      expect(modal.find('[data-test="gate-run"] a').text()).toBe('PostgresqlTests running')

      answers = { detail: detail({ node: gate({ steps: null, runId: FINISHED, status: 'done', detail: 'CoreTests passed (118 clean, 2 on retry)' }) }), gitHub }
      const done = await render()
      expect(done.find('[data-testid="gate-progress"]').exists()).toBe(false)
      expect(done.find('[data-test="gate-run"] a').text()).toBe('CoreTests passed (118 clean, 2 on retry)')
      expect(done.find('[data-test="gate-incomplete"]').exists()).toBe(true)
    })

    it('says a step killed at its declared timeout timed out, with its limit', async () => {
      answers = {
        detail: detail({
          node: gate({
            status: 'failed', detail: 'step core timed out (limit 20m) after 20m 0s (critterstack gate exec)',
            steps: [{ id: 'core', title: null, run: 'dotnet test', state: 'failed', exitCode: 137, at: '2026-10-16T09:00:00Z', evidence: 'exec', reason: 'timed out (limit 20m) after 20m 0s', durationMs: 1_200_000, timeout: '00:20:00', timedOut: true, rerun: 'critterstack gate exec outbox/fix --step core --timeout 20m -- dotnet test' }],
          }),
        }),
        gitHub,
      }
      const modal = await render()

      const step = modal.find('[data-test="gate-step"]')
      expect(step.find('[data-test="step-state"]').text()).toBe('timed out')
      expect(step.classes()).toContain('is-timed-out')
      expect(step.find('[data-test="step-limit"]').text()).toBe('limit 20m')
      expect(step.find('[data-test="step-rerun"]').text()).toBe('critterstack gate exec outbox/fix --step core --timeout 20m -- dotnet test')
    })

    it('keeps a stale gate’s steps and says it is stale', async () => {
      answers = { detail: detail({ node: gate({ status: 'stale', detail: 'stale — jeremy asked for it to be verified again; its last pass is from before that', steps: [{ id: 'core', title: null, run: null, state: 'passed', exitCode: 0, at: null, evidence: 'run' }] }) }), gitHub }
      const modal = await render()

      expect(modal.find('[data-test="gate-stale"]').text()).toContain('stale — jeremy asked')
      expect(modal.find('[data-test="step-state"]').text()).toBe('passed')
    })
  })

  // critterstack#16: the node's runs beside its claim, steps and reports.
  describe('runs tagged for the node', () => {
    const running = {
      runId: 'r-2', tag: 'outbox/fix/specs', step: 'specs', unit: null, suite: 'OutboxSpecs', state: 'running', exitCode: null,
      startedAt: '2026-10-16T09:12:00Z', total: 120, finished: 0, passed: null, failed: null, acceptanceFailing: null,
      progress: { runId: 'r-2', done: 37, total: 120, inFlight: 3, stalled: 0, longest: null, passed: 35, failed: 2 },
      href: '/runs/r-2',
    }
    const failed = {
      ...running, runId: 'r-1', tag: 'outbox/fix', step: null, state: 'failed', exitCode: 1, finished: 120, passed: 118, failed: 2,
      progress: null, href: '/runs/r-1', startedAt: '2026-10-16T09:01:00Z',
    }

    it('lists each run with its step, a link to the console and a live bar while one is in flight', async () => {
      answers = { detail: detail({ runs: [running, failed] }), gitHub }
      const modal = await render()

      const rows = modal.findAll('[data-test="node-run"]')
      expect(rows).toHaveLength(2)
      expect(rows[0]!.find('a').attributes('href')).toBe('/runs/r-2')
      expect(rows[0]!.find('a').text()).toBe('OutboxSpecs (step specs) running')
      expect(rows[0]!.findComponent({ name: 'GateProgressBar' }).exists()).toBe(true)
      expect(rows[1]!.find('a').text()).toContain('OutboxSpecs failed')
      expect(rows[1]!.findComponent({ name: 'GateProgressBar' }).exists()).toBe(false)
    })

    it('links a run back to the agent session that started it (critterstack#17)', async () => {
      answers = { detail: detail({ runs: [{ ...failed, session: 'sess-9' }, running] }), gitHub }
      const modal = await render()

      const rows = modal.findAll('[data-test="node-run"]')
      expect(rows[0]!.find('[data-test="run-session"]').text()).toBe('· session sess-9')
      expect(rows[1]!.find('[data-test="run-session"]').exists()).toBe(false)
    })

    it('shows no runs section for a node no run was tagged for, or a server that predates it', async () => {
      answers = { detail: detail({ runs: undefined }), gitHub }
      const modal = await render()

      expect(modal.find('[data-test="node-runs"]').exists()).toBe(false)
    })

    it('says how long a live claim’s lease has left, and the run tag a step declared', async () => {
      vi.useFakeTimers({ toFake: ['Date'] })
      vi.setSystemTime(new Date('2026-10-16T09:05:00Z'))
      try {
        answers = {
          detail: detail({
            claim: {
              agent: 'claude', claimedAt: '2026-10-16T09:00:00Z', expiresAt: '2026-10-16T09:30:00Z', lastActivityAt: '2026-10-16T09:10:00Z',
              live: true, released: false, session: 'sess-1', note: null,
              steps: [{ id: 'specs', title: 'Specs green', state: 'running', note: null, runTag: 'outbox/fix/specs' }],
            },
          }),
          gitHub,
        }
        const modal = await render()

        expect(modal.find('[data-test="lease"]').text()).toBe('· lease runs out in 25m')
        expect(modal.find('[data-test="claim-step"]').text()).toContain('runs tagged outbox/fix/specs')
      } finally {
        vi.useRealTimers()
      }
    })

    it('fetches the detail again when a run for this node starts, and not for another node or a progress tick', async () => {
      const modal = await render()
      const before = requests.filter((r) => r.url === '/api/plans/outbox/nodes/fix').length
      const plans = usePlansStore()

      plans.noteRunActivity({ plan: 'outbox', node: 'other', kind: 'run-started', run: running, at: '2026-10-16T09:12:00Z' })
      plans.noteRunActivity({ plan: 'outbox', node: 'fix', kind: 'run-progressed', run: running, at: '2026-10-16T09:12:01Z' })
      await flushPromises()
      expect(requests.filter((r) => r.url === '/api/plans/outbox/nodes/fix').length).toBe(before)

      plans.noteRunActivity({ plan: 'outbox', node: 'fix', kind: 'run-started', run: running, at: '2026-10-16T09:12:02Z' })
      await flushPromises()
      expect(requests.filter((r) => r.url === '/api/plans/outbox/nodes/fix').length).toBe(before + 1)
      modal.unmount()
    })
  })
})
