import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import type { Component } from 'vue'
import { usePlansStore, type NodeStatus, type PlanStatus, type PlanSummary } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'
import NodeEditor from '@/components/NodeEditor.vue'

// Loaded through a glob rather than an import on purpose: `vue-tsc -b` type-checks whatever a test
// imports under the vitest config, whose `lib: []` has no DOM — and PlanView (`replaceAll`) and its
// YamlView (`document`, `navigator.clipboard`) are DOM code. tsconfig.app already checks them; a
// glob keeps this file's check about the test alone.
const PlanView = Object.values(import.meta.glob<Component>('../PlanView.vue', { eager: true, import: 'default' }))[0]!

/**
 * The plan page: the DAG of one plan, the cards a person reads it by, the go-ahead a person gives
 * the agent loop (stoat#68), and the plan as a document (stoat#65). The wire is stubbed per URL with
 * the shapes PlanStatus.cs serves; what is pinned is what the page does with them.
 */
enableAutoUnmount(afterEach)

/** The DOM, typed by hand: this file is checked under the vitest config, whose `lib: []` has none (see the glob above). */
const dom = globalThis as unknown as {
  window: { dispatchEvent(event: unknown): boolean }
  document: { createElement(tag: string): { dispatchEvent(event: unknown): boolean; remove(): void }; body: { appendChild(node: unknown): void } }
  KeyboardEvent: new (type: string, init: Record<string, unknown>) => unknown
}

const Dummy = { template: '<div />' }

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id,
    kind: 'issue',
    title: `Title of ${id}`,
    status: 'open',
    ready: false,
    ref: null,
    detail: null,
    observedTitle: null,
    assignees: null,
    openPrs: null,
    observedAt: '2026-10-14T09:00:00Z',
    dependsOn: [],
    runId: null,
    checks: null,
    claimedBy: null,
    note: null,
    claimHealth: null,
    claimHealthReason: null,
    claimSession: null,
    approvedForAgents: null,
    merge: null,
    plan: 'train',
    color: '#0ea5e9',
    unblocks: 0,
    unblocksPlans: [],
    ...overrides,
  }
}

function summary(slug: string, title: string, overrides: Partial<PlanSummary> = {}): PlanSummary {
  return {
    slug, title, color: '#0ea5e9', source: 'store', sourcePath: null, valid: true, nodes: 4, errors: [],
    loadedAt: '2026-10-14T08:00:00Z', ...overrides,
  }
}

/** A release train borrowing JasperFx's publish: done → claimed → open, plus a gate. */
function trainStatus(overrides: Partial<PlanStatus> = {}): PlanStatus {
  return {
    slug: 'train',
    title: 'Release train',
    color: '#0ea5e9',
    nodes: [
      node('fix-codegen', { status: 'done', ref: 'JasperFx/wolverine#2101', observedTitle: 'Codegen fix' }),
      node('bump-marten', {
        status: 'claimed', dependsOn: ['fix-codegen', 'jasperfx/publish-core'], ref: 'JasperFx/marten#3300',
        claimedBy: 'claude', claimHealth: 'stalled', claimHealthReason: 'its session is alive but idle',
        claimSession: 'sess-stalled', note: 'waiting on CI', openPrs: [3301], checks: 'failure',
      }),
      node('docs', { ready: true, dependsOn: ['fix-codegen'], ref: 'JasperFx/marten#3302', claimedBy: 'codex', claimHealth: 'held', claimSession: 'sess-held' }),
      node('gate', { kind: 'test-run-gate', status: 'running', dependsOn: ['bump-marten'], runId: 'run-77', detail: 'Marten.Specs running' }),
    ],
    ready: ['docs'],
    borrowed: [
      node('publish-core', { kind: 'publish', status: 'open', ref: 'nuget.org/JasperFx', plan: 'jasperfx', color: '#f97316', unblocks: 2, unblocksPlans: ['train'] }),
    ],
    lastActivityAt: '2026-10-14T09:00:00Z',
    live: true,
    repositories: [],
    ...overrides,
  }
}

interface Sent {
  url: string
  method: string
  body: unknown
}

let status: PlanStatus
let statusCode: number
let statusErrors: string[]
let approveCode: number
let approveBody: unknown
let summaries: PlanSummary[]
let history: unknown[]
let timeline: unknown[]
let requests: Sent[]
let planRunners: unknown[] = []

function json(code: number, value: unknown) {
  return Promise.resolve({ ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(value), text: () => Promise.resolve(String(value)) } as Response)
}

function stubFetch() {
  requests = []
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    requests.push({ url, method, body: init?.body ? JSON.parse(String(init.body)) : undefined })
    if (url.includes('/approve') || url.includes('/expedite') || url.includes('/cloud') || url.includes('/allow-asserted') || url.includes('/reverify') || url.includes('/answer') || url.endsWith('/merge') || url.endsWith('/machine-use')) return json(approveCode, approveBody)
    if (url === '/api/plans/runners') return json(200, planRunners)
    if (url.startsWith('/api/plans/runners/')) return json(202, { commandId: 'c1' })
    if (url === '/api/plans') return json(200, summaries)
    if (url === '/api/plans/train/status') return statusCode === 200 ? json(200, status) : json(statusCode, { errors: statusErrors })
    if (url === '/api/plans/train/history') return json(200, history)
    if (url === '/api/plans/train/timeline') return json(200, timeline)
    if (url === '/api/plans/train/export') {
      return Promise.resolve({ ok: true, status: 200, text: () => Promise.resolve('schema: 1\nslug: train\ntitle: Release train\n') } as Response)
    }
    return json(404, {})
  })
}

let router: Router

async function render(query: Record<string, string> = {}, nodeId?: string) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/plans/:slug', name: 'plan', component: Dummy, props: true },
      { path: '/plans/:slug/nodes/:nodeId', name: 'plan-node', component: Dummy, props: true },
      { path: '/plans', name: 'plans', component: Dummy },
      { path: '/agents/:sessionId', name: 'agent', component: Dummy },
    ],
  })
  await router.push({ path: '/plans/train', query })
  await router.isReady()
  // ElSelect recurses forever when rendered open in jsdom (the node editor's dialog); NodeEditor.test.ts
  // drives the editor itself, and the real selects are checked in a browser.
  const wrapper = mount(PlanView, { props: { slug: 'train', ...(nodeId ? { nodeId } : {}) }, global: { plugins: [router], stubs: { teleport: true, ElSelect: true, ElOption: true } } })
  await flushPromises()
  return wrapper
}

function card(wrapper: Awaited<ReturnType<typeof render>>, title: string) {
  const found = wrapper.findAll('.bm-node').find((c) => c.find('.bm-node-title').text() === title)
  if (!found) throw new Error(`no card titled ${title}`)
  return found
}

function requestsTo(fragment: string) {
  return requests.filter((r) => r.url.includes(fragment))
}

