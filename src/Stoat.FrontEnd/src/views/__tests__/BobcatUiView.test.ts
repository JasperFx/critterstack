import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import BobcatUiView from '../BobcatUiView.vue'

/** stoat#128: Stoat's old run routes are one page linking to the same path on `bobcat ui`. */
let current = { name: 'run', fullPath: '/runs/run-9' }
vi.mock('vue-router', () => ({ useRoute: () => current }))

describe('BobcatUiView', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('links a run to the same run on bobcat ui', async () => {
    vi.stubGlobal('fetch', () => Promise.resolve({ type: 'opaque' }))
    current = { name: 'run', fullPath: '/runs/run-9' }
    const wrapper = mount(BobcatUiView)
    await flushPromises()

    expect(wrapper.find('[data-testid="bobcat-ui-target"]').attributes('href')).toBe('http://localhost:5525/runs/run-9')
    expect(wrapper.text()).toContain('This run')
    expect(wrapper.find('[data-testid="bobcat-ui-down"]').exists()).toBe(false)
  })

  it('says how to start bobcat ui when nothing answers', async () => {
    vi.stubGlobal('fetch', () => Promise.reject(new TypeError('Failed to fetch')))
    current = { name: 'runs', fullPath: '/runs' }
    const wrapper = mount(BobcatUiView)
    await flushPromises()

    expect(wrapper.text()).toContain('The run board')
    expect(wrapper.find('[data-testid="bobcat-ui-down"]').text()).toContain('bobcat ui')
  })
})
