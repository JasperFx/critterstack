import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import { h, type Component } from 'vue'
import NodeCardBody from '../NodeCardBody.vue'
import type { NodeStatus } from '@/stores/plans-store'
import type { GateProgress } from '@/lib/gateProgress'

/**
 * The card's progress parts on their own: what the plan board and the Agents page both draw from one
 * `NodeStatus`. The board's own rendering is pinned whole in PlanViewCards.test.ts; this is the body's contract.
 */
function node(overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id: 'fix', kind: 'issue', title: 'Fix the codegen', status: 'open', ready: false, ref: 'JasperFx/marten#3400', detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null,
    claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    merge: null, plan: 'train', color: '#0ea5e9', unblocks: 0, unblocksPlans: [],
    ...overrides,
  }
}

const progress: GateProgress = {
  done: 30, total: 120, stalled: 0, inFlight: 4, passed: null, failed: null, retried: null, workersBusy: null, elapsedMs: null, startedAt: null,
}

function render(props: Record<string, unknown>, slots: Record<string, () => unknown> = {}) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: { template: '<div />' } },
      { path: '/agents/:sessionId', name: 'agent', component: { template: '<div />' } },
      { path: '/event-model', name: 'event-model', component: { template: '<div />' } },
    ],
  })
  // The body has several roots and no wrapper, so it is mounted inside a card, as the board mounts it.
  return mount({ render: () => h('div', { class: 'bm-node' }, [h(NodeCardBody as Component, props, slots)]) }, { global: { plugins: [router] } })
}

