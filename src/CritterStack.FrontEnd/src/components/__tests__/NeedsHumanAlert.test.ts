import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import NeedsHumanAlert from '../NeedsHumanAlert.vue'
import { usePlansStore } from '@/stores/plans-store'

const query: Record<string, string> = {}
vi.mock('vue-router', () => ({ useRoute: () => ({ query }), useRouter: () => ({ push: vi.fn() }) }))

enableAutoUnmount(afterEach)

describe('NeedsHumanAlert', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.stubGlobal('fetch', () => Promise.resolve({ ok: true, json: () => Promise.resolve([]) } as Response))
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    delete query.waiting
  })

  it('stays closed on a plain load', async () => {
    const wrapper = mount(NeedsHumanAlert, { global: { stubs: { PersonQueue: true } } })
    await flushPromises()
    expect(wrapper.find('[data-testid="alert-menu"]').exists()).toBe(false)
  })

  it('opens its list when the run console’s ⚑ sent the person here (critterstack#56)', async () => {
    query.waiting = 'open'
    const wrapper = mount(NeedsHumanAlert, { global: { stubs: { PersonQueue: true } } })
    await flushPromises()
    expect(wrapper.find('[data-testid="alert-menu"]').text()).toContain('Nothing is waiting on you.')
  })

  it('shows no count until every plan’s status is in, then the whole count (critterstack#62)', async () => {
    const plans = [{ slug: 'a', valid: true }, { slug: 'b', valid: true }]
    let releaseB: () => void = () => {}
    const statusB = new Promise<void>((resolve) => (releaseB = resolve))
    vi.stubGlobal('fetch', async (url: string) => {
      if (url === '/api/plans') return { ok: true, json: () => Promise.resolve(plans) } as Response
      if (url.includes('/b/')) await statusB
      return { ok: true, status: 200, json: () => Promise.resolve({ slug: url.includes('/a/') ? 'a' : 'b', title: 'x', color: '#123', nodes: [], ready: [] }) } as Response
    })

    const wrapper = mount(NeedsHumanAlert, { global: { stubs: { PersonQueue: true } } })
    await flushPromises()
    expect(usePlansStore().statuses.a).toBeDefined()
    expect(wrapper.find('[data-testid="alert-count"]').exists()).toBe(false)

    releaseB()
    await flushPromises()
    expect(wrapper.find('[data-testid="alert-count"]').text()).toBe('0')
  })

  it('says what the ⚑ count means in its tip (critterstack#68)', async () => {
    const wrapper = mount(NeedsHumanAlert, { global: { stubs: { PersonQueue: true } } })
    await flushPromises()
    expect(wrapper.find('[data-testid="alert-badge"]').element.closest('[data-tip]')?.getAttribute('data-tip')).toBeTruthy()
  })
})
