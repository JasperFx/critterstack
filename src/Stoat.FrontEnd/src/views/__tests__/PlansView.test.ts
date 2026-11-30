import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { ElMessageBox, ElPopconfirm } from 'element-plus'
import PlansView from '../PlansView.vue'
import type { NodeStatus, PlanStatus, PlanSummary } from '@/stores/plans-store'

/**
 * The plans page: cards to read a plan by, the table (`?view=table`) to review many
 * and act on a selection, and the archive that takes a plan off every board. PlansTable and
 * PlanAgents are mounted through it, as a person meets them.
 */
enableAutoUnmount(afterEach)

const Dummy = { template: '<div />' }

const MINUTE = 60_000

function ago(minutes: number): string {
  return new Date(Date.now() - minutes * MINUTE).toISOString()
}

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: `Title of ${id}`, status: 'open', ready: false, ref: null, detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null,
    checks: null, claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    plan: 'train', color: '#0ea5e9', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

function summary(slug: string, title: string, overrides: Partial<PlanSummary> = {}): PlanSummary {
  return {
    slug, title, color: '#0ea5e9', source: 'store', sourcePath: null, valid: true, nodes: 3, errors: [],
    loadedAt: '2026-10-14T08:00:00Z', ...overrides,
  }
}

let summaries: PlanSummary[]
let statuses: Record<string, PlanStatus>
/** Slugs whose DELETE the server refuses, with the refusal. */
let refusals: Record<string, string>
let requests: { url: string; method: string }[]

function respond(code: number, value: unknown) {
  return Promise.resolve({ ok: code >= 200 && code < 300, status: code, json: () => Promise.resolve(value) } as Response)
}

function stubFetch() {
  requests = []
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    requests.push({ url, method })
    if (method === 'DELETE') {
      const slug = decodeURIComponent(url.slice('/api/plans/'.length).split('?')[0])
      if (slug in refusals) return respond(409, { errors: [refusals[slug]] })
      summaries = summaries.filter((p) => p.slug !== slug)
      return respond(200, {})
    }
    if (url === '/api/plans/rescan') return respond(200, { imported: 0 })
    if (url === '/api/plans') return respond(200, summaries)
    if (url === '/api/plans/archived') return respond(200, [])
    const status = /^\/api\/plans\/([^/]+)\/status$/.exec(url)
    if (status && statuses[status[1]]) return respond(200, statuses[status[1]])
    return respond(404, {})
  })
}

let router: Router

async function render(query: Record<string, string> = {}) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/plans', name: 'plans', component: Dummy },
      { path: '/plans/:slug', name: 'plan', component: Dummy },
      { path: '/agents/:sessionId', name: 'agent', component: Dummy },
    ],
  })
  await router.push({ path: '/plans', query })
  await router.isReady()
  const wrapper = mount(PlansView, { global: { plugins: [router], stubs: { teleport: true } } })
  await flushPromises()
  return wrapper
}

function deletes() {
  return requests.filter((r) => r.method === 'DELETE').map((r) => r.url)
}

