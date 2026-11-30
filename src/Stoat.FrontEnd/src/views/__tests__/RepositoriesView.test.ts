import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import RepositoriesView from '../RepositoriesView.vue'
import { stepProgress } from '@/lib/repositoryLanes'

/** stoat#74 — the lanes as the server derives them; this pins only what the screen does with them. */
const routerLinkStub = { template: '<a><slot /></a>', props: ['to'] }

function item(node: string, overrides: Record<string, unknown> = {}) {
  return {
    plan: 'train', planColor: '#0ea5e9', node, kind: 'issue', title: `Title ${node}`, status: 'open', ready: false,
    ref: null, claimedBy: null, claimHealth: null, claimSession: null, note: null, steps: null, ...overrides,
  }
}

const lanes = {
  lanes: [
    {
      slug: 'JasperFx/stoat', registered: true,
      agents: [{ sessionId: 's-1', name: 'claude', state: 'running', provenance: 'observed', branch: 'main', intent: null, activity: 'writing specs', lastActivityAt: null, claims: [] }],
      working: [item('build', { claimedBy: 'claude', claimHealth: 'held', claimSession: 's-1', steps: [{ id: 'a', title: 'a', state: 'done', stalled: false }, { id: 'b', title: 'b', state: 'pending', stalled: false }] })],
      ready: [],
      waiting: ['w1', 'w2', 'w3', 'w4', 'w5', 'w6'].map((n) => item(n)),
      done: 3,
      runs: [{ runId: 'r1', suite: 'Stoat.Specs', branch: 'main', verdict: 'failed', passed: 9, failed: 1, startedAt: null, finishedAt: null }],
    },
  ],
  unplaced: [],
}

describe('RepositoriesView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.stubGlobal('fetch', () => Promise.resolve({ ok: true, json: () => Promise.resolve(lanes) } as Response))
  })

  afterEach(() => vi.unstubAllGlobals())

  async function render() {
    const wrapper = mount(RepositoriesView, { global: { stubs: { RouterLink: routerLinkStub } } })
    await flushPromises()
    return wrapper
  }

  it('shows each lane with its agents, work in hand and counts', async () => {
    const page = await render()
    expect(page.find('.bm-lane-slug').text()).toBe('JasperFx/stoat')
    expect(page.find('.bm-lane-counts').text()).toContain('1 in progress')
    expect(page.find('.bm-lane-counts').text()).toContain('3 done')
    expect(page.find('.bm-lane-agent-doing').text()).toBe('writing specs')
    expect(page.find('[data-column="working"] .bm-lane-claim').text()).toContain('1 of 2 steps')
  })

  it('shows the first waiting items and says how many more, until asked', async () => {
    const page = await render()
    expect(page.findAll('[data-column="waiting"] .bm-lane-item')).toHaveLength(4)

    await page.find('.bm-lane-more').trigger('click')
    expect(page.findAll('[data-column="waiting"] .bm-lane-item')).toHaveLength(6)
  })
})

describe('stepProgress', () => {
  it('counts done and skipped steps, and says nothing for a claim with none', () => {
    expect(stepProgress([{ id: 'a', title: 'a', state: 'skipped', stalled: false }, { id: 'b', title: 'b', state: 'running', stalled: false }])).toBe('1 of 2 steps')
    expect(stepProgress(null)).toBeNull()
  })
})
