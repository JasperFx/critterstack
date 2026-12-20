import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import RepositoriesView from '../RepositoriesView.vue'
import { statusWords, stepProgress } from '@/lib/repositoryLanes'
import { drawn, untipped } from './indicators'

/** The lanes as the server derives them; this pins only what the screen does with them. */
const routerLinkStub = { template: '<a><slot /></a>', props: ['to'] }

function item(node: string, overrides: Record<string, unknown> = {}) {
  return {
    plan: 'train', planColor: '#0ea5e9', node, kind: 'issue', title: `Title ${node}`, status: 'open', ready: false,
    ref: null, claimedBy: null, claimHealth: null, claimSession: null, note: null, steps: null, ...overrides,
  }
}

let lanes: Record<string, unknown>

const busy = () => ({
  lanes: [
    {
      slug: 'JasperFx/critterstack', registered: true,
      agents: [{ sessionId: 's-1', name: 'claude', state: 'running', provenance: 'observed', branch: 'main', intent: null, activity: 'writing specs', lastActivityAt: null, claims: [] }],
      working: [item('build', { claimedBy: 'claude', claimHealth: 'held', claimSession: 's-1', steps: [{ id: 'a', title: 'a', state: 'done', stalled: false }, { id: 'b', title: 'b', state: 'pending', stalled: false }] })],
      ready: [],
      waiting: ['w1', 'w2', 'w3', 'w4', 'w5', 'w6'].map((n) => item(n)),
      done: 3,
      runs: [{ runId: 'r1', suite: 'CritterStack.Specs', branch: 'main', verdict: 'failed', passed: 9, failed: 1, startedAt: null, finishedAt: null }],
    },
  ],
  unplaced: [],
})

