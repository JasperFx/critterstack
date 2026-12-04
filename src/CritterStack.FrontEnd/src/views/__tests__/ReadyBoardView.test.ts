import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { useChatStore } from '@/stores/chat-store'
import ReadyBoardView from '../ReadyBoardView.vue'
import type { NodeStatus, PlanStatus, PlanSummary } from '@/stores/plans-store'
import { drawn, untipped } from './indicators'

/**
 * The landing page: every ready node across every plan by leverage, the junctions the most work
 * waits on, and the "needs a human" strip. lib/readyBoard and lib/needsHuman decide
 * what belongs where and are tested on their own; this pins that the VIEW renders what they derive,
 * from the same three endpoints it reads in production.
 */
enableAutoUnmount(afterEach)

/** Renders the route a link points at, so a test can read where it goes. */
const routerLinkStub = { template: '<a class="router-link" :data-to="JSON.stringify(to)"><slot /></a>', props: ['to'] }

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: `Title of ${id}`, status: 'open', ready: false, ref: null, detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null,
    checks: null, claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    merge: null, plan: 'train', color: '#0ea5e9', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

function summary(slug: string, title: string, valid = true): PlanSummary {
  return { slug, title, color: '#0ea5e9', source: 'store', sourcePath: null, valid, nodes: 3, errors: [], loadedAt: '2026-10-14T08:00:00Z' }
}

function plan(slug: string, title: string, color: string, nodes: NodeStatus[]): PlanStatus {
  return {
    slug, title, color,
    nodes: nodes.map((n) => ({ ...n, plan: slug, color })),
    ready: nodes.filter((n) => n.ready).map((n) => n.id),
    borrowed: [],
  }
}

let summaries: PlanSummary[]
let statuses: Record<string, PlanStatus>
let sessions: unknown[] | null
let requests: string[]

function stubFetch() {
  requests = []
  vi.stubGlobal('fetch', (url: string) => {
    requests.push(url)
    const ok = (value: unknown) => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(value) } as Response)
    if (url === '/api/agents') return sessions === null ? Promise.reject(new Error('offline')) : ok({ sessions, trees: [], unlinkedClaims: [] })
    if (url === '/api/plans') return ok(summaries)
    const status = /^\/api\/plans\/([^/]+)\/status$/.exec(url)
    if (status && statuses[status[1]]) return ok(statuses[status[1]])
    return Promise.resolve({ ok: false, status: 404, json: () => Promise.resolve({}) } as Response)
  })
}

async function render() {
  const wrapper = mount(ReadyBoardView, { global: { stubs: { RouterLink: routerLinkStub, teleport: true } } })
  await flushPromises()
  return wrapper
}

function linkTarget(link: { attributes: (name: string) => string | undefined }) {
  return JSON.parse(link.attributes('data-to') ?? 'null')
}

