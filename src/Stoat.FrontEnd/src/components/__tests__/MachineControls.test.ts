import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import MachineControls from '../MachineControls.vue'

/** stoat#236: the claims being worked on the machine, in the top bar on every page. */
describe('MachineControls', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.stubGlobal('fetch', (url: string) => {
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
})