describe('NodeCardBody', () => {
  it('draws its lines straight into the card, with no element of its own around them', () => {
    const card = render({ node: node({ claimedBy: 'claude', claimSession: 'sess-1', detail: 'PR #3401 open' }) }).find('.bm-node')
    expect(card.element.children[0]!.className).toBe('bm-node-head')
    expect(card.findAll(':scope > div').map((d) => d.classes()[0])).toEqual(['bm-node-head', 'bm-node-title', 'bm-node-claim', 'bm-node-detail'])
    expect(card.find('.bm-node-status').text()).toBe('open')
    expect(card.find('.bm-node-agent').text()).toBe('⚑ claude')
    expect(card.find('.bm-node-detail').text()).toBe('PR #3401 open')
  })

  it('draws the running progress tied to the node on one row, and nothing without one (critterstack#51)', () => {
    const work = {
      v: 1, id: 'p-1', name: 'PushGate', state: 'running', session: 's-1', plan: 'train', node: 'fix', repository: null, by: 'worker',
      startedAt: '2026-12-03T12:00:00Z', reportedAt: '2026-12-03T12:05:00Z', finishedAt: null, message: null, stalled: false,
      counts: { total: 4, done: 1, running: 1, failed: 0, skipped: 0, queued: 2 }, current: ['core'],
      steps: [{ id: 'core', title: 'CoreTests', state: 'running', done: 37, total: 120 }],
    }
    const row = render({ node: node(), work }).find('[data-testid="node-progress"]')
    expect(row.find('.bm-node-work-line').text()).toBe('PushGate 1/4 · CoreTests 37/120')
    expect(row.findAll('.bm-node-work-bar > span').map((x) => x.attributes('data-segment'))).toEqual(['done', 'running', 'queued'])
    expect(render({ node: node() }).find('[data-testid="node-progress"]').exists()).toBe(false)
  })

  it('shows the issue\'s observed title for a node whose plan gave it none, with the id still on the card', () => {
    const card = render({ node: node({ id: 'wv-6128', title: 'wv-6128', observedTitle: 'Kafka listener recovers' }) }).find('.bm-node')
    expect(card.find('.bm-node-title').text()).toBe('Kafka listener recovers')
    expect(card.find('[data-testid="node-id"]').text()).toBe('wv-6128')

    const own = render({ node: node() }).find('.bm-node')
    expect(own.find('.bm-node-title').text()).toBe('Fix the codegen')
    expect(own.find('[data-testid="node-id"]').exists()).toBe(false)
  })

  it('puts the page controls at the end of the head line and the end of the card', () => {
    const card = render({ node: node() }, {
      head: () => h('button', { class: 'page-edit' }, '✎'),
      controls: () => h('div', { class: 'page-links' }, 'links'),
    }).find('.bm-node')
    expect(card.find('.bm-node-head').element.lastElementChild!.className).toBe('page-edit')
    expect(card.element.lastElementChild!.className).toBe('page-links')
  })

  it('says a supervisor\'s asserted fact on the card, and a sweep\'s contradiction of one', () => {
    const card = render({
      node: node({
        status: 'done',
        asserted: [
          { kind: 'pr-merged', subject: 'JasperFx/marten#3401', by: 'lead', at: '2026-11-30T14:00:00Z', state: 'pending' },
          { kind: 'issue-closed', subject: 'JasperFx/marten#3400', by: 'lead', at: '2026-11-30T14:00:00Z', state: 'contradicted',
            judgedAt: '2026-11-30T14:01:00Z', detail: 'the sweep saw it open' },
        ],
      }),
    }).find('.bm-node')
    const chips = card.findAll('[data-testid="asserted"]')
    expect(chips.map((x) => x.text())).toEqual(['≈ #3401 merged', '✗ #3400 closed?'])
    expect(chips[1]!.classes()).toContain('is-contradicted')
    expect(chips[1]!.attributes('title')).toContain('the sweep saw it open')
    expect(render({ node: node() }).findAll('[data-testid="asserted"]')).toHaveLength(0)
  })

  it('titles a card with its own title', () => {
    const plain = render({ node: node() })
    expect(plain.find('.bm-node-title').attributes('title')).toBe('Fix the codegen')
  })

  it('hands a click on ? answer to the page, with the node', async () => {
    const asked = node({ claimedBy: 'codex', question: { id: 'q1', text: 'Which schema?', options: [], agent: 'codex', session: null, askedAt: '2026-11-12T08:00:00Z' } })
    const wrapper = render({ node: asked })
    await wrapper.find('.bm-node-question').trigger('click')
    expect(wrapper.findComponent(NodeCardBody).emitted('answer')).toEqual([[asked]])
  })

  it('shows a launch hold where it would say ready, and ready without one', () => {
    const ready = node({ ready: true, launch: { reason: 'next', detail: 'ready, nothing holds it' } })
    expect(render({ node: ready }).find('.bm-node-ready').text()).toBe('ready')
    const held = render({ node: ready, hold: { kind: 'paused', label: 'machine reserved', title: 'the machine is reserved for stress/stress' } })
    expect(held.find('[data-testid="launch-hold"]').classes()).toContain('is-held-paused')
    expect(held.find('[data-testid="launch-hold"]').text()).toBe('machine reserved')
  })

  it('draws a running gate from the live count it is handed, and never derives one itself', () => {
    const gate = node({ kind: 'test-run-gate', status: 'running', steps: [{ id: 'core', title: null, run: 'dotnet test', state: 'running', exitCode: null, at: null }] })
    expect(render({ node: gate }).find('.bm-node-progress').exists()).toBe(false)
    const live = render({ node: gate, progress })
    expect(live.find('.bm-node-progress-bar > span').attributes('style')).toContain('width: 25%')
    expect(live.find('[data-testid="gate-live"]').exists()).toBe(true)
    expect(live.find('.bm-node-detail').classes()).toContain('is-short')
  })

  it('names the owning plan of a borrowed node', () => {
    expect(render({ node: node({ plan: 'jasperfx' }), borrowed: true }).find('.bm-node-owner').text()).toBe('jasperfx /')
    expect(render({ node: node({ plan: 'jasperfx' }) }).find('.bm-node-owner').exists()).toBe(false)
  })
})