describe('ReadyBoardView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    summaries = [summary('train', 'Release train'), summary('jasperfx', 'JasperFx core'), summary('broken', 'Broken', false)]
    statuses = {
      train: plan('train', 'Release train', '#0ea5e9', [
        node('docs', { ready: true, ref: 'JasperFx/marten#3302' }),
        node('bump', {
          ready: true, status: 'claimed', ref: 'JasperFx/marten#3300', unblocks: 1,
          claimedBy: 'claude', note: 'waiting on CI', claimHealth: 'stalled', claimSession: 'sess-idle',
          claimHealthReason: 'claude holds it, its session idle for 25m',
        }),
        node('review-pr', { kind: 'pr', status: 'open', ref: 'JasperFx/marten#3310', merge: 'manual-review', checks: 'failure' }),
        node('auto-pr', { kind: 'pr', status: 'open', ref: 'JasperFx/marten#3311', merge: 'merge-on-green' }),
        node('fix', { status: 'done', unblocks: 6 }),
      ]),
      jasperfx: plan('jasperfx', 'JasperFx core', '#f97316', [
        node('publish-core', { kind: 'publish', ready: true, ref: 'nuget.org/JasperFx', unblocks: 4, unblocksPlans: ['train', 'wolverine'] }),
        node('codegen', { status: 'pr-open', ref: 'JasperFx/jasperfx#88', openPrs: [91], merge: 'manual-review', unblocks: 5, detail: 'PR #91 open' }),
      ]),
    }
    sessions = [
      { sessionId: 'sess-prompt', name: 'wolverine-fix', cwd: '/code/wolverine', project: 'wolverine', repository: 'JasperFx/wolverine', state: 'awaiting-input' },
      { sessionId: 'sess-busy', name: 'critterstack', cwd: '/code/critterstack', project: 'critterstack', repository: 'JasperFx/critterstack', state: 'running' },
    ]
    stubFetch()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it('asks for the status of every valid plan, and the roster', async () => {
    await render()
    expect(requests).toContain('/api/plans/train/status')
    expect(requests).toContain('/api/plans/jasperfx/status')
    expect(requests).not.toContain('/api/plans/broken/status')
    expect(requests).toContain('/api/agents')
  })

  it('shows each plan in the legend with how much of it is ready and done, linking to it', async () => {
    const page = await render()

    const chips = page.findAll('.bm-legend-chip')
    expect(chips.map((c) => c.text())).toEqual(['JasperFx core 1 ready · 0/2 done', 'Release train 2 ready · 1/5 done'])
    expect(chips[1].attributes('style')).toContain('--plan-color: #0ea5e9')
    expect(linkTarget(chips[0])).toEqual({ name: 'plan', params: { slug: 'jasperfx' } })
  })

  it('lists every ready node across the plans, the most leverage first, in its home plan’s colour', async () => {
    const page = await render()

    const ready = page.findAll('.bm-section').find((s) => s.find('h3').text().startsWith('Ready now'))!
    const rows = ready.findAll('.bm-row')
    expect(rows.map((r) => r.find('.bm-row-title').text())).toEqual(['Title of publish-core', 'Title of bump', 'Title of docs'])
    expect(rows[0].attributes('style')).toContain('--plan-color: #f97316')
    expect(rows[0].find('.bm-row-leverage').text()).toBe('unblocks 4 steps across 2 other plans')
    expect(rows[0].find('a.bm-row-ref').attributes('href')).toBe('https://www.nuget.org/packages/JasperFx')
    expect(linkTarget(rows[0].find('.bm-row-title'))).toEqual({ name: 'plan', params: { slug: 'jasperfx' } })
    // A leaf unblocks nothing, and says nothing about it.
    expect(rows[2].find('.bm-row-leverage').exists()).toBe(false)
  })

  it('names who holds a ready node, with their note, and flags a stalled hold', async () => {
    const page = await render()

    const bump = page.findAll('.bm-row').find((r) => r.find('.bm-row-title').text() === 'Title of bump')!
    expect(bump.find('.bm-row-claim').text()).toBe('⚑ claude — waiting on CI (stalled)')
    // The session is known, so the holder goes straight to its agent page.
    expect(linkTarget(bump.find('.bm-row-claim'))).toEqual({ name: 'agent', params: { sessionId: 'sess-idle' } })
    expect(bump.find('.bm-row-status').text()).toBe('claimed')
    const docs = page.findAll('.bm-row').find((r) => r.find('.bm-row-title').text() === 'Title of docs')!
    expect(docs.find('.bm-row-claim').exists()).toBe(false)
    expect(docs.find('.bm-row-status').exists()).toBe(false)
  })

  it('shows what the most work is blocked on, leaving out what is done', async () => {
    const page = await render()

    const blocked = page.findAll('.bm-section').find((s) => s.find('h3').text().startsWith('Blocked on'))!
    const rows = blocked.findAll('.bm-row-blocking')
    expect(rows.map((r) => r.find('.bm-row-title').text())).toEqual(['Title of codegen'])
    expect(rows[0].find('.bm-row-status').text()).toBe('pr-open')
    expect(rows[0].find('.bm-row-leverage').text()).toBe('unblocks 5 steps')
    expect(rows[0].find('.bm-row-detail').text()).toBe('PR #91 open')
  })

  it('sends a stalled plan\'s needs to that plan\'s page, not a card here', async () => {
    const stalled = {
      stalled: true,
      headline: 'Nothing is running. To continue:',
      actions: [
        { kind: 'go-ahead', title: 'Give a go-ahead', count: 2, items: [{ label: 'Bump Marten', node: 'bump-marten' }, { label: 'Start here', command: 'critterstack gate run train/gate' }] },
      ],
    }
    statuses = { ...statuses, train: { ...statuses.train!, needs: stalled } }
    const page = await render()

    const panel = page.get('[data-test="plan-needs"]')
    expect(panel.find('[data-test="need-jump"]').exists()).toBe(false)
    expect(JSON.parse(panel.get('[data-test="need-link"]').attributes('data-to')!))
      .toEqual({ name: 'plan-node', params: { slug: 'train', nodeId: 'bump-marten' } })
    expect(panel.find('[data-test="need-copy"]').exists()).toBe(true)
  })

  it('puts what waits on a person first: a prompt, then a stalled claim, then manual reviews', async () => {
    const page = await render()

    const strip = page.find('.bm-needs-human')
    const rows = strip.findAll('.bm-human-row')
    expect(rows.map((r) => r.attributes('data-reason'))).toEqual(['prompt', 'stalled', 'review', 'review'])

    expect(rows[0].find('.bm-human-title').text()).toBe('wolverine-fix')
    expect(rows[0].find('.bm-human-why').text()).toBe('waiting on a permission prompt')
    expect(linkTarget(rows[0].find('.bm-human-title'))).toEqual({ name: 'agent', params: { sessionId: 'sess-prompt' } })

    expect(rows[1].find('.bm-human-title').text()).toBe('Title of bump')
    expect(rows[1].find('.bm-human-why').text()).toBe('claude holds it, its session idle for 25m')
    expect(linkTarget(rows[1].find('.bm-human-title'))).toEqual({ name: 'agent', params: { sessionId: 'sess-idle' } })

    // The issue's review is of its closing PR, so that is what it links; a PR links itself.
    expect(rows[2].find('a.bm-human-title').attributes('href')).toBe('https://github.com/JasperFx/jasperfx/pull/91')
    expect(rows[2].find('.bm-human-why').text()).toBe('PR #91 closes this issue, waiting for review')
    expect(rows[3].find('a.bm-human-title').attributes('href')).toBe('https://github.com/JasperFx/marten/issues/3310')
    expect(rows[3].find('.bm-human-why').text()).toBe('PR waiting for review — checks failing')
    // A merge-on-green PR needs no person's review.
    expect(strip.text()).not.toContain('Title of auto-pr')
  })

  it('shows no strip when nothing waits on a person', async () => {
    sessions = []
    statuses = { train: plan('train', 'Release train', '#0ea5e9', [node('docs', { ready: true })]) }
    const page = await render()

    expect(page.find('.bm-needs-human').exists()).toBe(false)
    expect(page.find('.bm-row').exists()).toBe(true)
  })

  it('keeps the plan half of the strip when the roster cannot be reached', async () => {
    sessions = null
    const page = await render()

    const reasons = page.findAll('.bm-human-row').map((r) => r.attributes('data-reason'))
    expect(reasons).toEqual(['stalled', 'review', 'review'])
  })

  it('polls the roster, so a prompt shows up without a reload', async () => {
    vi.useFakeTimers()
    sessions = []
    const page = await render()
    expect(page.find('[data-reason="prompt"]').exists()).toBe(false)

    sessions = [{ sessionId: 'sess-new', name: 'late', cwd: '/code/late', project: 'late', state: 'awaiting-input' }]
    await vi.advanceTimersByTimeAsync(15_000)
    await flushPromises()

    expect(page.find('[data-reason="prompt"] .bm-human-title').text()).toBe('late')
  })

  it('says nothing is ready when everything is blocked, running or done', async () => {
    sessions = []
    statuses = { train: plan('train', 'Release train', '#0ea5e9', [node('fix', { status: 'done' }), node('next', { dependsOn: ['x'] })]) }
    const page = await render()

    const ready = page.findAll('.bm-section').find((s) => s.find('h3').text().startsWith('Ready now'))!
    expect(ready.text()).toContain('nothing — everything is blocked, running, or done')
    expect(ready.find('.bm-row').exists()).toBe(false)
  })

  it('zooms into a row clicked anywhere but its links, over the board', async () => {
    const page = await render()
    expect(page.find('.bm-node-zoom').exists()).toBe(false)

    await page.find('[data-node-id="train/docs"] .bm-row-title').trigger('click')
    expect(page.find('.bm-node-zoom').exists()).toBe(false)

    await page.find('[data-node-id="train/docs"] .bm-row-kind').trigger('click')
    await flushPromises()

    expect(page.find('.bm-node-zoom').attributes('data-node-id')).toBe('docs')
    expect(page.find('.bm-nd-title').text()).toBe('Title of docs')
    expect(requests).toContain('/api/plans/train/nodes/docs')
  })

  it('says how to start a plan when there are none', async () => {
    summaries = []
    statuses = {}
    const page = await render()

    expect(page.text()).toContain('No plans yet. Ask your agent to start one (create_plan)')
    expect(page.find('.bm-section').exists()).toBe(false)
    // The way to every plan is still offered.
    expect(page.find('.bm-legend-all').text()).toBe('all plans')
  })

  it("opens a chat with the agent when a person clicks its question", async () => {
    statuses.train!.nodes[0] = node('docs', {
      ready: true, ref: 'JasperFx/marten#3302', claimedBy: 'claude',
      question: { id: 'q1', text: 'Which shape?', options: [], agent: 'claude', session: null, askedAt: '2026-10-16T19:00:00Z' },
      questionRoute: 'person',
    })
    const page = await render()

    await page.find('[data-testid="strip-chat"]').trigger('click')

    expect(useChatStore().target).toEqual({ plan: 'train', node: 'docs' })
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    const page = await render()
    const indicators = ['.bm-row-status', '.bm-human-reason', '.bm-legend-count', '[data-testid="merging-state"]']
    expect(drawn(page, indicators)).toBeGreaterThan(0)
    expect(untipped(page, indicators)).toEqual([])
  })
})