describe('RepositoriesView', () => {
  beforeEach(() => {
    lanes = busy()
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
    expect(page.find('.bm-lane-slug').text()).toBe('JasperFx/critterstack')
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

  it('leaves out an empty section, says registered only where it is true, and draws a lane with nothing as its header (critterstack#55)', async () => {
    ;(lanes.lanes as unknown[]).push({ slug: 'JasperFx/weasel', registered: false, agents: [], working: [], ready: [], merging: [], waiting: [], done: 2, runs: [] })
    const page = await render()

    const critterstack = page.find('[data-slug="JasperFx/critterstack"]')
    expect(critterstack.find('[data-testid="lane-registered"]').exists()).toBe(true)
    expect(critterstack.findAll('[data-column]').map((c) => c.attributes('data-column'))).toEqual(['agents', 'working', 'waiting', 'runs'])
    expect(critterstack.text()).not.toContain('nothing')

    const weasel = page.find('[data-slug="JasperFx/weasel"]')
    expect(weasel.text()).not.toContain('unregistered')
    expect(weasel.find('[data-testid="lane-registered"]').exists()).toBe(false)
    expect(weasel.find('.bm-lane-grid').exists()).toBe(false)
    expect(weasel.find('.bm-lane-counts').text()).toBe('2 done')
  })

  it('leads an item with its title, its id beneath, and puts a dot only between two things (critterstack#74)', async () => {
    const lane = (lanes.lanes as Record<string, unknown>[])[0]!
    lane.waiting = [item('wv-6176-inbox-partitioning-regression', { title: 'Inbox partitioning regression', status: 'waiting' }),
      item('cs-70', { title: 'cs-70', status: '' })]
    const page = await render()

    const [titled, bare] = page.get('[data-column="waiting"]').findAll('.bm-lane-item')
    expect(titled!.get('[data-testid="lane-item-title"]').text()).toBe('Inbox partitioning regression')
    expect(titled!.get('[data-testid="lane-item-id"]').text()).toBe('· wv-6176-inbox-partitioning-regression')
    expect(bare!.find('[data-testid="lane-item-id"]').exists()).toBe(false)
    expect(bare!.get('.bm-lane-muted').text().trim()).toBe('train')
  })

  it('puts an issue whose PR is open under waiting on merge, linked to the PR, and says why a waiting item waits (critterstack#55)', async () => {
    const lane = (lanes.lanes as Record<string, unknown>[])[0]!
    lane.merging = [item('fix', { status: 'pr-open', ready: true, needs: ['merge'], why: 'a PR to review', openPr: { number: 80, url: 'https://github.com/JasperFx/critterstack/pull/80' } })]
    lane.waiting = [item('later', { status: 'unrealized', why: 'waits on fix' })]
    const page = await render()

    const merging = page.find('[data-column="merging"]')
    expect(merging.find('h4').text()).toBe('Waiting on merge')
    expect(merging.find('[data-testid="lane-item-pr"]').text()).toBe('PR #80 open')
    expect(merging.find('[data-testid="lane-item-pr"]').attributes('href')).toBe('https://github.com/JasperFx/critterstack/pull/80')
    // The header counts what waits on a merge too (critterstack#69).
    expect(page.find('[data-testid="lane-merging-count"]').text()).toBe('1 merging')

    const waiting = page.find('[data-column="waiting"]')
    expect(waiting.find('[data-testid="lane-item-status"]').text()).toBe('no issue yet')
    expect(waiting.find('[data-testid="lane-item-why"]').text()).toBe('waits on fix')
  })

  it('tells a lane’s runs apart by framework and tag (critterstack#55)', async () => {
    const lane = (lanes.lanes as Record<string, unknown>[])[0]!
    lane.runs = ['net10.0', 'net11.0'].map((framework, i) => ({
      runId: `r${i}`, suite: 'CoreTests', branch: 'main', verdict: 'passed', passed: 9, failed: 0, startedAt: null, finishedAt: null,
      framework, tag: `train/gate/core/CoreTests.${framework}`,
    }))
    const page = await render()

    const runs = page.findAll('.bm-lane-run')
    expect(runs.map((r) => r.find('[data-testid="lane-run-framework"]').text())).toEqual(['net10.0', 'net11.0'])
    expect(runs[1]!.find('[data-testid="lane-run-tag"]').text()).toBe('train/gate/core/CoreTests.net11.0')
  })

  it('folds a suite’s repeated passing runs into one line, as the Agents page does (critterstack#65)', async () => {
    const lane = (lanes.lanes as Record<string, unknown>[])[0]!
    lane.runs = [0, 1, 2, 3, 4].map((i) => ({
      runId: `r${i}`, suite: 'CritterStack.ProjectedSpecs', branch: 'main', verdict: 'passed', passed: 9, failed: 0, startedAt: null, finishedAt: null, framework: null, tag: null,
    }))
    const page = await render()

    const runs = page.findAll('[data-testid="lane-run"]')
    expect(runs).toHaveLength(1)
    expect(runs[0]!.find('[data-testid="lane-run-count"]').text()).toBe('×5')
    expect(runs[0]!.text()).toContain('last passed')
  })

  it('lists the checks that may be cancelled and lets a person add and take one back (critterstack#44)', async () => {
    ;(lanes.lanes as Record<string, unknown>[])[0]!.mayCancelChecks = ['CIRabbitMQ']
    const calls: { url: string; method: string; person?: string }[] = []
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method ?? 'GET', person: (init?.headers as Record<string, string> | undefined)?.['X-CritterStack-Person'] })
      return Promise.resolve({ ok: true, json: () => Promise.resolve(lanes) } as Response)
    })
    const page = await render()

    expect(page.findAll('[data-test="may-cancel-check"]').map((x) => x.text())).toEqual(['CIRabbitMQ ✕'])

    await page.find('[data-test="may-cancel-input"]').setValue('test (*)')
    await page.find('.bm-lane-may-cancel-add').trigger('submit')
    await flushPromises()
    const added = calls.find((x) => x.method === 'POST')!
    expect(added.url).toContain('/api/repositories/JasperFx/critterstack/may-cancel?')
    expect(new URLSearchParams(added.url.split('?')[1]).get('check')).toBe('test (*)')
    // A person's decision, so the page says it is one (critterstack#79).
    expect(added.person).toBe('critterstack')

    await page.find('[data-test="may-cancel-remove"]').trigger('click')
    await flushPromises()
    expect(calls.some((x) => x.method === 'DELETE' && x.person === 'critterstack' && new URLSearchParams(x.url.split('?')[1]).get('check') === 'CIRabbitMQ')).toBe(true)
  })

  it('lists the checks that may fail and lets a person add and take one back (critterstack#88)', async () => {
    ;(lanes.lanes as Record<string, unknown>[])[0]!.mayFailChecks = ['ready-to-run (*)']
    const calls: { url: string; method: string; person?: string }[] = []
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method ?? 'GET', person: (init?.headers as Record<string, string> | undefined)?.['X-CritterStack-Person'] })
      return Promise.resolve({ ok: true, json: () => Promise.resolve(lanes) } as Response)
    })
    const page = await render()

    expect(page.findAll('[data-test="may-fail-check"]').map((x) => x.text())).toEqual(['ready-to-run (*) ✕'])

    await page.find('[data-test="may-fail-input"]').setValue('docs / build')
    await page.find('.bm-lane-may-fail-add').trigger('submit')
    await flushPromises()
    const added = calls.find((x) => x.method === 'POST')!
    expect(added.url).toContain('/api/repositories/JasperFx/critterstack/may-fail?')
    expect(new URLSearchParams(added.url.split('?')[1]).get('check')).toBe('docs / build')
    // A person's decision, so the page says it is one (critterstack#91).
    expect(added.person).toBe('critterstack')

    await page.find('[data-test="may-fail-remove"]').trigger('click')
    await flushPromises()
    expect(calls.some((x) => x.method === 'DELETE' && x.person === 'critterstack' && x.url.includes('/may-fail?')
      && new URLSearchParams(x.url.split('?')[1]).get('check') === 'ready-to-run (*)')).toBe(true)
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    const page = await render()
    const indicators = ['.bm-state-dot', '.bm-lane-registered', '[data-testid="lane-item-status"]']
    expect(drawn(page, indicators)).toBeGreaterThan(0)
    expect(untipped(page, indicators)).toEqual([])
  })
})

describe('statusWords', () => {
  it('says "no issue yet" for an issue with none, never unrealized', () => {
    expect(statusWords({ kind: 'issue', status: 'unrealized' })).toBe('no issue yet')
    expect(statusWords({ kind: 'issue', status: 'pr-open', openPr: { number: 3, url: 'u' } })).toBe('PR #3 open')
    expect(statusWords({ kind: 'consume', status: 'waiting' })).toBe('waiting')
  })
})

describe('stepProgress', () => {
  it('counts done and skipped steps, and says nothing for a claim with none', () => {
    expect(stepProgress([{ id: 'a', title: 'a', state: 'skipped', stalled: false }, { id: 'b', title: 'b', state: 'running', stalled: false }])).toBe('1 of 2 steps')
    expect(stepProgress(null)).toBeNull()
  })


})
