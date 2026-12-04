import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import TimelineView from '../TimelineView.vue'

/** The Timeline page (critterstack#52): lines newest first, each naming agent, repository and node, filtered from the URL. */
enableAutoUnmount(afterEach)

const lines = [
  { at: '2026-12-03T10:05:00Z', kind: 'progress', provenance: 'asserted', summary: 'PushGate: CoreTests done', session: 's-1', agent: 'net11-lead',
    repository: 'JasperFx/wolverine', plan: 'net11', node: 'gate', link: null, tone: 'passed', progress: 'pg', run: null },
  { at: '2026-12-03T10:00:00Z', kind: 'run', provenance: 'observed', summary: 'CoreTests passed', session: 's-2', agent: 'worker',
    repository: 'JasperFx/marten', plan: null, node: null, link: '/runs/r1', tone: 'passed', progress: null, run: 'r1' },
]

async function render(query: Record<string, string> = {}) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/timeline', name: 'timeline', component: TimelineView },
      { path: '/agents/:sessionId', name: 'agent', component: { template: '<div />' } },
      { path: '/plans/:slug/nodes/:nodeId', name: 'plan-node', component: { template: '<div />' } },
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
    vi.stubGlobal('fetch', (url: string) =>
      Promise.resolve({ ok: true, json: () => Promise.resolve(url.startsWith('/api/timeline') ? lines : []) } as Response))
  })

  afterEach(() => vi.unstubAllGlobals())

  it('lists every line newest first, saying whose word it is and where it belongs', async () => {
    const page = await render()

    const shown = page.findAll('[data-testid="timeline-line"]')
    expect(shown.map((x) => x.attributes('data-kind'))).toEqual(['progress', 'run'])
    expect(shown[0]!.find('.bm-timeline-provenance').attributes('data-provenance')).toBe('asserted')
    expect(shown[0]!.text()).toContain('net11-lead')
    expect(shown[0]!.text()).toContain('net11/gate')
    expect(shown[1]!.find('a').attributes('href')).toBe('/runs/r1')
  })

  it('keeps only what the URL filters for', async () => {
    const page = await render({ kind: 'run' })
    expect(page.findAll('[data-testid="timeline-line"]').map((x) => x.attributes('data-kind'))).toEqual(['run'])
  })
})
