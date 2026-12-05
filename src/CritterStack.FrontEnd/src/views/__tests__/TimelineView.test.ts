import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { config, enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import TimelineView from '../TimelineView.vue'
import { drawn, untipped } from './indicators'

/** The Timeline page (critterstack#52): lines newest first, each naming agent, repository and node, filtered from the URL. */
enableAutoUnmount(afterEach)

const lines = [
  { at: '2026-12-03T10:05:00Z', kind: 'progress', provenance: 'asserted', summary: 'PushGate: CoreTests done', session: 's-1', agent: 'net11-lead',
    repository: 'JasperFx/wolverine', plan: 'net11', node: 'gate', link: null, tone: 'passed', progress: 'pg', run: null },
  { at: '2026-12-03T10:00:00Z', kind: 'run', provenance: 'observed', summary: 'CoreTests passed', session: 's-2', agent: 'worker',
    repository: 'JasperFx/marten', plan: null, node: null, link: '/runs/r1', tone: 'passed', progress: null, run: 'r1' },
]

const plansListed = [
  { slug: 'net11', title: '.NET 11 train', color: '#da6109', valid: true },
  { slug: 'docs', title: 'Docs refresh', color: '#3b82f6', valid: true },
  { slug: 'broken', title: 'Broken', color: '#999999', valid: false },
]

function answer(timeline: unknown[]) {
  vi.stubGlobal('fetch', (url: string) =>
    Promise.resolve({ ok: true, json: () => Promise.resolve(url.startsWith('/api/timeline') ? timeline : url === '/api/plans' ? plansListed : []) } as Response))
}

async function render(query: Record<string, string> = {}) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/timeline', name: 'timeline', component: TimelineView },
      { path: '/agents/:sessionId', name: 'agent', component: { template: '<div />' } },
      { path: '/plans/:slug/nodes/:nodeId', name: 'plan-node', component: { template: '<div />' } },
      { path: '/plans/:slug', name: 'plan', component: { template: '<div />' } },
    ],
  })
  await router.push({ path: '/timeline', query })
  const wrapper = mount(TimelineView, { global: { plugins: [router], stubs: { ElSelect: true, ElOption: true } } })
  await flushPromises()
  return wrapper
}

