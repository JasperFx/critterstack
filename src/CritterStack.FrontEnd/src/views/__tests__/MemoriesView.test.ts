import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import ElementPlus from 'element-plus'
import MemoriesView from '../MemoriesView.vue'
import { useMemoriesStore } from '@/stores/memories-store'
import { drawn, untipped } from './indicators'

/**
 * The memories screen against a stubbed wire. What is worth pinning is the screen's
 * own behaviour: the URL is the state, a revision sends only what changed and says who, and a
 * memory an agent changes elsewhere refreshes here.
 */
function summary(id: string, overrides: Record<string, unknown> = {}) {
  return {
    id, title: `Title of ${id}`, kind: 'gotcha', tags: ['codegen'], scope: 'repository/JasperFx/critterstack',
    confidence: 1, immutable: false, archived: false, updatedAt: '2026-10-01T11:00:00Z',
    lastChangedBy: 'agent-a', excerpt: `About ${id}`, ...overrides,
  }
}

let body = '# Why\n\nOnly **Dynamic** observes an invalid chain.'
let posts: { url: string; body: Record<string, unknown> }[]

function stubFetch() {
  posts = []
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') {
      posts.push({ url, body: JSON.parse(String(init.body)) })
      return Promise.resolve({ ok: true, json: () => Promise.resolve({ changed: true }) } as Response)
    }
    const json = (value: unknown) => Promise.resolve({ ok: true, json: () => Promise.resolve(value) } as Response)
    if (url.startsWith('/api/memories/facets')) return json({ scopes: [{ value: 'repository/JasperFx/critterstack', count: 2 }], kinds: [], tags: [{ value: 'codegen', count: 2 }] })
    if (url.startsWith('/api/memories/search')) return json([{ memory: summary('codegen'), rank: 1, matchedBy: ['lexical'] }])
    if (url.startsWith('/api/memories/codegen')) {
      return json({
        summary: summary('codegen'), body, source: 'agent', createdAt: '2026-10-01T10:00:00Z', version: 2,
        links: [{ id: 'other', relationship: 'explains', title: 'The other one', exists: true, archived: false, by: 'a', at: '2026-10-01T10:00:00Z' }],
        linkedFrom: [],
        history: [
          { version: 1, type: 'memory_recorded', by: 'agent-a', at: '2026-10-01T10:00:00Z', data: {} },
          { version: 2, type: 'memory_revised', by: 'jeremy', at: '2026-10-01T11:00:00Z', data: { reason: 'clearer' } },
        ],
      })
    }
    if (url.startsWith('/api/memories')) return json([summary('codegen'), summary('other', { kind: 'convention' })])
    return Promise.resolve({ ok: false, json: () => Promise.resolve({}) } as Response)
  })
}

async function render(path = '/memories') {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/memories/:id?', name: 'memories', component: MemoriesView }],
  })
  await router.push(path)
  const wrapper = mount(MemoriesView, { global: { plugins: [router, ElementPlus] } })
  await flushPromises()
  return { wrapper, router }
}

describe('MemoriesView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    body = '# Why\n\nOnly **Dynamic** observes an invalid chain.'
    stubFetch()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    localStorage.clear()
  })

  it('says what a memory is when the store holds none, archived included (critterstack#57)', async () => {
    vi.stubGlobal('fetch', (url: string) => {
      const json = (value: unknown) => Promise.resolve({ ok: true, json: () => Promise.resolve(value) } as Response)
      if (url.startsWith('/api/memories/facets')) return json({ scopes: [], kinds: [], tags: [] })
      return json([])
    })
    const { wrapper } = await render()

    const none = wrapper.find('[data-testid="memories-none"]')
    expect(none.text()).toContain('record_memory')
    expect(useMemoriesStore().any).toBe(false)
  })

  it('lists every memory when nothing is searched', async () => {
    const { wrapper } = await render()
    expect(wrapper.findAll('.bm-memory-row-title').map((t) => t.text())).toEqual(['Title of codegen', 'Title of other'])
  })

  it('searches from the URL, and says which leg found each hit', async () => {
    const { wrapper } = await render('/memories?q=codegen')
    expect(wrapper.findAll('.bm-memory-row')).toHaveLength(1)
    expect(wrapper.find('.bm-memory-row-meta').text()).toContain('lexical')
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    const { wrapper } = await render('/memories?q=codegen')
    const indicators = ['.bm-memory-matched', '.bm-memory-archived']
    expect(drawn(wrapper, indicators)).toBeGreaterThan(0)
    expect(untipped(wrapper, indicators)).toEqual([])
  })

  it('opens a memory beside the list: its body rendered, its links, its history newest first', async () => {
    const { wrapper } = await render('/memories/codegen')
    expect(wrapper.find('.bm-memory-body h3').text()).toBe('Why')
    expect(wrapper.find('.bm-memory-body strong').text()).toBe('Dynamic')
    expect(wrapper.find('.bm-memory-link').text()).toContain('The other one')
    const history = wrapper.findAll('.bm-memory-history-row').map((r) => r.text())
    expect(history[0]).toContain('revised')
    expect(history[0]).toContain('jeremy')
    expect(history[0]).toContain('clearer')
  })

  it('sends a revision of only what changed, recorded as the name this browser gave', async () => {
    localStorage.setItem('critterstack.by', 'jeremy')
    const { wrapper } = await render('/memories/codegen')
    const vm = wrapper.vm as unknown as { startEdit: () => void; saveEdit: () => Promise<void>; draft: { title: string; reason: string } }

    vm.startEdit()
    vm.draft.title = 'A better title'
    vm.draft.reason = 'searchable'
    await vm.saveEdit()

    expect(posts).toEqual([{ url: '/api/memories/codegen/revise', body: { by: 'jeremy', reason: 'searchable', title: 'A better title' } }])
  })

  it('refreshes the open memory when an agent changes it elsewhere', async () => {
    const { wrapper } = await render('/memories/codegen')
    body = '# Why\n\nRevised over MCP.'

    useMemoriesStore().notify({ memoryId: 'codegen', scope: 'global', change: 'revised', by: 'agent-b', at: '2026-10-01T12:00:00Z' })
    await flushPromises()

    expect(wrapper.find('.bm-memory-body').text()).toContain('Revised over MCP.')
  })
})
