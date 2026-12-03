import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import NeedsHumanAlert from '../NeedsHumanAlert.vue'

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
})
