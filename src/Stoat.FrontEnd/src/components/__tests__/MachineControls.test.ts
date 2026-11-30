import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { ElMessageBox } from 'element-plus'
import MachineControls from '../MachineControls.vue'
import { usePlansStore, type PlanStatus, type SessionLimit } from '@/stores/plans-store'

/** stoat#236: the machine's hold and its running agents, in the top bar on every page, not on one plan's header. */
describe('MachineControls', () => {
  let requests: { url: string; method: string; body?: unknown }[]

  const machine = (over: Partial<SessionLimit> = {}): SessionLimit => ({
    scope: 'machine', limit: 2, inUse: 1, by: 'jeremy', at: '2026-11-06T12:00:00Z', full: false, sentence: '', ...over,
  })

  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.setItem('stoat.by', 'jeremy')
    requests = []
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      requests.push({ url, method: init?.method ?? 'GET', body: init?.body ? JSON.parse(String(init.body)) : undefined })
      const live = '2999-01-01T00:00:00Z'
      const body = url === '/api/agents'
        ? {
            // Two Claude sessions running, one idle; only one claim is being worked (stoat#238).
            sessions: [
              { state: 'running', claims: [{ plan: 'train', node: 'wv-gate', health: 'held', expiresAt: live }] },
              { state: 'running', claims: [] },
              { state: 'idle', claims: [{ plan: 'train', node: 'pc-gate', health: 'stalled', expiresAt: live }] },
            ],
            unlinkedClaims: [],
          }
        : {}
      return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(body) } as Response)
    })
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('counts the claims being worked, never the Claude sessions, which it leaves to the tooltip (stoat#238)', async () => {
    const page = mount(MachineControls)
    await flushPromises()

    // stoat#239: the number alone in the bar, and what it counts in the tooltip.
    expect(page.get('[data-testid="running-agents"]').text()).toBe('⟳ 1')
    expect(page.get('[data-testid="running-agents"]').attributes('title')).toContain('1 claim being worked across active plans')
    expect(page.get('[data-testid="running-agents"]').attributes('title')).toContain('3 Claude sessions on this machine, 2 running')
  })

  it('holds the machine with a reason, and says it is held', async () => {
    vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: 'docker is down', action: 'confirm' } as never)
    const page = mount(MachineControls)
    await flushPromises()

    const hold = page.get('[data-testid="machine-hold"]')
    expect(hold.attributes('aria-pressed')).toBe('false')
    await hold.trigger('click')
    await flushPromises()

    expect(requests.filter((x) => x.url === '/api/plans/limits')).toEqual([
      { url: '/api/plans/limits', method: 'PUT', body: { repository: null, limit: 0, reason: 'docker is down', by: 'jeremy' } },
    ])

    usePlansStore().applyStatus('train', { slug: 'train', limits: [machine({ limit: 0, previous: 2 })] } as unknown as PlanStatus)
    await flushPromises()
    expect(page.get('[data-testid="machine-hold"]').attributes('aria-pressed')).toBe('true')
    expect(page.get('[data-testid="machine-hold"]').text()).toContain('Held')
  })

  it('releases a held machine to the limit it had before', async () => {
    const page = mount(MachineControls)
    usePlansStore().applyStatus('train', { slug: 'train', limits: [machine({ limit: 0, previous: 2 })] } as unknown as PlanStatus)
    await flushPromises()

    await page.get('[data-testid="machine-hold"]').trigger('click')
    await flushPromises()

    expect(requests.filter((x) => x.url === '/api/plans/limits')).toEqual([
      { url: '/api/plans/limits', method: 'PUT', body: { repository: null, release: true, by: 'jeremy' } },
    ])
  })

  it('shows the machine limit as its use, and sets a new one', async () => {
    const page = mount(MachineControls)
    usePlansStore().applyStatus('train', { slug: 'train', limits: [machine()] } as unknown as PlanStatus)
    await flushPromises()

    expect(page.get('[data-testid="machine-limit"]').text()).toBe('1 of 2')
    await page.get('[data-testid="machine-limit"]').trigger('click')
    await page.get('[data-testid="machine-limit-input"]').setValue(3)
    await page.get('[data-testid="machine-limit-save"]').trigger('click')
    await flushPromises()

    expect(requests.filter((x) => x.url === '/api/plans/limits')).toEqual([
      { url: '/api/plans/limits', method: 'PUT', body: { repository: null, limit: 3, by: 'jeremy' } },
    ])
  })
})