describe('PlanView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    status = trainStatus()
    statusCode = 200
    statusErrors = []
    approveCode = 200
    approveBody = { changed: true }
    summaries = [summary('train', 'Release train'), summary('jasperfx', 'JasperFx core', { color: '#f97316' }), summary('broken', 'Broken plan', { valid: false })]
    history = [
      { version: 1, type: 'plan_created', by: 'jeremy', at: '2026-10-13T10:00:00Z' },
      { version: 2, type: 'node_added', by: 'claude', at: '2026-10-13T10:05:00Z' },
      { version: 3, type: 'node_approved_for_agents', by: 'jeremy', at: '2026-10-13T11:00:00Z' },
    ]
    timeline = [
      { at: '2026-10-13T12:00:00Z', source: 'gate', provenance: 'observed', node: 'gate', summary: 'step core failed (exit 1) after 7s at 48d5763', by: null, session: null, link: null, tone: 'failed' },
      { at: '2026-10-13T11:30:00Z', source: 'claim', provenance: 'asserted', node: 'docs', summary: 'claimed by codex', by: 'codex', session: 'sess-held', link: null, tone: null },
      { at: '2026-10-13T11:00:00Z', source: 'github', provenance: 'observed', node: 'fix-codegen', summary: 'PR #2102 merged', by: null, session: null, link: 'https://github.com/JasperFx/wolverine/pull/2102', tone: 'passed' },
      { at: '2026-10-13T10:05:00Z', source: 'plan', provenance: 'asserted', node: 'retired', summary: 'removed', by: 'jeremy', session: null, link: null, tone: null },
    ]
    stubFetch()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
    localStorage.clear()
  })

  describe('the GitHub sweep', () => {
    it('says on the plan when Stoat cannot read GitHub, and nothing when it can (stoat#151)', async () => {
      expect((await render()).find('[data-testid="github-problem"]').exists()).toBe(false)

      status = { ...trainStatus(), gitHubProblem: "GitHub's rate limit is spent: the sweep resumes at 18:42" }
      const page = await render()
      const banner = page.find('[data-testid="github-problem"]')
      expect(banner.text()).toContain("GitHub's rate limit is spent: the sweep resumes at 18:42. Issue, PR and consume cards show what Stoat last saw.")
    })
  })

  describe('the graph', () => {
    it('draws a card for every node of the plan and every borrowed node, titled by the plan', async () => {
      const page = await render()

      expect(page.find('h2').text()).toBe('Release train')
      expect(page.findAll('.bm-node .bm-node-title').map((t) => t.text()).sort()).toEqual(
        ['Title of bump-marten', 'Title of docs', 'Title of fix-codegen', 'Title of gate', 'Title of publish-core'],
      )
      expect(card(page, 'Title of bump-marten').attributes('data-status')).toBe('claimed')
      expect(card(page, 'Title of docs').attributes('data-ready')).toBe('true')
    })

    it('draws a borrowed node as a ghost named by the plan that owns it, in that plan’s colour', async () => {
      const page = await render()

      const ghost = card(page, 'Title of publish-core')
      expect(ghost.attributes('data-borrowed')).toBe('true')
      expect(ghost.find('.bm-node-owner').text()).toBe('jasperfx /')
      expect(ghost.attributes('style')).toContain('--plan-color: #f97316')
      expect(card(page, 'Title of docs').attributes('data-borrowed')).toBe('false')
      expect(card(page, 'Title of docs').find('.bm-node-owner').exists()).toBe(false)
    })

    it('draws one edge per dependency, solid only where the upstream node is done', async () => {
      const page = await render()

      const edges = page.findAll('path.bm-edge')
      // bump-marten ← fix-codegen and ← jasperfx/publish-core; docs ← fix-codegen; gate ← bump-marten.
      expect(edges).toHaveLength(4)
      expect(edges.filter((e) => e.attributes('data-done') === 'true')).toHaveLength(2)
    })

    // Fixed with this test: a borrowed node's bare dependency ids are relative to ITS plan, and were
    // read as this page's, so a local node that merely shared the name got an edge into the ghost.
    it('draws no edge into a borrowed node from a local node that only shares a name with its upstream', async () => {
      status = trainStatus({
        nodes: [node('build', { status: 'done' }), node('ship', { dependsOn: ['build', 'jasperfx/publish-core'] })],
        ready: [],
        borrowed: [node('publish-core', { kind: 'publish', plan: 'jasperfx', color: '#f97316', dependsOn: ['build'] })],
      })
      const page = await render()

      // ship ← build and ship ← jasperfx/publish-core. jasperfx's own `build` is not on this page.
      expect(page.findAll('path.bm-edge')).toHaveLength(2)
    })

    it('counts on its band the ready cards no agent is on (stoat#235)', async () => {
      // docs is ready by derivation, and held by codex's running session (stoat#121): taken, not offered.
      let page = await render()
      expect(page.get('[data-test="band-ready"]').text()).toBe('0 ready')
      expect(card(page, 'Title of docs').find('.bm-node-ready').exists()).toBe(false)

      status = trainStatus({ nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, claimedBy: null, claimHealth: null } : n)) })
      page = await render()
      expect(page.get('[data-test="band-ready"]').text()).toBe('1 ready')
      expect(card(page, 'Title of docs').find('.bm-node-ready').exists()).toBe(true)
    })

    it('bands the cards by repository, keeping each in its dependency column (stoat#235)', async () => {
      status = trainStatus({
        nodes: [
          node('sdk', { repository: null }),
          node('marten-take', { repository: 'JasperFx/marten', dependsOn: ['sdk'] }),
          node('polecat-take', { repository: 'JasperFx/polecat', dependsOn: ['sdk'] }),
        ],
        ready: [],
        borrowed: [],
        runners: [
          { repository: 'JasperFx/polecat', state: 'no-runner', detail: 'no runner', ready: 0, awaitingGoAhead: 0, working: [], runner: null },
          { repository: 'JasperFx/marten', state: 'no-runner', detail: 'no runner', ready: 0, awaitingGoAhead: 0, working: [], runner: null },
        ],
      } as Partial<PlanStatus>)
      const page = await render()

      // The runner rows' order, then the plan-level band.
      expect(page.findAll('[data-test="band-head"]').map((h) => h.attributes('data-repository'))).toEqual(['JasperFx/polecat', 'JasperFx/marten', ''])
      const top = (title: string) => Number.parseInt(card(page, title).attributes('style')!.match(/top: (\d+)px/)![1]!, 10)
      expect(top('Title of polecat-take')).toBeLessThan(top('Title of marten-take'))
      expect(top('Title of marten-take')).toBeLessThan(top('Title of sdk'))
      // Same dependency column for both takes, right of the sdk.
      const left = (title: string) => card(page, title).attributes('style')!.match(/left: (\d+)px/)![1]
      expect(left('Title of polecat-take')).toBe(left('Title of marten-take'))
      expect(left('Title of sdk')).toBe('0')
      // No runner says so plainly, with its start command one press away.
      expect(page.findAll('[data-test="band-state"]').map((x) => x.text())).toEqual(['no runner', 'no runner'])
      expect(page.get('[data-test="row-command"]').attributes('title')).toContain('stoat run-plan train <a checkout of JasperFx/polecat>')
      // Gone: the Runners section and the Ready chip row.
      expect(page.find('[data-test="runner-rows"]').exists()).toBe(false)
      expect(page.find('.bm-ready-tag').exists()).toBe(false)
    })

    it('a gate whose proof is behind its release branch never shows a bare check (stoat#228)', async () => {
      status = trainStatus({
        nodes: [
          ...trainStatus().nodes,
          node('jfx-gate', {
            kind: 'test-run-gate', status: 'done', ready: false,
            detail: 'all 1 steps passed under stoat gate exec at 96b9202, with uncommitted changes in the tree — main has moved 22 commits past it',
            proof: { commit: '96b9202abcdef', dirty: true, branch: 'main', behind: 22 },
          }),
        ],
      })
      const page = await render()

      const detail = card(page, 'Title of jfx-gate').find('.bm-node-detail')
      expect(detail.text().startsWith('proven at 96b9202 · dirty · 22 behind main — ')).toBe(true)
      expect(detail.classes()).toContain('is-proof-warn')
    })

    it('a repository pinning a package below what one of its upstream releases needs is never silent (stoat#231)', async () => {
      status = trainStatus({
        nodes: [
          ...trainStatus().nodes,
          node('wv-take-jasperfx', {
            kind: 'consume', status: 'done', ready: false,
            detail: 'pinned 2.100.0 (published 2.100.0)',
            versionSkew: ['Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0'],
          }),
        ],
      })
      const page = await render()

      const detail = card(page, 'Title of wv-take-jasperfx').find('.bm-node-detail')
      expect(detail.text()).toBe('⚠ Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0 — pinned 2.100.0 (published 2.100.0)')
      expect(detail.classes()).toContain('is-proof-warn')
    })

    it('a waiting card never hides what it is ultimately waiting on (stoat#233)', async () => {
      status = trainStatus({
        nodes: [
          ...trainStatus().nodes,
          node('wv-gate', {
            kind: 'test-run-gate', status: 'waiting', ready: false, detail: 'no run observed', stance: 'waiting',
            blockedBy: [{ id: 'p0-sdk', plan: 'train', stance: 'you', why: 'your go-ahead', holds: 142 }], blockedByTotal: 3,
          }),
        ],
      })
      const page = await render()

      expect(card(page, 'Title of wv-gate').find('.bm-node-detail').text()).toBe('waits on p0-sdk (✋ your go-ahead) + 2 more — no run observed')
    })

    it('reads a failed gate an agent is still on as failing, and says why it failed (stoat#121)', async () => {
      status = trainStatus({
        nodes: [
          ...trainStatus().nodes,
          node('pass-safety', {
            kind: 'test-run-gate', status: 'failed', ready: true, claimedBy: 'claude', claimHealth: 'held', claimSession: 'sess-held',
            detail: 'step http exited 1 after 7s: error NETSDK1005 (stoat gate exec)',
            steps: [{ id: 'http', title: null, run: null, state: 'failed', exitCode: 1, at: null, evidence: 'exec', reason: 'exited 1 after 7s: error NETSDK1005' }],
          }),
          node('dead', { kind: 'test-run-gate', status: 'failed', ready: true, claimedBy: 'gemini', claimHealth: 'orphaned', detail: 'core exited 2' }),
        ],
        ready: ['pass-safety', 'dead'],
      })
      const page = await render()

      const failing = card(page, 'Title of pass-safety')
      expect(failing.attributes('data-status')).toBe('failing')
      expect(failing.find('.bm-node-status').text()).toBe('failing')
      expect(failing.find('.bm-node-ready').exists()).toBe(false)
      expect(failing.find('.bm-node-detail').text()).toBe('agent still on it — step http exited 1 after 7s: error NETSDK1005 (stoat gate exec)')
      expect(failing.find('.bm-node-step').attributes('title')).toContain('exited 1 after 7s: error NETSDK1005')

      // An orphaned claim's agent is gone: the failure is the verdict, and the node is up for grabs.
      const dead = card(page, 'Title of dead')
      expect(dead.find('.bm-node-status').text()).toBe('failed')
      expect(dead.find('.bm-node-ready').exists()).toBe(true)
      expect(page.get('[data-test="band-ready"]').text()).toBe('1 ready')
    })

    it('marks a node a person left a note on, with the note as the tooltip, and its status unchanged (stoat#119)', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'gate'
          ? { ...n, personNote: { nodeId: 'gate', text: 'Ran it by hand: green.', links: [], by: 'jeremy', at: '2026-10-15T12:00:00Z' } }
          : n)),
      })
      const page = await render()

      const note = card(page, 'Title of gate').find('.bm-node-person-note')
      expect(note.attributes('title')).toContain("jeremy")
      expect(note.attributes('title')).toContain("a person's word, not observed")
      expect(note.attributes('title')).toContain('Ran it by hand: green.')
      expect(card(page, 'Title of gate').attributes('data-status')).toBe('running')
      expect(card(page, 'Title of docs').find('.bm-node-person-note').exists()).toBe(false)
    })

    it('answers what the agent on a card asked, as the person at the page (stoat#114)', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs'
          ? { ...n, question: { id: 'q1', text: 'Which default?', options: ['5 minutes', '15 minutes'], agent: 'codex', session: null, askedAt: 'x' } }
          : n)),
      })
      const prompt = vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '15 minutes', action: 'confirm' } as never)
      const page = await render()
      requests = []

      const button = card(page, 'Title of docs').find('.bm-node-question')
      expect(button.attributes('title')).toBe('codex asks: Which default? (.)')
      await button.trigger('click')
      await flushPromises()

      expect(prompt.mock.calls[0][0]).toBe('Which default?\n\nOptions: 5 minutes · 15 minutes')
      const [answered] = requestsTo('/answer')
      expect(answered).toEqual({ url: '/api/plans/train/nodes/docs/questions/q1/answer', method: 'POST', body: { answer: '15 minutes', by: 'jeremy' } })
    })

    it('sends accepted partial work back, and offers it only on a card whose partial was accepted (stoat#229)', async () => {
      const partial = { leftOut: ['the docs page'], by: 'agent', at: 'x', label: 'partial' }
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs'
          ? { ...n, status: 'done', partial, partialAccepted: { by: 'jeremy', at: '2026-11-05T12:00:00Z' } }
          : n)),
      })
      vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()
      requests = []

      expect(card(page, 'Title of gate').find('[data-test="send-back-partial"]').exists()).toBe(false)
      const button = card(page, 'Title of docs').get('[data-test="send-back-partial"]')
      expect(button.attributes('title')).toContain('accepted as partial by jeremy')
      await button.trigger('click')
      await flushPromises()

      const [sent] = requestsTo('/accept-partial')
      expect(sent.method).toBe('DELETE')
      expect(sent.url).toContain('/api/plans/train/nodes/docs/accept-partial?by=')
    })

    it('says what a ready node is held back for instead of ready (stoat#101)', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, claimedBy: null, claimHealth: null, waitingOn: ['postgres'] } : n)),
      })
      const page = await render()

      const docs = card(page, 'Title of docs')
      expect(docs.find('.bm-node-ready').text()).toBe('waiting on postgres')
      expect(docs.find('.bm-node-ready').classes()).toContain('is-waiting-on')
      expect(page.find('.bm-ready-tag').exists()).toBe(false)
    })

    it('badges only a stalled or orphaned claim, with the reason as its tooltip', async () => {
      status = trainStatus({
        nodes: [
          ...trainStatus().nodes,
          node('orphan', { status: 'claimed', claimedBy: 'gemini', claimHealth: 'orphaned', claimHealthReason: 'its session is gone (killed-mid-turn)' }),
          node('unlinked', { status: 'claimed', claimedBy: 'someone', claimHealth: 'unlinked' }),
        ],
      })
      const page = await render()

      const stalled = card(page, 'Title of bump-marten').find('.bm-claim-health')
      expect(stalled.text()).toBe('stalled')
      expect(stalled.classes()).toContain('is-stalled')
      expect(stalled.attributes('title')).toBe('its session is alive but idle')

      expect(card(page, 'Title of orphan').find('.bm-claim-health').classes()).toContain('is-orphaned')
      // A held claim is the normal case, and an unlinked one is what every claim looked like before
      // sessions were observed: neither is news.
      expect(card(page, 'Title of docs').find('.bm-node-claim').text()).toContain('codex')
      expect(card(page, 'Title of docs').find('.bm-claim-health').exists()).toBe(false)
      expect(card(page, 'Title of unlinked').find('.bm-claim-health').exists()).toBe(false)
    })

    it('links a claim to its agent’s page when the session is known, and leaves an unlinked one as text', async () => {
      status = trainStatus({
        nodes: [...trainStatus().nodes, node('unlinked', { status: 'claimed', claimedBy: 'someone', claimHealth: 'unlinked' })],
      })
      const page = await render()

      const held = card(page, 'Title of docs').find('a.bm-node-agent')
      expect(held.attributes('href')).toBe('/agents/sess-held')
      expect(held.text()).toBe('⚑ codex')
      // A stalled agent's page is exactly where a person goes next, so it links too.
      expect(card(page, 'Title of bump-marten').find('a.bm-node-agent').attributes('href')).toBe('/agents/sess-stalled')

      const unlinked = card(page, 'Title of unlinked')
      expect(unlinked.find('a.bm-node-agent').exists()).toBe(false)
      expect(unlinked.find('.bm-node-agent').text()).toBe('⚑ someone')

      await held.trigger('click')
      await flushPromises()
      expect(router.currentRoute.value.fullPath).toBe('/agents/sess-held')
    })

    it('makes a row one line taller for a claimed card, and leaves the other rows alone', async () => {
      const page = await render()
      const height = (title: string) => card(page, title).attributes('style')?.match(/height: (\d+)px/)?.[1]
      const top = (c: ReturnType<typeof card>) => Number(c.attributes('style')?.match(/top: (\d+)px/)?.[1])

      expect(height('Title of docs')).toBe('135')
      expect(height('Title of bump-marten')).toBe('135')

      // A row's cards share its height, and a row holding no claim keeps the plain one.
      const cards = page.findAll('.bm-node')
      for (const c of cards) {
        const sameRow = cards.filter((o) => top(o) === top(c))
        const claimed = sameRow.some((o) => o.find('.bm-node-claim').exists())
        expect(c.attributes('style')).toContain(`height: ${claimed ? 135 : 118}px`)
      }

      // With nothing claimed, every row is the plain height.
      status = trainStatus({ nodes: trainStatus().nodes.map((n) => ({ ...n, claimedBy: null, claimHealth: null, claimSession: null })) })
      const unclaimed = await render()
      expect(unclaimed.findAll('.bm-node').every((c) => c.attributes('style')?.includes('height: 118px'))).toBe(true)
    })

    it('opens the node editor to add a node, or to edit one of this plan’s own cards but not a borrowed one', async () => {
      const page = await render()
      const editor = page.findComponent(NodeEditor)
      expect(editor.props('request')).toBeNull()

      await page.find('.bm-add-node').trigger('click')
      expect(editor.props('request')).toEqual({ mode: 'add' })
      editor.vm.$emit('close')
      await flushPromises()
      expect(editor.props('request')).toBeNull()

      // Another plan's node is that plan's to edit.
      expect(card(page, 'Title of publish-core').find('.bm-node-edit').exists()).toBe(false)
      await card(page, 'Title of gate').find('.bm-node-edit').trigger('click')
      expect(editor.props('request')).toEqual({ mode: 'edit', id: 'gate' })
      expect(editor.props('nodes').map((n: NodeStatus) => n.id)).toEqual(['fix-codegen', 'bump-marten', 'docs', 'gate'])
    })

    it('closes the editor and refetches the status when a node is saved', async () => {
      const page = await render()
      await page.find('.bm-add-node').trigger('click')
      requests = []

      page.findComponent(NodeEditor).vm.$emit('saved')
      await flushPromises()

      expect(page.findComponent(NodeEditor).props('request')).toBeNull()
      expect(requestsTo('/api/plans/train/status')).toHaveLength(1)
    })

    it('spins on a node an agent is on right now or that is observed running, and no other', async () => {
      const page = await render()

      expect(card(page, 'Title of docs').find('.bm-spinner').exists()).toBe(true)
      expect(card(page, 'Title of gate').find('.bm-spinner').attributes('title')).toBe('running now')
      // A stalled claim's agent is not there: no spinner, no glow.
      expect(card(page, 'Title of bump-marten').find('.bm-spinner').exists()).toBe(false)
      expect(card(page, 'Title of docs').attributes('data-worked')).toBe('true')
      expect(card(page, 'Title of bump-marten').attributes('data-worked')).toBe('false')
    })

    it('brings the cards agents are on into view one after another', async () => {
      const page = await render()
      const go = page.find('.bm-go-worked')
      expect(go.text()).toContain('go to running (2)')

      // Board order: docs (column 1) before gate (column 2).
      await go.trigger('click')
      expect(card(page, 'Title of docs').attributes('data-focus')).toBe('true')
      await go.trigger('click')
      expect(card(page, 'Title of gate').attributes('data-focus')).toBe('true')
      expect(card(page, 'Title of docs').attributes('data-focus')).toBe('false')
    })

    it('flashes a card whose status changed, and only once the page has a status to compare with', async () => {
      const page = await render()
      expect(page.findAll('.bm-node[data-flash="true"]')).toHaveLength(0)

      usePlansStore().applyStatus('train', trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, status: 'done', claimHealth: null } : n)),
      }))
      await flushPromises()

      expect(card(page, 'Title of docs').attributes('data-flash')).toBe('true')
      expect(card(page, 'Title of gate').attributes('data-flash')).toBe('false')
    })

    it('counts a PR’s CI on its card when the sweep has counted it', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) =>
          n.id === 'bump-marten' ? { ...n, checks: 'pending', checkCounts: { running: 2, passed: 3, failed: 1, total: 6 } } : n),
      })
      const page = await render()

      const ci = card(page, 'Title of bump-marten').find('a.bm-ci')
      expect(ci.text()).toBe('● CI 3✓ 1✕ 2⟳ /6')
      expect(ci.attributes('title')).toBe('CI: pending — 3 passed, 1 failed, 2 running of 6 checks')
    })

    it('shows an issue card’s PRs as one line each, the number linking to the PR (stoat#130)', async () => {
      const prs = [
        { number: 3301, url: 'https://github.com/JasperFx/marten/pull/3301', state: 'open', checks: 'failure',
          checkCounts: { running: 0, passed: 5, failed: 1, total: 6 }, failingChecks: ['test'], review: 'review_required',
          mergeable: 'conflicting', mergeState: 'dirty', headSha: 'abc', mergedAt: null, base: 'main' },
        { number: 3299, url: 'https://github.com/JasperFx/marten/pull/3299', state: 'closed', checks: null, checkCounts: null,
          failingChecks: [], review: null, mergeable: null, mergeState: null, headSha: 'def', mergedAt: null, base: 'main' },
      ]
      status = trainStatus({ nodes: trainStatus().nodes.map((n) => (n.id === 'bump-marten' ? { ...n, prs } : n)) })
      const page = await render()

      const lines = card(page, 'Title of bump-marten').findAll('[data-test="pr-line"]')
      expect(lines.map((l) => l.attributes('title'))).toEqual([
        '⇄ #3301  open · conflicts with main · CI ✕ 1 failed (test) · review: review required',
        '⇄ #3299  closed unmerged',
      ])
      expect(lines[0].findAll('.bm-pr-part').map((p) => p.text())).toEqual(['open', 'conflicts with main', 'CI ✕ 1 failed (test)', 'review: review required'])
      expect(lines[1].find('.bm-pr-part').classes()).toContain('is-failed')
      const link = lines[0].find('a')
      expect(link.attributes('href')).toBe('https://github.com/JasperFx/marten/pull/3301')
      expect(link.attributes('target')).toBe('_blank')
      // The line carries CI now, so the old chip is not said twice.
      expect(card(page, 'Title of bump-marten').find('a.bm-ci').exists()).toBe(false)
    })

    it('prefers the agent’s note on a card, and links out to the issue, its PR’s CI and the gate’s run', async () => {
      const page = await render()

      const bump = card(page, 'Title of bump-marten')
      expect(bump.find('.bm-node-detail').text()).toBe('waiting on CI')
      expect(bump.find('a.bm-node-kind').attributes('href')).toBe('https://github.com/JasperFx/marten/issues/3300')
      const ci = bump.find('a.bm-ci')
      expect(ci.attributes('href')).toBe('https://github.com/JasperFx/marten/pull/3301')
      expect(ci.attributes('data-checks')).toBe('failure')
      expect(ci.text()).toBe('✕ CI')

      expect(card(page, 'Title of fix-codegen').find('.bm-node-detail').text()).toBe('Codegen fix')
      const gate = card(page, 'Title of gate')
      expect(gate.find('.bm-node-detail').text()).toBe('Marten.Specs running')
      expect(gate.findAll('a').map((a) => a.attributes('href'))).toContain('http://localhost:5525/runs/run-77')
    })

    it('shows the plan’s activity newest first, naming the node, the agent and what happened', async () => {
      const page = await render({ view: 'activity' })

      const rows = page.findAll('.bm-activity-row')
      expect(rows.map((r) => r.find('.bm-activity-summary').text())).toEqual([
        'step core failed (exit 1) after 7s at 48d5763', 'claimed by codex', 'PR #2102 merged', 'removed',
      ])
      expect(rows.map((r) => r.find('.bm-activity-node').text())).toEqual(['gate', 'docs', 'fix-codegen', 'retired'])
      expect(rows[0].classes()).toContain('tone-failed')
      // An agent's word is marked as said, never drawn like an observation.
      expect(rows[1].classes()).toContain('is-asserted')
      expect(rows[0].classes()).toContain('is-observed')
    })

    it('links an agent to its page, and an issue or PR to GitHub', async () => {
      const page = await render({ view: 'activity' })
      const rows = page.findAll('.bm-activity-row')

      expect(rows[1].find('a.bm-activity-by').attributes('href')).toBe('/agents/sess-held')
      expect(rows[2].find('a.bm-activity-summary').attributes('href')).toBe('https://github.com/JasperFx/wolverine/pull/2102')
    })

    it('goes to the graph for the node an activity line names, and a removed node is just its name', async () => {
      const page = await render({ view: 'activity' })
      const rows = page.findAll('.bm-activity-row')
      expect(rows[3].find('button.bm-activity-node').exists()).toBe(false)

      await rows[1].find('button.bm-activity-node').trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query.view).toBeUndefined()
      expect(card(page, 'Title of docs').attributes('data-focus')).toBe('true')
    })

    it('falls back to the plan’s own stream on a server that has no timeline yet', async () => {
      vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
        if (url === '/api/plans/train/timeline') return json(404, {})
        if (url === '/api/plans/train/history') return json(200, history)
        if (url === '/api/plans/train/status') return json(200, status)
        if (url === '/api/plans') return json(200, summaries)
        if (url === '/api/plans/runners') return json(200, [])
        return json(404, init ? {} : {})
      })
      const page = await render({ view: 'activity' })

      expect(page.findAll('.bm-activity-row').map((r) => r.find('.bm-activity-summary').text()))
        .toEqual(['node approved for agents', 'node added', 'plan created'])
    })

    it('narrows the activity to one source', async () => {
      const page = await render({ view: 'activity' })
      expect(page.find('.bm-activity-count').text()).toBe('4 of 4')

      await page.findAll('.bm-activity-filter').find((b) => b.text() === 'agents')!.trigger('click')

      expect(page.findAll('.bm-activity-row').map((r) => r.find('.bm-activity-summary').text())).toEqual(['claimed by codex'])
      expect(page.find('.bm-activity-count').text()).toBe('1 of 4')
    })

    it('offers every valid plan from the dropdown, with this one marked current (stoat#209)', async () => {
      const page = await render()

      const options = page.findAll('.bm-plan-option')
      expect(options.map((c) => c.text())).toEqual(['Release train', 'JasperFx core'])
      expect(options[0].classes()).toContain('is-current')
      expect(options[1].classes()).not.toContain('is-current')
      expect(options[1].attributes('href')).toBe('/plans/jasperfx')
    })

    it('keeps the open view going to another plan, and asks for that plan', async () => {
      const page = await render({ view: 'activity' })

      expect(page.findAll('.bm-plan-option')[1].attributes('href')).toBe('/plans/jasperfx?view=activity')

      await page.setProps({ slug: 'jasperfx' })
      await flushPromises()
      expect(requestsTo('/api/plans/jasperfx/status')).toHaveLength(1)
    })

    it('keeps the tokens in a popover on the cost, and shows them with no cost to hang them on', async () => {
      const usage = [{ model: 'claude-sonnet-5-5', input: 3400, output: 778200, cacheRead: 225800000, cacheWrite: 6100000, thinking: 0, costUsd: 54.95, total: 232681600 }]
      status = trainStatus({ spentUsd: 54.96, costedAttempts: 46, usage })
      let page = await render()
      expect(page.get('button[data-testid="plan-cost"]').text()).toBe('$54.96 · 46 attempts ▾')
      expect(page.get('[data-test="token-usage-row"]').text()).toContain('claude-sonnet-5-5')

      status = trainStatus({ usage })
      page = await render()
      expect(page.get('button[data-testid="plan-cost"]').text()).toBe('tokens ▾')
    })

    it('shows a cost with no tokens as plain status, with nothing to press', async () => {
      status = trainStatus({ spentUsd: 1.5, costedAttempts: 1 })
      const page = await render()

      expect(page.get('[data-testid="plan-cost"]').element.tagName).toBe('SPAN')
    })

    it("makes the plan's controls toggles that say whether they are on, and leaves the machine's hold to the top bar (stoat#236)", async () => {
      const page = await render()

      const realize = page.get('[data-test="realize-issues"]')
      expect(realize.attributes('aria-pressed')).toBe('false')
      expect(realize.text()).toContain('runners create issues: off')
      expect(page.get('[data-test="agent-cap-pill"]').attributes('aria-pressed')).toBe('false')
      expect(page.find('[data-test="hold-target"]').exists()).toBe(false)

      status = trainStatus({ realizeIssues: true, agentCap: { cap: 2, inUse: 1, holders: [], full: false } })
      const on = await render()
      expect(on.get('[data-test="realize-issues"]').attributes('aria-pressed')).toBe('true')
      expect(on.get('[data-test="agent-cap-pill"]').attributes('aria-pressed')).toBe('true')
      expect(on.get('[data-test="agent-cap-pill"]').text()).toContain('1 of 2 agents')
    })

    it('shows the agents working the plan above the graph, worst health first', async () => {
      const page = await render()

      const agents = page.findAll('.bm-plan-agent')
      expect(agents.map((a) => a.attributes('data-health'))).toEqual(['stalled', 'held'])
      expect(agents[0].text()).toContain('claude')
      expect(agents[0].text()).toContain('on bump-marten')
      expect(agents[0].attributes('href')).toBe('/agents/sess-stalled')
    })
  })

  describe('zooming into a card (stoat#139)', () => {
    it('opens the node through its deep link when the card itself is clicked, and not for one of its buttons', async () => {
      const page = await render()

      await card(page, 'Title of bump-marten').find('.bm-node-title').trigger('click')
      await flushPromises()
      expect(router.currentRoute.value.name).toBe('plan-node')
      expect(router.currentRoute.value.params).toEqual({ slug: 'train', nodeId: 'bump-marten' })

      await router.push({ name: 'plan', params: { slug: 'train' } })
      await card(page, 'Title of docs').find('.bm-node-edit').trigger('click')
      await flushPromises()
      expect(router.currentRoute.value.name).toBe('plan')
    })

    it('zooms a borrowed card on the page of the plan that owns it', async () => {
      const page = await render()

      await card(page, 'Title of publish-core').find('.bm-node-title').trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.params).toEqual({ slug: 'jasperfx', nodeId: 'publish-core' })
    })

    it('opens straight onto the node from the deep link, from the status it already has', async () => {
      const page = await render({}, 'docs')

      const modal = page.find('.bm-node-zoom')
      expect(modal.exists()).toBe(true)
      expect(modal.find('.bm-nd-title').text()).toBe('Title of docs')
      expect(requests.map((r) => r.url)).toContain('/api/plans/train/nodes/docs')
      expect(requests.map((r) => r.url)).toContain('/api/plans/train/nodes/docs/github')
    })
  })

  describe('the go-ahead for agents', () => {
    it('offers it on an open issue of this plan only — not a done one, a borrowed one, or another kind', async () => {
      status = trainStatus({
        borrowed: [node('upstream-issue', { plan: 'jasperfx', color: '#f97316', ref: 'JasperFx/jasperfx#12' })],
        nodes: [...trainStatus().nodes, node('needs-upstream', { dependsOn: ['jasperfx/upstream-issue'] })],
      })
      const page = await render()

      expect(card(page, 'Title of docs').find('.bm-node-approve').text()).toBe('approve for agents')
      expect(card(page, 'Title of needs-upstream').find('.bm-node-approve').exists()).toBe(true)
      expect(card(page, 'Title of fix-codegen').find('.bm-node-approve').exists()).toBe(false)
      expect(card(page, 'Title of upstream-issue').find('.bm-node-approve').exists()).toBe(false)
      // A gate takes no go-ahead; its one person's control is "allow asserted" (stoat#98).
      expect(card(page, 'Title of gate').text()).not.toContain('approve for agents')
    })

    it('pills an issue’s merge policy, review by default, and asks before turning review off', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()
      requests = []

      const pill = card(page, 'Title of docs').find('.bm-node-merge')
      // 🔎, never 👤: that is the icon of a step a person does (stoat#238).
      expect(pill.text()).toBe('🔎')
      expect(pill.attributes('aria-label')).toBe('manual review')
      expect(pill.classes()).toContain('is-manual-review')
      // A gate opens no PR, so it has no policy to show.
      expect(card(page, 'Title of gate').find('.bm-node-merge').exists()).toBe(false)

      await pill.trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][1]).toBe('Merge on green?')
      expect(requestsTo('/merge')).toEqual([
        { url: '/api/plans/train/nodes/docs/merge', method: 'POST', body: { merge: 'merge-on-green', by: 'jeremy' } },
      ])
    })

    it('shows auto-merge, and switches back to review without asking', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({ nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, merge: 'merge-on-green' } : n)) })
      const confirm = vi.spyOn(ElMessageBox, 'confirm')
      const page = await render()
      requests = []

      const pill = card(page, 'Title of docs').find('.bm-node-merge')
      expect(pill.text()).toBe('🤖')
      expect(pill.attributes('aria-label')).toBe('merge on green')
      expect(pill.classes()).toContain('is-merge-on-green')

      await pill.trigger('click')
      await flushPromises()

      expect(confirm).not.toHaveBeenCalled()
      expect(requestsTo('/merge')[0].body).toEqual({ merge: 'manual-review', by: 'jeremy' })
    })

    it('shows a consume’s pin-bump PR and pills its merge policy, only once the runner has opened one (stoat#226)', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const bumpPr = { number: 40, url: 'https://github.com/JasperFx/wolverine/pull/40', state: 'open', checks: 'success',
        checkCounts: null, failingChecks: [], review: null, mergeable: 'mergeable', mergeState: 'clean', headSha: 'abc', mergedAt: null, base: 'main' }
      const take = { kind: 'consume', status: 'waiting', ref: 'JasperFx/wolverine:Weasel.Core', bumpDue: '9.49.0' } as Partial<NodeStatus>
      status = trainStatus({
        nodes: [...trainStatus().nodes,
          node('wv-take-weasel', { ...take, prs: [bumpPr], merge: 'manual-review' }),
          node('wv-take-marten', take)],
      })
      const page = await render()
      requests = []

      const riding = card(page, 'Title of wv-take-weasel')
      expect(riding.findAll('[data-test="pr-line"]').map((l) => l.find('.bm-pr-number').text())).toEqual(['⇄ #40'])
      // With no pin-bump PR there is nothing whose merge a policy could govern.
      expect(card(page, 'Title of wv-take-marten').find('.bm-node-merge').exists()).toBe(false)
      expect(card(page, 'Title of wv-take-marten').findAll('[data-test="pr-line"]')).toHaveLength(0)

      const pill = riding.find('.bm-node-merge')
      expect(pill.text()).toBe('🔎')
      expect(pill.attributes('aria-label')).toBe('manual review')
      await pill.trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain("the pin-bump PR that moves 'wv-take-weasel'")
      expect(requestsTo('/merge')).toEqual([
        { url: '/api/plans/train/nodes/wv-take-weasel/merge', method: 'POST', body: { merge: 'merge-on-green', by: 'jeremy' } },
      ])
    })

    it('turns nothing off when the auto-merge confirm is dismissed', async () => {
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render()
      requests = []

      await card(page, 'Title of docs').find('.bm-node-merge').trigger('click')
      await flushPromises()

      expect(requestsTo('/merge')).toEqual([])
    })

    it('approves with a POST that says who, then refetches the status', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      const page = await render()
      requests = []

      await card(page, 'Title of docs').find('.bm-node-approve').trigger('click')
      await flushPromises()

      const [approve] = requestsTo('/approve')
      expect(approve).toEqual({ url: '/api/plans/train/nodes/docs/approve', method: 'POST', body: { by: 'jeremy' } })
      expect(requestsTo('/api/plans/train/status')).toHaveLength(1)
    })

    it('shows an approved issue as approved, by whom, and withdraws it with a DELETE after a confirm', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, approvedForAgents: { by: 'pat', at: '2026-10-13T11:00:00Z' } } : n)),
      })
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()

      const button = card(page, 'Title of docs').find('.bm-node-approve')
      expect(button.classes()).toContain('is-approved')
      expect(button.text()).toBe('✓ agents')
      expect(button.attributes('title')).toContain('approved for agents by pat')

      await button.trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain("stops offering 'docs'")
      expect(confirm.mock.calls[0][2]).toMatchObject({ autofocus: false })
      const [withdraw] = requestsTo('/approve')
      expect(withdraw.method).toBe('DELETE')
      expect(withdraw.url).toBe('/api/plans/train/nodes/docs/approve?by=jeremy')
    })

    it('withdraws nothing when the confirm is dismissed', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, approvedForAgents: { by: 'pat', at: '2026-10-13T11:00:00Z' } } : n)),
      })
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render()

      await card(page, 'Title of docs').find('.bm-node-approve').trigger('click')
      await flushPromises()

      expect(requestsTo('/approve')).toHaveLength(0)
    })

    it('says why the server refused a go-ahead', async () => {
      approveCode = 400
      approveBody = { errors: ['Node docs is not an issue node.'] }
      const error = vi.spyOn(ElMessage, 'error').mockImplementation(() => ({ close: () => {} }) as never)
      const page = await render()

      await card(page, 'Title of docs').find('.bm-node-approve').trigger('click')
      await flushPromises()

      expect(error).toHaveBeenCalledWith('Node docs is not an issue node.')
    })
  })

  describe('a band\'s go-ahead (stoat#235, a column\'s in stoat#127)', () => {
    function columnStatus(): PlanStatus {
      return trainStatus({
        nodes: [
          node('results-json', { ref: 'JasperFx/bobcat#571', approvable: true }),
          node('cell-converters', { ref: 'JasperFx/bobcat#572', approvable: true }),
          node('step-logs', { ref: 'JasperFx/bobcat#573', approvedForAgents: { by: 'pat', at: '2026-10-16T10:00:00Z' } }),
          node('unbound', { status: 'unrealized' }),
          node('later', { dependsOn: ['results-json'], approvable: false }),
        ],
        borrowed: [],
      })
    }

    it('offers approve all on a band with approvable cards, every column of it, and nothing on a band with none', async () => {
      status = columnStatus()
      status.nodes.push(node('elsewhere', { repository: 'JasperFx/marten' }))
      const page = await render()

      const heads = page.findAll('[data-test="band-head"]')
      expect(heads.map((h) => h.attributes('data-repository'))).toEqual(['JasperFx/marten', ''])
      expect(heads[0]!.find('[data-test="band-approve"]').exists()).toBe(false)
      expect(heads[1]!.get('[data-test="band-approve"]').text()).toBe('approve all 2 in plan-level')
      expect(heads[1]!.get('[data-test="band-withdraw"]').text()).toBe('withdraw all 1')
      expect(heads[1]!.get('[data-test="band-ready"]').text()).toContain('2 need a go-ahead')
    })

    it('confirms naming every card, then approves them in one request', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = columnStatus()
      approveBody = { approved: ['results-json', 'cell-converters'], skipped: [] }
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()

      await page.find('[data-test="band-approve"]').trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toBe('Approve 2 cards for agents: results-json, cell-converters?')
      expect(requestsTo('/approve')).toEqual([
        { url: '/api/plans/train/approve', method: 'POST', body: { nodes: ['results-json', 'cell-converters'], by: 'jeremy' } },
      ])
    })

    it('approves nothing when the confirm is dismissed', async () => {
      status = columnStatus()
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render()

      await page.find('[data-test="band-approve"]').trigger('click')
      await flushPromises()

      expect(requestsTo('/approve')).toHaveLength(0)
    })

    it('says which cards the server left alone', async () => {
      status = columnStatus()
      approveBody = { approved: ['results-json'], skipped: [{ node: 'cell-converters', reason: 'already done' }] }
      vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const warning = vi.spyOn(ElMessage, 'warning').mockImplementation(() => ({ close: () => {} }) as never)
      const page = await render()

      await page.find('[data-test="band-approve"]').trigger('click')
      await flushPromises()

      expect(warning).toHaveBeenCalledWith('Not approved: cell-converters (already done)')
    })

    it('withdraws the band\'s go-aheads in one DELETE after a confirm', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = columnStatus()
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()

      await page.find('[data-test="band-withdraw"]').trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain('step-logs')
      const [withdraw] = requestsTo('/approve')
      expect(withdraw.method).toBe('DELETE')
      expect(withdraw.url).toBe('/api/plans/train/approve?node=step-logs&by=jeremy')
    })
  })

  describe('expedite (stoat#131)', () => {
    it('shows an expedited card as expedited, by whom, and takes it back with a DELETE', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, expeditable: true, expedited: { by: 'pat', at: '2026-10-16T11:00:00Z' } } : n)),
      })
      const page = await render()

      const docs = card(page, 'Title of docs')
      expect(docs.attributes('data-expedited')).toBe('true')
      const button = docs.find('.bm-node-expedite')
      expect(button.classes()).toContain('is-expedited')
      expect(button.attributes('title')).toContain('expedited by pat')

      await button.trigger('click')
      await flushPromises()

      const [request] = requestsTo('/expedite')
      expect(request).toEqual({ url: '/api/plans/train/nodes/docs/expedite?by=jeremy', method: 'DELETE', body: undefined })
    })

    it('expedites a card a person presses, and offers it on no card the server says cannot be', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, expeditable: true } : n)),
      })
      const page = await render()

      expect(card(page, 'Title of fix-codegen').find('.bm-node-expedite').exists()).toBe(false)
      expect(card(page, 'Title of publish-core').find('.bm-node-expedite').exists()).toBe(false)

      await card(page, 'Title of docs').find('.bm-node-expedite').trigger('click')
      await flushPromises()

      expect(requestsTo('/expedite')).toEqual([
        { url: '/api/plans/train/nodes/docs/expedite', method: 'POST', body: { by: 'jeremy' } },
      ])
    })
  })

  describe('heavy and exclusive on a card (stoat#236)', () => {
    it('marks a card heavy through its own endpoint, which keeps the go-ahead, and offers it on no card the runner never launches', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, expeditable: true } : n)),
      })
      const page = await render()

      expect(card(page, 'Title of publish-core').find('[data-testid="heavy-toggle"]').exists()).toBe(false)
      const heavy = card(page, 'Title of docs').get('[data-testid="heavy-toggle"]')
      expect(heavy.attributes('aria-pressed')).toBe('false')

      await heavy.trigger('click')
      await flushPromises()

      expect(requestsTo('/machine-use')).toEqual([
        { url: '/api/plans/train/nodes/docs/machine-use', method: 'POST', body: { heavy: true, by: 'jeremy' } },
      ])
    })

    it('shows an exclusive card as on, and takes it off with the same endpoint', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, expeditable: true, exclusive: true } : n)),
      })
      const page = await render()

      const exclusive = card(page, 'Title of docs').get('[data-testid="exclusive-toggle"]')
      expect(exclusive.attributes('aria-pressed')).toBe('true')
      expect(exclusive.classes()).toContain('is-on')

      await exclusive.trigger('click')
      await flushPromises()

      expect(requestsTo('/machine-use')).toEqual([
        { url: '/api/plans/train/nodes/docs/machine-use', method: 'POST', body: { exclusive: false, by: 'jeremy' } },
      ])
    })

    it('marks a step a person does with the person icon', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, forPerson: true } : n)),
      })
      const page = await render()

      expect(card(page, 'Title of docs').find('[data-testid="person-step"]').exists()).toBe(true)
      expect(card(page, 'Title of publish-core').find('[data-testid="person-step"]').exists()).toBe(false)
    })

    it('says a done card is still landing its PR (stoat#261), and keeps the done pill', async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'fix-codegen' ? { ...n, landing: { pr: 790 }, openPrs: [790] } : n)),
      })
      const page = await render()

      const landing = card(page, 'Title of fix-codegen')
      expect(landing.attributes('data-status')).toBe('done')
      expect(landing.get('[data-testid="node-landing"]').text()).toBe('· landing #790')
      expect(card(page, 'Title of docs').find('[data-testid="node-landing"]').exists()).toBe(false)
    })
  })

  describe('cloud agents (stoat#140)', () => {
    it('marks a card for a cloud agent, and offers it on no card the server says cannot be', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'docs' ? { ...n, cloudMarkable: true } : n)),
      })
      const page = await render()

      expect(card(page, 'Title of publish-core').find('[data-testid="cloud-toggle"]').exists()).toBe(false)

      await card(page, 'Title of docs').find('[data-testid="cloud-toggle"]').trigger('click')
      await flushPromises()

      expect(requestsTo('/cloud')).toEqual([{ url: '/api/plans/train/nodes/docs/cloud', method: 'POST', body: { by: 'jeremy' } }])
    })

    it("takes a person's mark back with a DELETE, and never sends one for the plan's own agent: cloud", async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) =>
          n.id === 'docs'
            ? { ...n, cloudMarkable: true, cloud: { by: 'pat', at: '2026-10-16T11:00:00Z', declared: false } }
            : n.id === 'fix-codegen'
              ? { ...n, cloudMarkable: true, cloud: { by: 'plan', at: null, declared: true } }
              : n),
      })
      const page = await render()

      const marked = card(page, 'Title of docs').find('[data-testid="cloud-toggle"]')
      expect(marked.classes()).toContain('is-cloud')
      expect(marked.attributes('title')).toContain('by pat')
      await marked.trigger('click')
      await card(page, 'Title of fix-codegen').find('[data-testid="cloud-toggle"]').trigger('click')
      await flushPromises()

      expect(requestsTo('/cloud')).toEqual([{ url: '/api/plans/train/nodes/docs/cloud?by=jeremy', method: 'DELETE', body: undefined }])
    })

    it("says a claim is held in the cloud and links the agent's session", async () => {
      status = trainStatus({
        nodes: trainStatus().nodes.map((n) =>
          n.id === 'docs' ? { ...n, claimedBy: 'stoat-runner', claimWhere: 'cloud', claimLink: 'https://claude.ai/code/session_1' } : n),
      })
      const page = await render()

      const claim = card(page, 'Title of docs').find('[data-testid="cloud-claim"]')
      expect(claim.text()).toContain('cloud')
      expect(claim.attributes('href')).toBe('https://claude.ai/code/session_1')
    })
  })

  describe('what the plan needs (stoat#206)', () => {
    const needs = {
      stalled: true,
      headline: 'Nothing is running. To continue:',
      actions: [
        { kind: 'merge', title: 'Merge', count: 1, items: [{ label: '#3301: Bump Marten', node: 'bump-marten', link: 'https://github.com/JasperFx/marten/pull/3301' }] },
        { kind: 'start-runner', title: 'Start a runner', count: 1, items: [{ label: 'JasperFx/marten (2 ready)', command: 'stoat run-plan train <a checkout> --watch --paused' }] },
      ],
    }

    /** Stands in for the browser's observer, whose report a test sends by hand. */
    function observeByHand() {
      let report: (entries: { isIntersecting: boolean; boundingClientRect: { bottom: number } }[]) => void = () => {}
      vi.stubGlobal('IntersectionObserver', class {
        constructor(callback: typeof report) { report = callback }
        observe() {}
        disconnect() {}
      })
      return (entry: { isIntersecting: boolean; bottom: number }) => report([{ isIntersecting: entry.isIntersecting, boundingClientRect: { bottom: entry.bottom } }])
    }

    it('says how many cards a need unblocks (stoat#233)', async () => {
      status = trainStatus({
        needs: { ...needs, actions: [{ kind: 'go-ahead', title: 'Give a go-ahead', count: 1, items: [{ label: 'Install the SDK', node: 'bump-marten', holds: 142 }] }] },
      })
      const page = await render()

      expect(page.get('.bm-plan-needs [data-test="need-holds"]').text()).toBe('unblocks 142')
    })

    it('says what a dependent’s merge should follow, on the panel, the card and the table row (stoat#267)', async () => {
      const words = 'after #790 (fix-codegen): this depends on it'
      const withOrder = (view?: string) => {
        status = trainStatus({
          needs: { ...needs, actions: [{ kind: 'merge', title: 'Merge', count: 1, items: [{ label: '#3301: Bump Marten', node: 'bump-marten', after: words }] }] },
          nodes: trainStatus().nodes.map((n) => (n.id === 'bump-marten'
            ? { ...n, needs: ['merge'], stance: 'you', mergeOrder: { rank: 0, after: [{ node: 'fix-codegen', pr: 790, url: 'https://github.com/o/r/pull/790' }], words } }
            : n)),
        })
        return render(view ? { view } : undefined)
      }

      const board = await withOrder()
      expect(board.get('.bm-plan-needs [data-test="need-after"]').text()).toBe(words)
      expect(card(board, 'Title of bump-marten').get('.bm-node-detail').text()).toContain(words)
      expect(card(board, 'Title of docs').get('.bm-node-detail').text()).not.toContain('after #')

      const table = await withOrder('table')
      expect(table.get('tr[data-node-id="bump-marten"] [data-test="row-merge-after"]').text()).toBe(words)
    })

    it('jumps to the card an item names and rings it, leaving the card itself to zoom', async () => {
      status = trainStatus({ needs })
      const page = await render()

      await page.get('.bm-plan-needs [data-test="need-jump"]').trigger('click')
      await flushPromises()

      expect(card(page, 'Title of bump-marten').attributes('data-focus')).toBe('true')
      expect(router.currentRoute.value.name).toBe('plan')
      expect(page.get('[data-test="need-pr"]').attributes('href')).toBe('https://github.com/JasperFx/marten/pull/3301')
    })

    it('goes back to the graph for a jump from another view', async () => {
      status = trainStatus({ needs })
      const page = await render({ view: 'yaml' })

      await page.get('[data-test="need-jump"]').trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query.view).toBeUndefined()
      expect(card(page, 'Title of bump-marten').attributes('data-focus')).toBe('true')
    })

    it('takes over with a one-line bar only once the panel has scrolled off the top', async () => {
      const scroll = observeByHand()
      status = trainStatus({ needs })
      const page = await render()
      expect(page.find('[data-test="plan-needs-bar"]').exists()).toBe(false)

      scroll({ isIntersecting: false, bottom: -4 })
      await flushPromises()
      const bar = page.get('[data-test="plan-needs-bar"]')
      expect(bar.text()).toContain('Nothing is running. To continue:')
      expect(page.findAll('[data-test="needs-bar-action"]').map((x) => x.text())).toEqual(['Merge 1', 'Start a runner 1'])
      // The panel stays where it is in the page.
      expect(page.find('.bm-plan-needs').exists()).toBe(true)

      scroll({ isIntersecting: true, bottom: 40 })
      await flushPromises()
      expect(page.find('[data-test="plan-needs-bar"]').exists()).toBe(false)
    })

    it('never shows the bar for a panel still below the window', async () => {
      const scroll = observeByHand()
      status = trainStatus({ needs })
      const page = await render()

      scroll({ isIntersecting: false, bottom: 2400 })
      await flushPromises()

      expect(page.find('[data-test="plan-needs-bar"]').exists()).toBe(false)
    })

    it('jumps from an item the bar opened, and an item with no node keeps its command', async () => {
      const scroll = observeByHand()
      status = trainStatus({ needs })
      const page = await render()
      scroll({ isIntersecting: false, bottom: -4 })
      await flushPromises()
      const bar = page.get('[data-test="plan-needs-bar"]')

      expect(bar.findAll('[data-test="need-copy"]')).toHaveLength(1)
      expect(bar.text()).toContain('stoat run-plan train')

      await bar.get('[data-test="need-jump"]').trigger('click')
      await flushPromises()
      expect(card(page, 'Title of bump-marten').attributes('data-focus')).toBe('true')
    })

    it('shows no bar on a plan that needs nothing', async () => {
      const scroll = observeByHand()
      const page = await render()

      scroll({ isIntersecting: false, bottom: -4 })
      await flushPromises()

      expect(page.find('[data-test="plan-needs-bar"]').exists()).toBe(false)
    })
  })

  describe('the views of a plan (stoat#208)', () => {
    function views(page: Awaited<ReturnType<typeof render>>) {
      return page.findAll('.bm-plan-view')
    }

    it('offers one switcher, on the graph unless the URL says otherwise', async () => {
      const page = await render()

      expect(views(page).map((v) => v.text())).toEqual(['Graph', 'Table', 'Activity', 'YAML'])
      expect(page.find('.bm-plan-view.is-current').text()).toBe('Graph')
      expect(page.find('.bm-plan-graph').attributes('style') ?? '').not.toContain('display: none')
    })

    it('gives the activity its own view, asked for only while it is open', async () => {
      const page = await render()
      expect(page.find('.bm-activity').exists()).toBe(false)
      expect(requestsTo('/timeline')).toHaveLength(0)

      await views(page).find((v) => v.text() === 'Activity')!.trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query.view).toBe('activity')
      expect(page.findAll('.bm-activity-row')).toHaveLength(4)
      expect(page.find('.bm-plan-graph').attributes('style')).toContain('display: none')
    })

    it('says so when a plan has no activity yet', async () => {
      timeline = []
      const page = await render({ view: 'activity' })

      expect(page.find('.bm-activity-empty').text()).toContain('Nothing has happened')
    })

    it('takes ?view= off the URL going back to the graph, and keeps the rest of the query', async () => {
      const page = await render({ view: 'yaml', other: 'kept' })

      await views(page).find((v) => v.text() === 'Graph')!.trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query).toEqual({ other: 'kept' })
    })

    it('stays on the open view through a card zoom, opened from a deep link and closed again', async () => {
      const page = await render({ view: 'activity' }, 'docs')
      expect(page.find('.bm-plan-view.is-current').text()).toBe('Activity')

      page.findComponent({ name: 'NodeDetailDialog' }).vm.$emit('close')
      await flushPromises()

      expect(router.currentRoute.value.name).toBe('plan')
      expect(router.currentRoute.value.query.view).toBe('activity')
    })
  })

  describe('the YAML view', () => {
    it('fetches no document while the graph is showing', async () => {
      await render()
      expect(requestsTo('/export')).toHaveLength(0)
    })

    it('opens straight onto the document from ?view=yaml and renders the export', async () => {
      const page = await render({ view: 'yaml' })

      // Once on opening, and again as the status lands: the document follows the plan.
      expect(requestsTo('/export').length).toBeGreaterThan(0)
      expect(requestsTo('/export').every((r) => r.url === '/api/plans/train/export')).toBe(true)
      expect(page.find('.bm-yaml-body').text()).toContain('slug: train')
      expect(page.find('.bm-yaml').text()).toContain('Download train.yaml')
    })

    it('puts the view in the URL when YAML is chosen, and fetches the document then', async () => {
      const page = await render()

      await page.findAll('.bm-plan-view').find((t) => t.text() === 'YAML')!.trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.query.view).toBe('yaml')
      expect(requestsTo('/export')).toHaveLength(1)
    })
  })

  describe('a plan with errors', () => {
    it('lists the document’s errors instead of a graph', async () => {
      statusCode = 409
      statusErrors = ["Node 'ship' depends on unknown node 'buidl'.", 'Duplicate node id: docs']
      const page = await render()

      expect(page.text()).toContain('This plan document has errors')
      expect(page.findAll('.bm-plan-errors li').map((li) => li.text())).toEqual(statusErrors)
      expect(page.find('.bm-plan-tabs').exists()).toBe(false)
      expect(page.find('.bm-node').exists()).toBe(false)
    })

    it('falls back to the slug as its heading while no status has arrived', async () => {
      statusCode = 500
      const page = await render()
      expect(page.find('h2').text()).toBe('train')
      expect(page.find('.bm-node').exists()).toBe(false)
    })

    // Fixed with this test: the summary's `errors: []` for a VALID plan is truthy, so a status fetch
    // that failed, or was still in flight, showed "has errors" with none listed.
    it('does not call a valid plan broken because its status could not be fetched', async () => {
      statusCode = 500
      const page = await render()
      expect(page.text()).not.toContain('This plan document has errors')
    })
  })

  describe('a gate decided by an asserted result (stoat#98)', () => {
    function gateWith(overrides: Partial<NodeStatus>) {
      return trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'gate' ? { ...n, status: 'waiting', ...overrides } : n)),
      })
    }

    it('names what decided the gate, and never draws an agent\'s word like an observation', async () => {
      status = gateWith({ status: 'done', evidence: 'exec' })
      let page = await render()
      const exec = card(page, 'Title of gate').find('.bm-node-evidence')
      expect(exec.text()).toBe('gate exec')
      expect(exec.classes()).not.toContain('is-asserted')

      status = gateWith({ status: 'done', evidence: 'asserted', assertionsAllowed: { by: 'jeremy', at: '2026-10-14T10:00:00Z' } })
      page = await render()
      const asserted = card(page, 'Title of gate').find('.bm-node-evidence')
      expect(asserted.text()).toBe('asserted')
      expect(asserted.classes()).toContain('is-asserted')
      expect(asserted.attributes('title')).toContain('Not observed')
    })

    it('allows asserted results only after a confirm, with a POST that says who', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = gateWith({})
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()
      requests = []

      const button = card(page, 'Title of gate').find('.bm-node-approve')
      expect(button.text()).toBe('allow asserted')
      await button.trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain('show it as asserted, never as observed')
      const [allow] = requestsTo('/allow-asserted')
      expect(allow).toEqual({ url: '/api/plans/train/nodes/gate/allow-asserted?by=jeremy', method: 'POST', body: undefined })
      expect(requestsTo('/api/plans/train/status')).toHaveLength(1)
    })

    it('offers nothing to allow on a gate observation already proved', async () => {
      status = gateWith({ status: 'done', evidence: 'exec' })
      const page = await render()

      expect(card(page, 'Title of gate').findAll('.bm-node-approve').map((b) => b.text())).toEqual(['⟲ re-verify'])
    })

    it('re-verifies a done gate only after a confirm, with a POST that says who (stoat#124)', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = gateWith({ status: 'done', evidence: 'exec' })
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()
      requests = []

      await card(page, 'Title of gate').find('.bm-node-reverify').trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain('its last pass stops counting')
      const [asked] = requestsTo('/reverify')
      expect(asked).toEqual({ url: '/api/plans/train/nodes/gate/reverify?by=jeremy', method: 'POST', body: undefined })
    })

    it('offers no re-verify on a gate that is not done', async () => {
      status = gateWith({ status: 'stale', evidence: 'exec', detail: 'stale — verified at abc1234, the branch is now at def5678' })
      const page = await render()

      expect(card(page, 'Title of gate').find('.bm-node-reverify').exists()).toBe(false)
      expect(card(page, 'Title of gate').attributes('data-status')).toBe('stale')
    })

    it('allows nothing when the confirm is dismissed', async () => {
      status = gateWith({})
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render()

      await card(page, 'Title of gate').find('.bm-node-approve').trigger('click')
      await flushPromises()

      expect(requestsTo('/allow-asserted')).toHaveLength(0)
    })

    it('shows who allowed it, and withdraws it with a DELETE', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      status = gateWith({ assertionsAllowed: { by: 'pat', at: '2026-10-14T10:00:00Z' } })
      const page = await render()

      const button = card(page, 'Title of gate').find('.bm-node-approve')
      expect(button.text()).toBe('✓ asserted ok')
      expect(button.attributes('title')).toContain('allowed by pat')
      await button.trigger('click')
      await flushPromises()

      const [withdraw] = requestsTo('/allow-asserted')
      expect(withdraw.method).toBe('DELETE')
      expect(withdraw.url).toBe('/api/plans/train/nodes/gate/allow-asserted?by=jeremy')
    })
  })

  describe('a gate\'s declared steps and live progress (stoat#99)', () => {
    function gateWith(overrides: Partial<NodeStatus>) {
      return trainStatus({
        nodes: trainStatus().nodes.map((n) => (n.id === 'gate' ? { ...n, ...overrides } : n)),
      })
    }

    it('shows each declared step as a chip coloured by where it stands, with its command as the tooltip', async () => {
      status = gateWith({
        status: 'waiting',
        runId: null,
        steps: [
          { id: 'core', title: 'CoreTests', run: 'dotnet test --project src/CoreTests', state: 'passed', exitCode: 0, at: '2026-10-14T10:00:00Z' },
          { id: 'postgres', title: null, run: null, state: 'failed', exitCode: 2, at: '2026-10-14T10:05:00Z' },
          { id: 'docs', title: null, run: null, state: 'pending', exitCode: null, at: null },
        ],
      })
      const page = await render()

      const chips = card(page, 'Title of gate').findAll('.bm-node-step')
      expect(chips.map((c) => c.text())).toEqual(['core', 'postgres', 'docs'])
      expect(chips.map((c) => c.classes().find((x) => x.startsWith('is-')))).toEqual(['is-passed', 'is-failed', 'is-pending'])
      expect(chips[0].attributes('title')).toContain('dotnet test --project src/CoreTests')
      expect(chips[1].attributes('title')).toContain('(exit 2)')
    })

    it('shows a running gate\'s count from the server snapshot when the run store has not seen the run', async () => {
      status = gateWith({ status: 'running', runId: 'run-77', progress: { runId: 'run-77', done: 37, total: 120, inFlight: 4, stalled: 2, longest: null } })
      const page = await render()

      const progress = card(page, 'Title of gate').find('.bm-node-progress')
      expect(progress.text()).toBe('37 / 120 · 2 stalled')
      expect(progress.classes()).toContain('is-stalled')
    })

    it('prefers the run store\'s live run, which SignalR keeps newer than the fetched status', async () => {
      status = gateWith({ status: 'running', runId: 'run-77', progress: { runId: 'run-77', done: 1, total: 120, inFlight: 0, stalled: 0, longest: null } })
      const page = await render()
      useRunsStore().handleRunStarted({
        runId: 'run-77', suite: 'Marten.Specs', repository: '/repo', branch: 'main', mode: 'supervised',
        startedAt: '2026-10-14T09:00:00Z', totalScenarios: 90,
      })
      await flushPromises()

      expect(card(page, 'Title of gate').find('.bm-node-progress').text()).toBe('0 / 90')
    })

    it('shows no gate row for a gate with no steps and no running run', async () => {
      status = gateWith({ status: 'waiting', runId: null, steps: null, progress: null })
      const page = await render()

      expect(card(page, 'Title of gate').find('.bm-node-gate').exists()).toBe(false)
    })
  })

  describe('runners on their bands (stoat#235)', () => {
    afterEach(() => {
      planRunners = []
    })

    const live = (runnerId: string, state: string) =>
      ({ runnerId, host: 'box', projectDir: `/code/${runnerId}`, state, registeredAt: '2026-10-14T12:00:00Z', connected: true })
    const row = (repository: string, state: string, overrides = {}) =>
      ({ repository, state, detail: 'why', ready: 0, awaitingGoAhead: 0, working: [], runner: null, ...overrides })
    const repositories = () => [
      row('JasperFx/marten', 'paused', { runner: live('marten-1', 'paused') }),
      row('JasperFx/polecat', 'paused', { runner: live('polecat-1', 'paused'), duplicates: ['polecat-1', 'polecat-2'] }),
    ]
    const polled = (runnerId: string, repository: string, overrides = {}) => ({
      runnerId, plan: 'train', projectDir: `/code/${runnerId}`, repository, host: 'box', pid: 4242,
      state: 'paused', connected: true, registeredAt: '2026-10-14T12:00:00Z', lastSeenAt: '2026-10-14T12:01:00Z',
      running: [], commands: [], detail: null, callouts: [],
      ...overrides,
    })
    const banded = () => trainStatus({
      runners: repositories(),
      nodes: [
        node('marten-take', { repository: 'JasperFx/marten' }),
        node('polecat-take', { repository: 'JasperFx/polecat' }),
      ],
      ready: [],
      borrowed: [],
    } as Partial<PlanStatus>)

    it('heads each band with its runner, and names a duplicate runner there', async () => {
      status = banded()
      const page = await render()

      const heads = page.findAll('[data-test="band-head"]')
      expect(heads.map((h) => h.get('[data-test="band-state"]').text())).toEqual(['paused', 'paused'])
      expect(heads[1]!.get('[data-test="runner-duplicate"]').text()).toContain('polecat-1, polecat-2')
      expect(page.find('[data-test="runners-toggle"]').exists()).toBe(false)
    })

    it('starts one band\'s runner from its header, and every paused runner from the plan bar', async () => {
      status = banded()
      planRunners = [polled('marten-1', 'JasperFx/marten'), polled('polecat-1', 'JasperFx/polecat')]
      const page = await render()

      await page.findAll('[data-test="band-head"]')[0]!.get('[data-test="row-start"]').trigger('click')
      await flushPromises()
      expect(requestsTo('/api/plans/runners/').map((r) => r.url)).toEqual(['/api/plans/runners/marten-1/commands'])

      requests.length = 0
      await page.get('[data-test="start-all"]').trigger('click')
      await flushPromises()
      expect(requestsTo('/api/plans/runners/').map((r) => r.url).sort()).toEqual(['/api/plans/runners/marten-1/commands', '/api/plans/runners/polecat-1/commands'])
    })

    it('never bands a callout away: a runner with one stands open above the board', async () => {
      status = banded()
      planRunners = [polled('marten-1', 'JasperFx/marten', {
        callouts: [{ kind: 'give-up', node: 'marten-take', detail: 'gave up after 3 attempts', at: '2026-10-14T12:00:00Z' }],
      })]
      const page = await render()

      expect(page.get('.bm-runner-callouts').text()).toContain('gave up after 3 attempts')
      expect(page.findAll('[data-test="band-head"]')[0]!.get('[data-test="band-callouts"]').text()).toBe('⚠ 1')
    })

    /** Marten's card needs you; Polecat's only waits. */
    const lensed = () => trainStatus({
      runners: repositories(),
      needs: { stalled: true, headline: 'Nothing is running. To continue:', actions: [] },
      nodes: [
        node('marten-take', { repository: 'JasperFx/marten', stance: 'you', stanceWhy: 'your go-ahead' }),
        node('polecat-take', { repository: 'JasperFx/polecat', stance: 'waiting', stanceWhy: 'waiting on its dependencies' }),
      ],
      ready: [],
      borrowed: [],
    } as Partial<PlanStatus>)

    it('folds a band with nothing in the lens to its header, and opens it on a click (stoat#238)', async () => {
      status = lensed()
      const page = await render({ lens: 'you' })

      const polecat = page.findAll('.bm-band')[1]!
      expect(polecat.attributes('data-folded')).toBe('true')
      expect(polecat.get('[data-test="band-folded"]').text()).toBe('1 card, none in this lens')
      expect(page.find('[data-node-id="polecat-take"]').exists()).toBe(false)
      expect(page.find('[data-node-id="marten-take"]').exists()).toBe(true)

      await polecat.get('[data-test="band-open"]').trigger('click')
      expect(page.get('[data-node-id="polecat-take"]').attributes('data-lens')).toBe('muted')
      expect(page.findAll('.bm-band')[1]!.find('[data-test="band-fold"]').exists()).toBe(true)
    })

    it('never folds a band under All, or one whose runner is calling out (stoat#238)', async () => {
      status = lensed()
      planRunners = [polled('polecat-1', 'JasperFx/polecat', {
        callouts: [{ kind: 'drift', node: 'polecat-take', detail: 'main conflicts with the branch', at: '2026-10-14T12:00:00Z' }],
      })]
      const lensedPage = await render({ lens: 'you' })
      expect(lensedPage.findAll('.bm-band')[1]!.attributes('data-folded')).toBeUndefined()
      expect(lensedPage.find('[data-node-id="polecat-take"]').exists()).toBe(true)

      planRunners = []
      const allPage = await render()
      await allPage.get('[data-test="lens-all"]').trigger('click')
      await flushPromises()
      expect(allPage.findAll('.bm-band').every((b) => b.attributes('data-folded') === undefined)).toBe(true)
    })

    it('lays each band out on only its own columns (stoat#238)', async () => {
      status = trainStatus({
        runners: repositories(),
        nodes: [
          node('marten-take', { repository: 'JasperFx/marten' }),
          node('polecat-take', { repository: 'JasperFx/polecat', dependsOn: ['marten-take'] }),
        ],
        ready: [],
        borrowed: [],
      } as Partial<PlanStatus>)
      const page = await render()

      // The plan puts polecat-take in its second column; alone in its band, it starts the band at the left edge.
      expect(page.get('[data-node-id="polecat-take"]').attributes('style')).toContain('left: 0px')
      expect(page.get('[data-node-id="marten-take"]').attributes('style')).toContain('left: 0px')
    })

    it('says CI in one toggle that switches it (stoat#238)', async () => {
      status = trainStatus({
        runners: [
          row('JasperFx/marten', 'paused', { runner: live('marten-1', 'paused') }),
          row('JasperFx/polecat', 'paused', { runner: live('polecat-1', 'paused'), ciOff: { sentence: 'CI is off for the train.' } }),
        ],
        nodes: [node('marten-take', { repository: 'JasperFx/marten' }), node('polecat-take', { repository: 'JasperFx/polecat' })],
        ready: [],
        borrowed: [],
      } as Partial<PlanStatus>)
      const page = await render()

      const [marten, polecat] = page.findAll('[data-test="band-head"]')
      expect(marten!.findAll('[data-test="row-ci"]').map((b) => [b.text(), b.attributes('aria-pressed')])).toEqual([['● CI on', 'true']])
      expect(polecat!.findAll('[data-test="row-ci"]').map((b) => [b.text(), b.attributes('aria-pressed')])).toEqual([['◯ CI off', 'false']])
    })
  })

  describe('the plan\'s resident runner (stoat#102)', () => {
    afterEach(() => {
      planRunners = []
    })

    function liveRunner(overrides = {}) {
      return {
        runnerId: 'train-1', plan: 'train', projectDir: '/code/marten', repository: 'JasperFx/marten', host: 'box', pid: 4242,
        state: 'running', connected: true, registeredAt: '2026-10-14T12:00:00Z', lastSeenAt: '2026-10-14T12:01:00Z',
        running: ['bump-marten'], callouts: [], detail: null, commands: [],
        ...overrides,
      }
    }

    it('says how to start a runner when the plan has none', async () => {
      const page = await render()
      expect(page.find('.bm-runner').text()).toContain('no runner')
    })

    it('starts a paused runner with a POST that says who', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      planRunners = [liveRunner({ state: 'paused', running: [] })]
      const page = await render()
      requests = []

      await page.find('.bm-runner-button').trigger('click')
      await flushPromises()

      const [start] = requestsTo('/api/plans/runners/train-1/commands')
      expect(start).toEqual({ url: '/api/plans/runners/train-1/commands', method: 'POST', body: { kind: 'start', node: null, by: 'jeremy' } })
    })

    it('restarts a node the runner is working, after a confirm that says its agent is stopped', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      planRunners = [liveRunner()]
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render()
      requests = []

      expect(card(page, 'Title of docs').find('.bm-node-restart').exists()).toBe(false)
      await card(page, 'Title of bump-marten').find('.bm-node-restart').trigger('click')
      await flushPromises()

      expect(confirm.mock.calls[0][0]).toContain("The agent working 'bump-marten' is stopped")
      const [restart] = requestsTo('/api/plans/runners/train-1/commands')
      expect(restart.body).toEqual({ kind: 'restart-node', node: 'bump-marten', by: 'jeremy' })
    })

    it('offers the resume on the card of a node whose agent the runner ran, and nowhere else (stoat#113)', async () => {
      planRunners = [liveRunner({
        callouts: [{ kind: 'give-up', node: 'bump-marten', detail: 'given up after 1 attempt(s)', at: 'x', resume: { session: 's-1', worktree: '/code/x-core-mode', command: 'cd /code/x-core-mode && claude --resume s-1' } }],
      })]
      const page = await render()

      const resume = card(page, 'Title of bump-marten').find('.bm-resume.is-compact')
      expect(resume.text()).toBe('↩')
      // Beside it, restart is an icon too: the row is a fixed width and a failed gate fills it.
      expect(card(page, 'Title of bump-marten').find('.bm-node-restart').text()).toBe('↻')
      expect(resume.attributes('title')).toContain('cd /code/x-core-mode && claude --resume s-1')
      expect(card(page, 'Title of docs').find('.bm-resume').exists()).toBe(false)
    })

    it('dismisses a question from the panel with a POST naming the node and who (stoat#115)', async () => {
      localStorage.setItem('stoat.by', 'jeremy')
      planRunners = [liveRunner({
        callouts: [{ kind: 'question', node: 'bump-marten', detail: 'Question for a person: which version?', at: 'x', resume: null, asked: true }],
      })]
      const page = await render()
      requests = []

      await page.find('.bm-runner-dismiss').trigger('click')
      await flushPromises()

      const [dismiss] = requestsTo('/api/plans/runners/train-1/commands')
      expect(dismiss.body).toEqual({ kind: 'dismiss-question', node: 'bump-marten', by: 'jeremy' })
    })

    it('restarts nothing when the confirm is dismissed', async () => {
      planRunners = [liveRunner()]
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render()
      requests = []

      await card(page, 'Title of bump-marten').find('.bm-node-restart').trigger('click')
      await flushPromises()

      expect(requestsTo('/api/plans/runners/train-1/commands')).toHaveLength(0)
    })
  })

  /** stoat#157: a gate card with steps — the in-progress widget while one runs, the compact tally otherwise. */
  describe('a gate’s steps on the card', () => {
    const RUNNING = '9a1f1a1e-0000-0000-0000-000000000002'

    function stepsGate(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
      return node(id, {
        kind: 'test-run-gate', status: 'running', dependsOn: ['fix-codegen'], detail: 'step postgres running in Bobcat runs — 1 of 3 steps passed',
        steps: [
          { id: 'core', title: 'CoreTests', run: null, state: 'passed', exitCode: 0, at: null, evidence: 'run' },
          { id: 'postgres', title: null, run: null, state: 'running', exitCode: null, at: null, evidence: 'run', runId: RUNNING, progress: { runId: RUNNING, done: 5, total: 120, inFlight: 1, stalled: 0, longest: null } },
          { id: 'docs', title: null, run: null, state: 'pending', exitCode: null, at: null },
        ],
        ...overrides,
      })
    }

    it('stands the in-progress widget where the pill was while a step runs, and follows the running step’s run', async () => {
      status = trainStatus({ nodes: [...trainStatus().nodes, stepsGate('steps')] })
      const runs = useRunsStore()
      runs.handleRunStarted({ runId: RUNNING, suite: 'PostgresqlTests', repository: '/repo', branch: 'main', mode: 'supervised', startedAt: '2026-10-13T12:00:00Z', totalScenarios: 275 })
      runs.handleRunProgress({
        runId: RUNNING, elapsedMs: 252_000, completed: 143, total: 275, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
        longestRunningMs: null, peakWorkerRssBytes: null, at: '2026-10-13T12:04:12Z', passed: 140, failed: 3, retried: 2, workersBusy: 4,
      })
      const page = await render()

      const live = card(page, 'Title of steps')
      expect(live.find('[data-testid="gate-live"]').text()).toBe('1 of 3 steps')
      expect(live.find('[data-testid="gate-live"] .bm-spinner').exists()).toBe(true)
      expect(live.find('.bm-node-status').exists()).toBe(false)
      expect(live.find('[data-testid="gate-tally"]').exists()).toBe(false)
      // The gate row's bar is the running step's run, live from the store.
      expect(live.find('.bm-node-progress').text()).toBe('143 / 275')
      expect(live.findAll('.bm-node-step').map((s) => s.text())).toEqual(['core', 'postgres', 'docs'])

      // A heartbeat moves it with no reload.
      runs.handleRunProgress({
        runId: RUNNING, elapsedMs: 300_000, completed: 200, total: 275, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
        longestRunningMs: null, peakWorkerRssBytes: null, at: '2026-10-13T12:05:00Z', passed: 196, failed: 4, retried: 2, workersBusy: 4,
      })
      await flushPromises()
      expect(card(page, 'Title of steps').find('.bm-node-progress').text()).toBe('200 / 275')
    })

    it('counts the failures in the widget, and falls back to the server’s snapshot for a run the store has not seen', async () => {
      status = trainStatus({
        nodes: [...trainStatus().nodes, stepsGate('steps', {
          steps: [
            { id: 'core', title: null, run: null, state: 'failed', exitCode: 1, at: null, evidence: 'exec', reason: 'exited 1 after 7s' },
            { id: 'postgres', title: null, run: null, state: 'running', exitCode: null, at: null, evidence: 'run', runId: RUNNING, progress: { runId: RUNNING, done: 5, total: 120, inFlight: 1, stalled: 0, longest: null } },
            { id: 'docs', title: null, run: null, state: 'pending', exitCode: null, at: null },
          ],
        })],
      })
      const page = await render()

      const live = card(page, 'Title of steps')
      expect(live.find('[data-testid="gate-live"]').text()).toBe('1 of 3 steps, 1 failed')
      expect(live.find('.bm-node-progress').text()).toBe('5 / 120')
    })

    it('shows the pill and the compact tally once nothing runs', async () => {
      status = trainStatus({
        nodes: [...trainStatus().nodes,
          stepsGate('mixed', {
            status: 'failed', ready: true, detail: 'step core exited 1 after 7s (stoat gate exec)',
            steps: [
              { id: 'core', title: null, run: null, state: 'failed', exitCode: 1, at: null, evidence: 'exec' },
              { id: 'postgres', title: null, run: null, state: 'passed', exitCode: 0, at: null, evidence: 'run' },
              { id: 'docs', title: null, run: null, state: 'pending', exitCode: null, at: null },
            ],
          }),
          stepsGate('green', { status: 'done', detail: 'all 2 steps passed in Bobcat runs', steps: [
            { id: 'core', title: null, run: null, state: 'passed', exitCode: 0, at: null, evidence: 'run' },
            { id: 'docs', title: null, run: null, state: 'passed', exitCode: 0, at: null, evidence: 'exec' },
          ] }),
        ],
        ready: ['mixed'],
      })
      const page = await render()

      const mixed = card(page, 'Title of mixed')
      expect(mixed.find('[data-testid="gate-live"]').exists()).toBe(false)
      expect(mixed.find('.bm-node-status').text()).toBe('failed')
      expect(mixed.find('[data-testid="gate-tally"]').text()).toBe('1✓ 1✗ 1○')
      expect(mixed.find('[data-testid="gate-tally"]').attributes('title')).toBe('1 passed, 1 failed, 1 pending')
      expect(mixed.find('.bm-node-progress').exists()).toBe(false)

      const green = card(page, 'Title of green')
      expect(green.find('.bm-node-status').text()).toBe('done')
      expect(green.find('[data-testid="gate-tally"]').text()).toBe('2✓')

      // A gate with no steps has no tally: its pill and its own bar say everything (stoat#99).
      expect(card(page, 'Title of gate').find('[data-testid="gate-tally"]').exists()).toBe(false)
      expect(card(page, 'Title of gate').find('.bm-node-status').text()).toBe('running')
    })
  })

  describe('cards read at a glance (stoat#237)', () => {
    it('gives a title too long for one line its second line, and the card the height for it', async () => {
      status = trainStatus({
        nodes: [
          node('short', { title: 'Pack target' }),
          node('long', { title: 'Install .NET 11 RC2 SDK; global.json pins; verify xunit.v3 4 / MTP 2.5 / TUnit run on net11' }),
        ],
        ready: [],
        borrowed: [],
      })
      const page = await render()

      const height = (title: string) => Number.parseInt(card(page, title).attributes('style')!.match(/height: (\d+)px/)![1]!, 10)
      // Two roots, so a row each: the long title's row is one 17px line taller.
      expect(height('Install .NET 11 RC2 SDK; global.json pins; verify xunit.v3 4 / MTP 2.5 / TUnit run on net11')).toBe(height('Pack target') + 17)
    })

    it('names the repository of each thing the plan needs', async () => {
      status = trainStatus({
        needs: {
          stalled: true,
          headline: 'Nothing is running. To continue:',
          actions: [{
            kind: 'go-ahead', title: 'Give a go-ahead', count: 2, items: [
              { label: 'Pack --version/--feed', node: 'docs', repository: 'JasperFx/weasel' },
              { label: 'Install the SDK', node: 'fix-codegen', repository: null },
            ],
          }],
        },
      })
      const page = await render()

      expect(page.findAll('[data-test="need-repo"]').map((x) => x.text())).toEqual(['weasel'])
      expect(page.get('[data-test="need-repo"]').attributes('title')).toBe('JasperFx/weasel')
    })

    it('shows the board\'s outline while the plan loads, never an empty page', async () => {
      statusCode = 200
      let release: (() => void) | null = null
      const gate = new Promise<void>((resolve) => (release = resolve))
      const original = globalThis.fetch
      vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
        if (url === '/api/plans/train/status') await gate
        return original(url, init)
      })

      const page = await render()
      expect(page.find('[data-test="plan-skeleton"]').exists()).toBe(true)

      release!()
      await flushPromises()
      expect(page.find('[data-test="plan-skeleton"]').exists()).toBe(false)
      expect(page.find('.bm-node').exists()).toBe(true)
    })
  })

  describe('the lens (stoat#234)', () => {
    /** A stalled train: docs needs a go-ahead, bump-marten broke, and the gate waits on bump-marten. */
    function stalledStatus(overrides: Partial<PlanStatus> = {}): PlanStatus {
      return trainStatus({
        needs: { stalled: true, headline: 'Nothing is running. To continue:', actions: [] },
        nodes: trainStatus().nodes.map((n) => {
          if (n.id === 'docs') return { ...n, claimedBy: null, claimHealth: null, stance: 'you', stanceWhy: 'your go-ahead' }
          if (n.id === 'bump-marten') return { ...n, stance: 'broken', stanceWhy: 'its agent stalled' }
          if (n.id === 'gate') {
            return {
              ...n, status: 'waiting', stance: 'waiting', stanceWhy: 'waiting on its dependencies',
              blockedBy: [{ id: 'bump-marten', plan: 'train', stance: 'broken', why: 'its agent stalled', holds: 1 }], blockedByTotal: 1,
            }
          }
          return { ...n, stance: null }
        }),
        ...overrides,
      })
    }

    it('a stalled plan opens showing what needs you, and lands on the first such card (stoat#238)', async () => {
      status = stalledStatus()
      const page = await render()
      await flushPromises()

      expect(card(page, 'Title of docs').attributes('data-focus')).toBe('true')
      expect(page.get('[data-test="lens-step"]').text()).toContain('1 of 1')
    })

    it('a stalled plan opens showing what needs you, and mutes the rest', async () => {
      status = stalledStatus()
      const page = await render()
      await flushPromises()

      expect(router.currentRoute.value.query.lens).toBe('you')
      expect(card(page, 'Title of docs').attributes('data-lens')).toBe('on')
      expect(card(page, 'Title of docs').find('[data-test="node-stance"]').text()).toBe('✋')
      expect(card(page, 'Title of bump-marten').attributes('data-lens')).toBe('muted')
      expect(page.get('[data-test="lens-you"]').text()).toBe('✋ You 1')
      expect(page.get('[data-test="lens-stuck"]').text()).toBe('⨯ Stuck 1')
    })

    it('opens on All when the person turned that off, and the toggle turns it back on for the next visit', async () => {
      localStorage.setItem('stoat.planLens.stalledDefault', 'off')
      status = stalledStatus()
      const page = await render()
      await flushPromises()

      expect(router.currentRoute.value.query.lens).toBeUndefined()
      expect(card(page, 'Title of docs').attributes('data-lens')).toBeUndefined()

      await page.get('[data-test="lens-stalled-default"]').trigger('click')
      expect(localStorage.getItem('stoat.planLens.stalledDefault')).toBe('on')
      // This visit stays where the person is; the default is for opening a plan.
      expect(router.currentRoute.value.query.lens).toBeUndefined()
    })

    it('never puts a person back in the ✋ lens after they picked All', async () => {
      status = stalledStatus()
      const page = await render()
      await flushPromises()

      await page.get('[data-test="lens-all"]').trigger('click')
      await flushPromises()
      status = stalledStatus()
      await usePlansStore().fetchStatus('train')
      await flushPromises()

      expect(router.currentRoute.value.query.lens).toBeUndefined()
    })

    it('a plan that is moving opens on All', async () => {
      status = stalledStatus({ needs: { stalled: false, headline: 'Working.', actions: [] } })
      await render()
      await flushPromises()

      expect(router.currentRoute.value.query.lens).toBeUndefined()
    })

    it('traces a muted waiting card to what it is ultimately waiting on, instead of zooming', async () => {
      status = stalledStatus()
      const page = await render({ lens: 'you' })

      await card(page, 'Title of gate').find('.bm-node-title').trigger('click')
      await flushPromises()

      expect(router.currentRoute.value.name).toBe('plan')
      expect(card(page, 'Title of gate').attributes('data-lens')).toBe('on')
      expect(card(page, 'Title of bump-marten').attributes('data-lens')).toBe('on')
      expect(card(page, 'Title of fix-codegen').attributes('data-lens')).toBe('muted')
      expect(page.find('path.bm-edge[data-lens="lit"]').exists()).toBe(true)
      expect(page.get('[data-test="lens-trace"]').text()).toContain('tracing gate')
    })

    it('steps through the highlighted cards', async () => {
      status = stalledStatus()
      const page = await render({ lens: 'stuck' })

      await page.get('[data-test="lens-step"]').findAll('button')[1]!.trigger('click')
      await flushPromises()

      expect(page.get('[data-test="lens-step"]').text()).toContain('1 of 1')
      expect(card(page, 'Title of bump-marten').attributes('data-focus')).toBe('true')
    })
  })

  describe('the keyboard (stoat#250-#254)', () => {
    function press(key: string, init: Record<string, unknown> = {}, target: { dispatchEvent(event: unknown): boolean } = dom.window) {
      target.dispatchEvent(new dom.KeyboardEvent('keydown', { key, bubbles: true, ...init }))
      return flushPromises()
    }

    /** docs needs a go-ahead, bump-marten broke, the gate waits; fix-codegen is done. */
    function keyedStatus(): PlanStatus {
      return trainStatus({
        nodes: trainStatus().nodes.map((n) => {
          if (n.id === 'docs') return { ...n, claimedBy: null, claimHealth: null, stance: 'you', stanceWhy: 'your go-ahead', approvable: true, needs: ['go-ahead'] }
          if (n.id === 'bump-marten') return { ...n, stance: 'broken', stanceWhy: 'its agent stalled' }
          if (n.id === 'gate') return { ...n, stance: 'waiting', blockedBy: [{ id: 'bump-marten', plan: 'train', stance: 'broken', why: 'its agent stalled', holds: 1 }], blockedByTotal: 1 }
          return n
        }),
      })
    }

    function cursorTitle(page: Awaited<ReturnType<typeof render>>) {
      return page.find('.bm-node[data-cursor="true"] .bm-node-title').text()
    }

    it('switches the lens from the number keys, and a key typed into a field switches nothing (stoat#250)', async () => {
      status = keyedStatus()
      await render()

      await press('2')
      expect(router.currentRoute.value.query.lens).toBe('you')
      await press('3')
      expect(router.currentRoute.value.query.lens).toBe('stuck')

      const input = dom.document.createElement('input')
      dom.document.body.appendChild(input)
      await press('4', {}, input)
      expect(router.currentRoute.value.query.lens).toBe('stuck')
      input.remove()

      await press('1')
      expect(router.currentRoute.value.query.lens).toBeUndefined()
    })

    it('every lens pill names its key', async () => {
      const page = await render()
      expect(page.get('[data-test="lens-you"]').attributes('title')).toMatch(/\(2\)$/)
    })

    it('j and k walk the cards in reading order, and the focus stays on the card (stoat#251)', async () => {
      status = keyedStatus()
      const page = await render()

      await press('j')
      const first = cursorTitle(page)
      await press('j')
      expect(cursorTitle(page)).not.toBe(first)
      await press('k')
      expect(cursorTitle(page)).toBe(first)
    })

    it('n goes to the next card that needs you or is stuck, whatever the lens, and wraps', async () => {
      status = keyedStatus()
      const page = await render()

      await press('n')
      const one = cursorTitle(page)
      await press('n')
      const two = cursorTitle(page)
      expect([one, two].sort()).toEqual(['Title of bump-marten', 'Title of docs'])
      await press('n')
      expect(cursorTitle(page)).toBe(one)
    })

    it('u goes only to what waits on a person', async () => {
      status = keyedStatus()
      const page = await render()
      await press('u')
      expect(cursorTitle(page)).toBe('Title of docs')
      await press('u')
      expect(cursorTitle(page)).toBe('Title of docs')
    })

    it('b jumps from a waiting card to what it is ultimately waiting on', async () => {
      status = keyedStatus()
      const page = await render({ focus: 'gate' })
      expect(cursorTitle(page)).toBe('Title of gate')
      await press('b')
      expect(cursorTitle(page)).toBe('Title of bump-marten')
      await press('[')
      expect(cursorTitle(page)).toBe('Title of gate')
      await press(']')
      expect(cursorTitle(page)).toBe('Title of bump-marten')
    })

    it('?focus= focuses a card without opening it (stoat#253)', async () => {
      status = keyedStatus()
      const page = await render({ focus: 'docs' })
      expect(cursorTitle(page)).toBe('Title of docs')
      expect(router.currentRoute.value.name).toBe('plan')
      expect(router.currentRoute.value.query.focus).toBeUndefined()
    })

    it('Enter opens the focused card, a gives its go-ahead with no confirm (stoat#252)', async () => {
      status = keyedStatus()
      const confirm = vi.spyOn(ElMessageBox, 'confirm')
      await render({ focus: 'docs' })

      await press('a')
      expect(confirm).not.toHaveBeenCalled()
      expect(requestsTo('/nodes/docs/approve')[0]).toMatchObject({ method: 'POST' })

      await press('Enter')
      expect(router.currentRoute.value.name).toBe('plan-node')
      expect(router.currentRoute.value.params.nodeId).toBe('docs')
    })

    it('a key whose action does not apply changes nothing', async () => {
      status = keyedStatus()
      await render({ focus: 'gate' })
      requests = []
      await press('a')
      await press('c')
      await press('m')
      expect(requests.filter((r) => r.method !== 'GET')).toEqual([])
    })

    it('r restarts only after the same confirm the button asks', async () => {
      status = keyedStatus()
      planRunners = [{
        runnerId: 'r1', plan: 'train', projectDir: '/c', repository: null, host: 'h', pid: 1, connected: true, state: 'running',
        running: ['bump-marten'], callouts: [], detail: null, commands: [],
        registeredAt: '2026-10-14T09:00:00Z', lastSeenAt: '2026-10-14T09:00:00Z',
      }]
      try {
        const confirm = vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
        await render({ focus: 'bump-marten' })
        await press('r')
        expect(confirm).toHaveBeenCalled()
        expect(requestsTo('/api/plans/runners/r1')).toEqual([])
      } finally {
        planRunners = []
      }
    })

    it('⌥↵ opens the card\'s actions, each with its key', async () => {
      status = keyedStatus()
      const page = await render({ focus: 'docs' })
      await press('Enter', { altKey: true })
      const approve = page.get('.bm-actions-item[data-action="approve"]')
      expect(approve.text()).toContain('Give the go-ahead')
      expect(approve.find('kbd').text()).toBe('a')
      expect(page.get('.bm-actions-item[data-action="partial"]').classes()).toContain('is-off')
    })

    it('/ opens the search, and a number finds the card it binds', async () => {
      status = keyedStatus()
      const page = await render()
      await press('/')
      await page.get('input[data-test="node-picker-input"]').setValue('marten#3302')
      expect(page.findAll('[data-test="node-picker-result"]').map((r) => r.attributes('data-node-id'))).toEqual(['docs'])
      await page.get('input[data-test="node-picker-input"]').trigger('keydown', { key: 'Enter', shiftKey: true })
      await flushPromises()
      expect(cursorTitle(page)).toBe('Title of docs')
      expect(router.currentRoute.value.name).toBe('plan')
    })

    it('Space peeks at the focused card and Esc closes the peek', async () => {
      status = keyedStatus()
      const page = await render({ focus: 'gate' })
      await press(' ')
      expect(page.get('[data-test="peek"]').text()).toContain('waits on bump-marten')
      await press('Escape')
      expect(page.find('[data-test="peek"]').exists()).toBe(false)
    })
  })

  describe('the table (stoat#243)', () => {
    function tableStatus(): PlanStatus {
      return trainStatus({
        nodes: trainStatus().nodes.map((n) => {
          if (n.id === 'docs') return { ...n, claimedBy: null, claimHealth: null, stance: 'you', approvable: true, needs: ['go-ahead'] }
          if (n.id === 'bump-marten') return { ...n, stance: 'broken', approvedForAgents: { by: 'jeremy', at: '2026-10-14T09:00:00Z' } }
          if (n.id === 'gate') return { ...n, stance: 'moving' }
          return n
        }),
      })
    }

    function rowIds(page: Awaited<ReturnType<typeof render>>, group: string) {
      return page.findAll(`tbody[data-group="${group}"] tr.bm-table-row`).map((r) => r.attributes('data-node-id'))
    }

    it('lists what needs you or is stuck first, then what is worked, then the rest', async () => {
      status = tableStatus()
      const page = await render({ view: 'table' })
      expect(rowIds(page, 'attention')).toEqual(expect.arrayContaining(['docs', 'bump-marten']))
      expect(rowIds(page, 'active')).toEqual(['gate'])
      expect(rowIds(page, 'rest')).toContain('fix-codegen')
      expect(page.get('tr[data-node-id="docs"]').text()).toContain('go-ahead')
    })

    it('gives the go-ahead to every selected card that can take one, in one request, after a confirm', async () => {
      status = tableStatus()
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render({ view: 'table' })

      await page.get('[data-test="select-all"]').trigger('change')
      expect(page.get('[data-test="bulk-approve"]').text()).toBe('approve 1')
      expect(page.get('[data-test="bulk-withdraw"]').text()).toBe('withdraw 1')
      await page.get('[data-test="bulk-approve"]').trigger('click')
      await flushPromises()

      expect(confirm).toHaveBeenCalled()
      const sent = requests.filter((r) => r.url === '/api/plans/train/approve' && r.method === 'POST')
      expect(sent).toHaveLength(1)
      expect(sent[0]!.body).toMatchObject({ nodes: ['docs'] })
      expect(page.find('[data-test="bulk-approve"]').exists()).toBe(false)
    })

    it('withdraws from the selection with ⇧A, and x selects the focused row', async () => {
      status = tableStatus()
      vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render({ view: 'table', focus: 'bump-marten' })

      dom.window.dispatchEvent(new dom.KeyboardEvent('keydown', { key: 'x', bubbles: true }))
      await flushPromises()
      expect(page.get('tr[data-node-id="bump-marten"]').attributes('data-selected')).toBe('true')

      dom.window.dispatchEvent(new dom.KeyboardEvent('keydown', { key: 'A', shiftKey: true, bubbles: true }))
      await flushPromises()
      expect(requests.find((r) => r.method === 'DELETE' && r.url.startsWith('/api/plans/train/approve?node=bump-marten'))).toBeTruthy()
    })

    it('t switches between the board and the table', async () => {
      await render()
      dom.window.dispatchEvent(new dom.KeyboardEvent('keydown', { key: 't', bubbles: true }))
      await flushPromises()
      expect(router.currentRoute.value.query.view).toBe('table')
      dom.window.dispatchEvent(new dom.KeyboardEvent('keydown', { key: 't', bubbles: true }))
      await flushPromises()
      expect(router.currentRoute.value.query.view).toBeUndefined()
    })
  })
})
