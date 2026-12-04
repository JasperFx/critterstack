import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import PersonQueue from '../PersonQueue.vue'
import type { NeedsHumanItem } from '@/lib/needsHuman'

vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))

/** The ⚑'s list one item at a time, acted on in place, moving on by itself as each clears. */
function item(key: string, overrides: Partial<NeedsHumanItem> = {}): NeedsHumanItem {
  return { reason: 'person', key, title: `Node ${key}`, why: 'ready for you', href: null, to: null, plan: 'p', node: key, color: null, ...overrides }
}

const posted: string[] = []

function stub() {
  posted.length = 0
  vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') posted.push(url)
    return new Response(JSON.stringify({ brief: 'Run `gh workflow enable` for each workflow.' }), { status: 200 })
  })
}

function render(items: NeedsHumanItem[], start: string | null = null) {
  return mount(PersonQueue, {
    props: { open: true, items, start },
    global: { plugins: [ElementPlus], stubs: { teleport: true, 'router-link': true } },
  })
}

describe('PersonQueue', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('starts at the item clicked and says where it is in the queue', async () => {
    stub()
    const queue = render([item('a'), item('b'), item('c')], 'b')
    await flushPromises()

    expect(queue.find('[data-testid="queue-header"]').text()).toContain('Yours to do 2 of 3')
    expect(queue.find('[data-testid="queue-header"]').text()).toContain('p / b')
  })

  it('marks a node of yours done in place, and moves on by itself once it clears', async () => {
    stub()
    localStorage.setItem('critterstack.by', 'jeremy')
    const queue = render([item('a'), item('b')])
    await flushPromises()

    expect(queue.find('[data-testid="queue-approve"]').exists()).toBe(false)
    await queue.find('[data-testid="queue-mark-done"]').trigger('click')
    await flushPromises()
    expect(posted).toEqual(['/api/plans/p/nodes/a/done'])

    // The pushed status clears it from the list: the queue goes to the next one without being asked.
    await queue.setProps({ items: [item('b')] })
    await flushPromises()
    expect(queue.find('[data-testid="queue-header"]').text()).toContain('Yours to do 1 of 1')
    expect(queue.find('[data-testid="queue-header"]').text()).toContain('p / b')
    expect(queue.find('[data-testid="queue-cleared"]').text()).toBe('✓ 1 cleared, 1 left')
  })

  it('shows a node of yours with its brief and marks it done', async () => {
    stub()
    const queue = render([item('ci-on', { reason: 'person', why: 'ready for you' })])
    await flushPromises()

    expect(queue.find('[data-testid="queue-brief"]').text()).toContain('gh workflow enable')
    await queue.find('[data-testid="queue-mark-done"]').trigger('click')
    await flushPromises()
    expect(posted).toEqual(['/api/plans/p/nodes/ci-on/done'])
  })

  it('moves with Next and Previous, and says when nothing else is waiting', async () => {
    stub()
    const queue = render([item('a'), item('b')])
    await flushPromises()

    await queue.find('[data-testid="queue-next"]').trigger('click')
    expect(queue.find('[data-testid="queue-header"]').text()).toContain('p / b')
    await queue.find('[data-testid="queue-previous"]').trigger('click')
    expect(queue.find('[data-testid="queue-header"]').text()).toContain('p / a')

    await queue.setProps({ items: [] })
    await flushPromises()
    expect(queue.find('[data-testid="queue-empty"]').text()).toBe('Nothing else is waiting on you.')
  })
})
