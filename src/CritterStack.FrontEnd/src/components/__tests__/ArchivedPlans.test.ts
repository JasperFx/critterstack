import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { ElMessageBox } from 'element-plus'
import ArchivedPlans from '../ArchivedPlans.vue'

/**
 * Purging an archived plan. The purge is the one action on the plans page that cannot
 * be undone, so the slug is typed back, and what reaches the server is what was typed.
 */
const archived = [
  { slug: 'old-epic', title: 'Old epic', color: '#2563eb', nodes: 12, archivedAt: '2026-09-07T12:00:00Z', archivedBy: 'critterstack-ui' },
]

describe('ArchivedPlans', () => {
  let requests: { url: string; init?: RequestInit }[]
  let remaining: typeof archived

  beforeEach(() => {
    requests = []
    remaining = [...archived]
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      requests.push({ url, init })
      if (url === '/api/plans/archived') {
        return Promise.resolve({ ok: true, json: () => Promise.resolve(remaining) } as Response)
      }
      remaining = []
      return Promise.resolve({
        ok: true,
        json: () => Promise.resolve({ slug: 'old-epic', exportPath: '/home/me/.critterstack/purged/old-epic.yaml', streamsDeleted: 4 }),
      } as Response)
    })
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('loads nothing until it is opened', async () => {
    mount(ArchivedPlans)
    await flushPromises()
    expect(requests).toHaveLength(0)
  })

  it('lists the archived plans when opened', async () => {
    const view = mount(ArchivedPlans)
    await view.find('.bm-archived-toggle').trigger('click')
    await flushPromises()

    expect(view.findAll('.bm-archived-row')).toHaveLength(1)
    expect(view.text()).toContain('Old epic')
    expect(view.text()).toContain('12 nodes')
  })

  it('asks for the slug typed back and sends what was typed', async () => {
    const prompt = vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: 'old-epic', action: 'confirm' } as never)
    const view = mount(ArchivedPlans)
    await view.find('.bm-archived-toggle').trigger('click')
    await flushPromises()

    await view.find('.bm-archived-purge').trigger('click')
    await flushPromises()

    const [message, , options] = prompt.mock.calls[0]
    expect(message).toContain('Type old-epic to confirm')
    const validator = (options as { inputValidator: (value: string) => true | string }).inputValidator
    expect(validator('old-epi')).not.toBe(true)
    expect(validator('old-epic')).toBe(true)

    const purge = requests.find((r) => r.url === '/api/plans/old-epic/purge')!
    expect(purge.init?.method).toBe('POST')
    expect(JSON.parse(purge.init?.body as string)).toEqual({ confirm: 'old-epic', by: 'critterstack-ui' })
    expect(view.findAll('.bm-archived-row')).toHaveLength(0)
  })

  it('purges nothing when the prompt is dismissed', async () => {
    vi.spyOn(ElMessageBox, 'prompt').mockRejectedValue(new Error('cancel'))
    const view = mount(ArchivedPlans)
    await view.find('.bm-archived-toggle').trigger('click')
    await flushPromises()

    await view.find('.bm-archived-purge').trigger('click')
    await flushPromises()

    expect(requests.some((r) => r.url.endsWith('/purge'))).toBe(false)
    expect(view.findAll('.bm-archived-row')).toHaveLength(1)
  })
})