describe('PlansView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    refusals = {}
    summaries = [
      summary('train', 'Release train', { nodes: 3 }),
      summary('docs-refresh', 'Docs refresh', { color: '#22c55e', source: 'file', sourcePath: '/home/me/.stoat/plans/docs-refresh.yaml', nodes: 2 }),
      summary('broken', 'Broken plan', { valid: false, nodes: 0, errors: ["Node 'b' depends on unknown node 'a'."] }),
    ]
    statuses = {
      train: {
        slug: 'train', title: 'Release train', color: '#0ea5e9',
        nodes: [
          node('fix', { status: 'done' }),
          node('bump', { status: 'claimed', claimedBy: 'claude', claimHealth: 'held', claimSession: 'sess-a' }),
          node('gate', { kind: 'test-run-gate', status: 'claimed', claimedBy: 'claude', claimHealth: 'orphaned', claimSession: 'sess-a' }),
        ],
        ready: [],
        borrowed: [],
        lastActivityAt: ago(5),
        live: true,
        repositories: [
          { repository: 'JasperFx/marten', done: 1, total: 2, live: true },
          { repository: null, done: 0, total: 1, live: false },
        ],
      },
      'docs-refresh': {
        slug: 'docs-refresh', title: 'Docs refresh', color: '#22c55e',
        nodes: [
          node('write', { plan: 'docs-refresh', status: 'done' }),
          node('review', { plan: 'docs-refresh', ready: true, claimedBy: 'codex', claimHealth: 'unlinked' }),
        ],
        ready: ['review'],
        borrowed: [],
        lastActivityAt: ago(3 * 60),
        live: false,
        repositories: [{ repository: 'JasperFx/jasperfx.github.io', done: 1, total: 1, live: false }],
      },
    }
    stubFetch()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  describe('cards', () => {
    it('shows a card per plan, the most recently active first and a broken one last', async () => {
      const page = await render()

      expect(page.findAll('.bm-plan-card .bm-plan-title').map((t) => t.text())).toEqual(['Release train', 'Docs refresh', 'Broken plan'])
      const [train, docs] = page.findAll('.bm-plan-card')
      expect(train.find('.bm-plan-active').text()).toBe('active 5m ago')
      expect(docs.find('.bm-plan-active').text()).toBe('active 3h ago')
      expect(docs.find('.bm-plan-meta').text()).toContain('docs-refresh · file · /home/me/.stoat/plans/docs-refresh.yaml')
      expect(docs.find('.bm-plan-meta').text()).toContain('2 nodes')
    })

    it('links a valid plan to its page, and shows a broken one unlinked with its errors', async () => {
      const page = await render()

      const [train, , broken] = page.findAll('.bm-plan-card')
      expect(train.find('a.bm-plan-title').attributes('href')).toBe('/plans/train')
      expect(broken.find('a.bm-plan-title').exists()).toBe(false)
      expect(broken.find('.bm-plan-broken').text()).toBe('Broken plan')
      expect(broken.text()).toContain('This plan document has errors')
      expect(broken.find('.bm-plan-errors li').text()).toBe("Node 'b' depends on unknown node 'a'.")
      // Its status is never asked for: a broken document has none to derive.
      expect(requests.some((r) => r.url === '/api/plans/broken/status')).toBe(false)
    })

    it('shows done/total per repository, a plan-level pill, and spins only the pill being worked', async () => {
      const page = await render()

      const pills = page.findAll('.bm-plan-card')[0].findAll('.bm-plan-pill')
      expect(pills.map((p) => p.text())).toEqual(['1/2 marten', '0/1 plan'])
      expect(pills[0].find('.bm-plan-live').exists()).toBe(true)
      expect(pills[0].attributes('title')).toBe('JasperFx/marten: 1 of 2 done, an agent is working one now')
      expect(pills[1].find('.bm-plan-live').exists()).toBe(false)
      expect(pills[1].classes()).toContain('is-plan-level')
      expect(pills[1].attributes('title')).toContain('plan-level')

      const done = page.findAll('.bm-plan-card')[1].find('.bm-plan-pill')
      expect(done.classes()).toContain('is-done')
    })

    it('groups a plan’s claims into agents, worst health first, linking those with a session', async () => {
      const page = await render()

      const [train, docs] = page.findAll('.bm-plan-card')
      const claude = train.findAll('.bm-plan-agent')
      // One agent holding two nodes, one of them orphaned, is an orphaning agent.
      expect(claude).toHaveLength(1)
      expect(claude[0].attributes('data-health')).toBe('orphaned')
      expect(claude[0].text()).toContain('on bump, gate')
      expect(claude[0].attributes('href')).toBe('/agents/sess-a')
      expect(claude[0].attributes('title')).toBe('claude: orphaned — its session is gone')

      const codex = docs.find('.bm-plan-agent')
      expect(codex.element.tagName).toBe('SPAN')
      expect(codex.attributes('data-health')).toBe('unlinked')
    })

    it('archives a plan once the popconfirm is confirmed, and drops it from the page', async () => {
      const page = await render()
      const train = page.findAll('.bm-plan-card')[0]

      await train.find('.bm-plan-archive').trigger('click')
      // The popper opens on a timer, so wait for it rather than for the microtasks alone.
      const confirmButton = await vi.waitFor(() => {
        const found = page.findAll('.el-popconfirm button').find((b) => b.text() === 'Archive')
        if (!found) throw new Error('the popconfirm has not opened')
        return found
      })
      expect(page.find('.el-popconfirm').text()).toContain('Archive this plan? Its history stays; it leaves every board.')
      await confirmButton.trigger('click')
      await flushPromises()

      expect(deletes()).toEqual(['/api/plans/train?by=critterstack-ui'])
      expect(page.findAll('.bm-plan-card .bm-plan-title').map((t) => t.text())).toEqual(['Docs refresh', 'Broken plan'])
    })

    it('archives nothing when the popconfirm is kept', async () => {
      const page = await render()

      page.findAllComponents(ElPopconfirm)[0].vm.$emit('cancel')
      await flushPromises()

      expect(deletes()).toEqual([])
      expect(page.findAll('.bm-plan-card')).toHaveLength(3)
    })

    it('rescans the plans directory and shows what the server then has', async () => {
      const page = await render()
      summaries = [...summaries, summary('new-one', 'New from disk')]
      statuses['new-one'] = { slug: 'new-one', title: 'New from disk', color: '#a855f7', nodes: [], ready: [], borrowed: [] }

      await page.findAll('button').find((b) => b.text() === 'Rescan plans directory')!.trigger('click')
      await flushPromises()

      const rescan = requests.findIndex((r) => r.url === '/api/plans/rescan')
      expect(requests[rescan].method).toBe('POST')
      expect(requests.slice(rescan + 1).some((r) => r.url === '/api/plans')).toBe(true)
      expect(page.text()).toContain('New from disk')
    })

    it('says how to start one when no plan is registered', async () => {
      summaries = []
      const page = await render()

      expect(page.text()).toContain('No plans yet. Ask your agent to start one (create_plan)')
      expect(page.find('.bm-plan-card').exists()).toBe(false)
      expect(page.find('.bm-plans-table').exists()).toBe(false)
    })
  })

  describe('table', () => {
    /** Ticks a row's selection checkbox, the way a person does. */
    async function select(page: Awaited<ReturnType<typeof render>>, title: string) {
      const row = page.findAll('.el-table__body tr').find((tr) => tr.find('.bm-plans-title').text() === title)!
      await row.find('.el-checkbox input').setValue(true)
      await flushPromises()
    }

    function rowTitles(page: Awaited<ReturnType<typeof render>>) {
      return page.findAll('.el-table__body .bm-plans-title').map((t) => t.text())
    }

    it('shows the table instead of the cards from ?view=table', async () => {
      const page = await render({ view: 'table' })

      expect(page.find('.bm-plans-table').exists()).toBe(true)
      expect(page.find('.bm-plan-card').exists()).toBe(false)
      expect(rowTitles(page).sort()).toEqual(['Broken plan', 'Docs refresh', 'Release train'])
      expect(page.text()).toContain('1/3')
    })

    it('puts the mode in the URL when Table is chosen', async () => {
      const page = await render()

      await page.findAll('.el-radio-button').find((b) => b.text() === 'Table')!.find('input').setValue(true)
      await flushPromises()

      expect(router.currentRoute.value.query.view).toBe('table')
      expect(page.find('.bm-plans-table').exists()).toBe(true)
    })

    it('narrows the rows to every word of the filter', async () => {
      const page = await render({ view: 'table' })

      await page.find('.bm-plans-filter input').setValue('docs ref')
      await flushPromises()

      expect(rowTitles(page)).toEqual(['Docs refresh'])
    })

    it('archives every active plan only after the count is typed back', async () => {
      const prompt = vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: '3', action: 'confirm' } as never)
      const page = await render({ view: 'table' })

      await page.find('.bm-plans-archive-all').trigger('click')
      await flushPromises()

      const [text, title, options] = prompt.mock.calls[0]
      expect(text).toContain('all 3 of them, not only those the filter shows')
      expect(text).toContain('Type 3 to confirm.')
      expect(title).toBe('Archive all active plans')
      const validator = (options as { inputValidator: (value: string) => true | string }).inputValidator
      expect(validator('2')).toBe('Type 3 to confirm')
      expect(validator(' 3 ')).toBe(true)

      expect(deletes().sort()).toEqual(['/api/plans/broken?by=critterstack-ui', '/api/plans/docs-refresh?by=critterstack-ui', '/api/plans/train?by=critterstack-ui'])
      expect(page.text()).toContain('No plans yet. Ask your agent to start one (create_plan)')
    })

    it('archives nothing when the typed-count prompt is dismissed', async () => {
      vi.spyOn(ElMessageBox, 'prompt').mockRejectedValue('cancel')
      const page = await render({ view: 'table' })

      await page.find('.bm-plans-archive-all').trigger('click')
      await flushPromises()

      expect(deletes()).toEqual([])
      expect(rowTitles(page)).toHaveLength(3)
    })

    it('archives a selection after a confirm naming it, and keeps a refused plan selected with the reason', async () => {
      refusals = { 'docs-refresh': 'Plan docs-refresh is borrowed by train.' }
      const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
      const page = await render({ view: 'table' })

      await select(page, 'Release train')
      await select(page, 'Docs refresh')

      expect(page.find('.bm-plans-selected').text()).toBe('2 plans selected')
      const archive = page.findAll('.bm-plans-toolbar button').find((b) => b.text() === 'Archive 2')!
      await archive.trigger('click')
      await flushPromises()

      const [text, title] = confirm.mock.calls[0]
      expect(title).toBe('Archive 2 plans')
      expect(text).toContain('• Release train')
      expect(text).toContain('• Docs refresh')
      expect(deletes()).toEqual(['/api/plans/train?by=critterstack-ui', '/api/plans/docs-refresh?by=critterstack-ui'])

      expect(rowTitles(page).sort()).toEqual(['Broken plan', 'Docs refresh'])
      expect(page.find('.bm-plans-failure').text()).toBe('⚠ Plan docs-refresh is borrowed by train.')
      expect(page.find('.bm-plans-selected').text()).toBe('1 plan selected')
    })

    it('archives no selection when the confirm is dismissed', async () => {
      vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
      const page = await render({ view: 'table' })

      await select(page, 'Release train')
      await page.findAll('.bm-plans-toolbar button').find((b) => b.text() === 'Archive 1')!.trigger('click')
      await flushPromises()

      expect(deletes()).toEqual([])
      expect(rowTitles(page)).toHaveLength(3)
    })
  })
})