describe('TimelineView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    answer(lines)
  })

  afterEach(() => vi.unstubAllGlobals())

  it('lists every line newest first, saying whose word it is and where it belongs', async () => {
    const page = await render()

    const shown = page.findAll('[data-testid="timeline-line"]')
    expect(shown.map((x) => x.attributes('data-kind'))).toEqual(['progress', 'run'])
    expect(shown[0]!.find('.bm-timeline-provenance').attributes('data-provenance')).toBe('asserted')
    expect(shown[0]!.text()).toContain('net11-lead')
    expect(shown[0]!.text()).not.toContain('net11/gate')
    expect(shown[1]!.find('a').attributes('href')).toBe('/runs/r1')
  })

  it('says it is loading until the lines answer, never that nothing happened (critterstack#74)', async () => {
    vi.stubGlobal('fetch', () => new Promise<Response>(() => {}))
    const page = await render()
    expect(page.find('[data-testid="page-loading"]').exists()).toBe(true)
    expect(page.text()).not.toContain('Nothing yet')
  })

  it('keeps only what the URL filters for', async () => {
    const page = await render({ kind: 'run' })
    expect(page.findAll('[data-testid="timeline-line"]').map((x) => x.attributes('data-kind'))).toEqual(['run'])
  })

  it('folds a session’s runs into one line that opens to its suites, colours the outcome word and names an unknown session (critterstack#67)', async () => {
    const run = (suite: string, tone: string, at: string) => ({ at, kind: 'run', provenance: 'observed', summary: `${suite} ${tone}`, session: 'd31c6a07',
      agent: null, repository: 'JasperFx/critterwatch', plan: null, node: null, link: `/runs/${suite}`, tone, progress: null, run: suite, suite })
    const runs = [run('Core', 'passed', '2026-12-03T10:03:00Z'), run('McpTests', 'failed', '2026-12-03T10:02:00Z'), run('Http', 'passed', '2026-12-03T10:01:00Z')]
    vi.stubGlobal('fetch', (url: string) =>
      Promise.resolve({ ok: true, json: () => Promise.resolve(url.startsWith('/api/timeline') ? runs : []) } as Response))
    const page = await render()

    const fold = page.get('[data-testid="timeline-fold"]')
    expect(fold.get('[data-testid="open-fold"]').text()).toBe('▸ ran 3 suites: 2 passed, McpTests failed')
    expect(fold.get('.bm-timeline-outcome').attributes('data-tone')).toBe('failed')
    expect(fold.get('.bm-timeline-agent').text()).toBe('unknown session')
    expect(fold.find('[data-testid="fold-runs"]').exists()).toBe(false)

    await fold.get('[data-testid="open-fold"]').trigger('click')
    expect(page.get('[data-testid="fold-runs"]').findAll('a').map((a) => a.attributes('href'))).toEqual(['/runs/Core', '/runs/McpTests', '/runs/Http'])
  })

  it('marks a line with its plan’s colour, whose tip names the plan and the node and which opens the node; a line tied to no plan has none (critterstack#76)', async () => {
    const page = await render()

    const [progress, run] = page.findAll('[data-testid="timeline-line"]')
    const stripe = progress!.get('[data-testid="timeline-stripe"]')
    expect(stripe.attributes('style')).toContain('background: #da6109')
    expect(stripe.attributes('href')).toBe('/plans/net11/nodes/gate')
    expect(stripe.element.closest('[data-tip]')!.getAttribute('data-tip')).toBe('.NET 11 train: node gate')
    expect(run!.find('[data-testid="timeline-stripe"]').exists()).toBe(false)
  })

  it('shows a legend of every active plan’s colour above the list (critterstack#76)', async () => {
    const page = await render()

    const legend = page.get('[data-testid="timeline-legend"]')
    expect(legend.findAll('li').map((x) => [x.attributes('data-plan'), x.text()])).toEqual([['net11', '.NET 11 train'], ['docs', 'Docs refresh']])
    expect(legend.get('[data-plan="docs"] .bm-timeline-swatch').attributes('style')).toContain('background: #3b82f6')
  })

  it('offers every active plan in the plan filter and keeps a session’s lines tied to the plan it works (critterstack#76)', async () => {
    const run = { at: '2026-12-03T10:00:00Z', kind: 'run', provenance: 'observed', summary: 'CoreTests passed', session: 's-2', agent: 'worker',
      repository: 'JasperFx/marten', plan: null, node: null, link: '/runs/r1', tone: 'passed', progress: null, run: 'r1', plans: ['docs'] }
    const commit = { at: '2026-12-03T09:00:00Z', kind: 'journal', provenance: 'observed', summary: 'committed: x', session: 's-3', agent: 'other',
      repository: null, plan: null, node: null, link: null, tone: null, progress: null, run: null, plans: null }
    answer([lines[0], run, commit])
    config.global.renderStubDefaultSlot = true
    try {
      const page = await render({ plan: 'docs' })

      const options = page.get('[data-testid="filter-plan"]').findAll('el-option-stub')
      expect(options.map((x) => [x.attributes('value'), x.attributes('label')])).toEqual([['net11', '.NET 11 train'], ['docs', 'Docs refresh']])
      const shown = page.findAll('[data-testid="timeline-line"]')
      expect(shown.map((x) => x.attributes('data-kind'))).toEqual(['run'])
      expect(shown[0]!.get('[data-testid="timeline-stripe"]').attributes('href')).toBe('/plans/docs')
    } finally {
      config.global.renderStubDefaultSlot = false
    }
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    const page = await render()
    const indicators = ['.bm-timeline-provenance', '.bm-timeline-outcome', '.bm-timeline-stripe']
    expect(drawn(page, indicators)).toBeGreaterThan(0)
    expect(untipped(page, indicators)).toEqual([])
  })
})
