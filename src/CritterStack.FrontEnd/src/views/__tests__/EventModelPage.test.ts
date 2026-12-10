import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import type { EventModelDescriptor } from '@jasperfx/event-model-vue'
import EventModelPage from '../EventModelPage.vue'
import { useEventModelStore } from '@/stores/event-model-store'
import { useRunsStore } from '@/stores/runs-store'
import { drawn, untipped } from './indicators'

/**
 * The page around the shared renderer (issue #108): descriptor in, slice colouring from run
 * evidence, and the drill-down drawer with the bound scenarios' step results. The renderer's
 * own layout is pinned in @jasperfx/event-model-vue's specs — here we test only the page's
 * wiring of it.
 */
const RUN = '11111111-1111-1111-1111-111111111108'

function descriptor(): EventModelDescriptor {
  return {
    name: 'Wallets',
    slices: [
      {
        name: 'CreditWallet',
        pattern: 'Command',
        elements: [
          {
            id: 'CreditWallet/Command/Wallets.CreditWallet',
            kind: 'Command',
            lane: 'Command',
            label: 'CreditWallet',
            type: { name: 'CreditWallet', fullName: 'Wallets.CreditWallet' },
          },
        ],
        edges: [],
        specifications: [{ identity: 'Wallet/Crediting a wallet', resolvedTypes: [] }],
      },
    ],
  }
}

function seedStores() {
  const model = useEventModelStore()
  model.descriptor = descriptor()
  model.status = 'loaded'

  const runs = useRunsStore()
  runs.handleRunStarted({
    runId: RUN,
    suite: 'Wallets',
    repository: '/repo',
    branch: 'main',
    mode: 'in-process',
    startedAt: '2026-08-24T10:00:00Z',
    totalScenarios: 1,
    tag: null,
  })
  runs.handleScenarioStarted({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    feature: 'Wallet',
    scenario: 'Crediting a wallet',
    attempt: 1,
    at: '2026-08-24T10:00:01Z',
  })
  runs.handleStepStarted({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    stepId: 's1',
    kind: 'When',
    text: 'CreditWallet is received',
  })
  runs.handleStepFinished({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    stepId: 's1',
    status: 'success',
    durationMs: 12,
    errorMessage: null,
  })
  runs.handleScenarioFinished({
    runId: RUN,
    uid: 'Wallet/Crediting a wallet',
    outcome: 'CleanPass',
    attempts: 1,
    durationMs: 40,
    errorMessage: null,
    touchedTypes: [
      { name: 'CreditWallet', fullName: 'Wallets.CreditWallet', assemblyName: 'W' },
      { name: 'WalletSummary', fullName: 'Wallets.WalletSummary', assemblyName: 'W' },
    ],
    at: '2026-08-24T10:00:02Z',
  })
}

// el-drawer teleports its overlay to the body; stubbing the teleport keeps the drawer's
// content inside the wrapper, so assertions never need DOM globals (the vitest tsconfig
// deliberately clears "lib"). ElSelect's popper cannot survive that stubbing (it recursively
// re-renders), and the run picker is not what these cases assert — so it is stubbed out.
//
// A real (memory) router, not a stub: #296 has the page mirror the canvas viewport into the route
// query, and a stubbed `$route` could not tell us whether a link actually round-trips.
let router: Router

async function mountPage(query: Record<string, string> = {}) {
  router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/event-model', name: 'event-model', component: EventModelPage }],
  })
  await router.push({ path: '/event-model', query })
  await router.isReady()

  return mount(EventModelPage, {
    global: {
      plugins: [router],
      stubs: { teleport: true, ElSelect: true, ElOption: true },
    },
  })
}

beforeEach(() => {
  setActivePinia(createPinia())
})

describe('EventModelPage', () => {
  it('renders the descriptor through the shared renderer, coloured by run evidence', async () => {
    seedStores()
    const wrapper = await mountPage()

    const slice = wrapper.find('[data-slice="CreditWallet"]')
    expect(slice.exists()).toBe(true)
    // The bound spec passed cleanly in the seeded run, so the slice reads as passed.
    expect(slice.attributes('data-outcome')).toBe('passed')
  })

  it('clicking the slice opens its bound scenarios with step results and drift', async () => {
    seedStores()
    const wrapper = await mountPage()

    await wrapper.find('.em-slice-name').trigger('click')

    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')
    expect(drilldown.exists()).toBe(true)
    expect(drilldown.text()).toContain('Wallet/Crediting a wallet')
    expect(wrapper.find('[data-testid="spec-verdict"]').text()).toContain('CleanPass')
    expect(drilldown.text()).toContain('CreditWallet is received')
    // WalletSummary was touched but is not declared by the slice — the drift call-out.
    expect(wrapper.find('[data-testid="undeclared-touches"]').text()).toContain('1 touched type(s)')
  })

  it('shows each bound specification as written, with the run folded under it when it ran', async () => {
    seedStores()
    const model = useEventModelStore()
    const slice = model.descriptor!.slices![0]!
    // jasperfx#1300: the model carries the example each spec states; a spec that never ran still reads as one.
    ;(slice.specifications as unknown[]) = [
      {
        identity: 'Wallet/Crediting a wallet',
        resolvedTypes: [],
        body: {
          givenEvents: [{ event: 'WalletOpened', values: { owner: 'Ann' } }],
          act: { kind: 'MessageReceived', subject: 'CreditWallet', values: { amount: 10 } },
          outcomes: [{ kind: 'EventEmitted', subject: 'WalletCredited' }],
        },
      },
      {
        identity: 'Wallet/Crediting a closed wallet',
        resolvedTypes: [],
        rule: 'a closed wallet takes nothing',
        body: {
          status: 'Pending',
          givenEvents: [{ event: 'WalletClosed' }],
          act: { kind: 'MessageReceived', subject: 'CreditWallet' },
          outcomes: [{ kind: 'Refusal', reason: 'the wallet is closed' }],
        },
      },
    ]
    const wrapper = await mountPage()

    await wrapper.find('.em-slice-name').trigger('click')
    const drilldown = wrapper.find('[data-testid="slice-drilldown"]')
    const ran = drilldown.find('[data-spec="Wallet/Crediting a wallet"]')
    const unrun = drilldown.find('[data-spec="Wallet/Crediting a closed wallet"]')

    // As written, for both.
    expect(ran.find('[data-testid="spec-preview"]').text()).toContain('WalletOpened { owner: Ann }')
    expect(ran.find('[data-testid="spec-preview"]').text()).toContain('CreditWallet { amount: 10 } received')
    expect(unrun.find('[data-testid="spec-preview"]').text()).toContain('refused: the wallet is closed')
    expect(unrun.find('[data-testid="spec-preview-rule"]').text()).toContain('a closed wallet takes nothing')

    // The last run's verdict on each, and what the run observed, one click away under the one that ran.
    expect(ran.find('[data-testid="spec-verdict"]').text()).toContain('CleanPass')
    expect(unrun.find('[data-testid="spec-verdict"]').text()).toContain('not run')
    expect(ran.find('[data-testid="spec-as-run"]').text()).toContain('CreditWallet is received')
    expect(unrun.find('[data-testid="spec-as-run"]').exists()).toBe(false)
    expect(ran.find('[data-testid="open-spec"]').exists()).toBe(true)
  })

  it('draws a Query slice and labels it a read, with the roles its pattern rules out', async () => {
    // Wolverine 6.50's read-only GET (jasperfx#1003), here one that appends an event anyway.
    const model = useEventModelStore()
    model.descriptor = {
      name: 'Wallets',
      slices: [
        {
          name: 'GetWallet',
          pattern: 'Query',
          elements: [],
          edges: [],
          specifications: [],
          patternViolations: [
            { origin: 'PatternViolation', role: 'EmittedEvents', text: 'Query slice GetWallet emits WalletRead' },
          ],
        },
      ],
    }
    model.status = 'loaded'
    const wrapper = await mountPage()

    expect(wrapper.find('[data-slice="GetWallet"]').exists()).toBe(true)
    await wrapper.find('.em-slice-name').trigger('click')

    const tag = wrapper.find('[data-testid="slice-pattern"]')
    expect(tag.attributes('data-pattern')).toBe('Query')
    expect(tag.text()).toContain('Query — a read, no state change')
    const violations = wrapper.findAll('[data-testid="pattern-violation"]')
    expect(violations).toHaveLength(1)
    expect(violations[0]!.text()).toContain('emits WalletRead')
  })

  it('says so when nothing has been published', async () => {
    const model = useEventModelStore()
    model.status = 'absent'
    expect((await mountPage()).find('[data-testid="event-model-absent"]').exists()).toBe(true)
  })
})

/**
 * Issue #296 — the viewport in the URL. The renderer reports where the reader is; this page is
 * what decides that "where" belongs in the route query, so a link to a part of a 106-slice model
 * can be pasted into a PR.
 */
// The page coalesces URL writes to one per 100ms (`history.replaceState` is rate-limited by
// browsers and a drag reports every scroll frame), so a discrete action after the canvas's
// mount-time report lands on the trailing edge rather than immediately.
async function settleUrl() {
  await new Promise((resolve) => setTimeout(resolve, 160))
  await flushPromises()
}

describe('EventModelPage — viewport in the URL (#296)', () => {
  it('mirrors zoom, offsets, focus and selection into the route query', async () => {
    seedStores()
    const wrapper = await mountPage()

    // Select the slice, then focus it — the two controls the canvas exposes.
    await wrapper.find('.em-slice-name').trigger('click')
    await wrapper.find('[data-testid="focus-selection"]').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.focus).toBe('slice:CreditWallet')
    expect(router.currentRoute.value.query.sel).toBe('slice:CreditWallet')
    expect(router.currentRoute.value.query.z).toBeDefined()
  })

  it('lands on the same view when that URL is reloaded', async () => {
    seedStores()
    const wrapper = await mountPage({ z: '0.55', x: '400', y: '0', focus: 'slice:CreditWallet' })
    await flushPromises()

    // The focus survived the round trip and is on the canvas, not merely in the query bag.
    expect(wrapper.find('[data-testid="event-model-crumbs"]').text()).toContain('CreditWallet')
    expect(wrapper.find('[data-slice="CreditWallet"]').attributes('data-dimmed')).toBeUndefined()
  })

  it('clears a focus out of the URL rather than leaving its crumb there for ever', async () => {
    seedStores()
    const wrapper = await mountPage({ focus: 'slice:CreditWallet' })
    await flushPromises()

    await wrapper.find('[data-testid="focus-clear"]').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.focus).toBeUndefined()
  })

  it('keeps the behaviour view in the URL, and takes it out again for the implementation view (renderer 0.24.0)', async () => {
    seedStores()
    const wrapper = await mountPage()
    const toggle = () => wrapper.find('[data-testid="implementation-toggle"]')

    // The page starts in the implementation view, the canvas as it always was, and says nothing about it.
    expect(toggle().text()).toBe('Hide implementation')
    await settleUrl()
    expect(router.currentRoute.value.query.view).toBeUndefined()

    await toggle().trigger('click')
    await settleUrl()
    expect(toggle().text()).toBe('Show implementation')
    expect(router.currentRoute.value.query.view).toBe('behaviour')

    await toggle().trigger('click')
    await settleUrl()
    expect(router.currentRoute.value.query.view).toBeUndefined()
  })

  it('opens a link to the behaviour view in the behaviour view', async () => {
    seedStores()
    const wrapper = await mountPage({ view: 'behaviour' })
    await settleUrl()

    expect(wrapper.find('[data-testid="implementation-toggle"]').text()).toBe('Show implementation')
    expect(router.currentRoute.value.query.view).toBe('behaviour')
  })

  it('replaces rather than pushes, so Back does not walk every notch of a zoom', async () => {
    seedStores()
    const wrapper = await mountPage()
    const push = vi.spyOn(router, 'push')

    await wrapper.find('.em-zoom-out').trigger('click')
    await settleUrl()

    expect(router.currentRoute.value.query.z).toBe('0.85')
    expect(push).not.toHaveBeenCalled()
  })

  it('ignores a hand-edited URL rather than landing on a canvas scrolled to NaN', async () => {
    seedStores()
    const wrapper = await mountPage({ z: 'banana', focus: 'lane:Nope' })
    await flushPromises()

    expect(wrapper.find('[data-testid="event-model-crumbs"]').exists()).toBe(false)
    expect(wrapper.find('.em-zoom-level').text()).toBe('100%')
  })

  it('names the shown model, critterstack for its own, and counts only that model’s halves (critterstack#58)', async () => {
    seedStores()
    const model = useEventModelStore()
    model.descriptor = { ...descriptor(), name: 'critterstack' }
    const half = (source: string, name: string) => ({ source, model: name, publishedAt: '2026-12-01T00:00:00Z', slices: 1, merged: name === 'critterstack', stale: null })
    model.halves = [half('default', 'critterstack'), half('CritterStack-Specs', 'critterstack'), half('Wallets-Specs', 'Wallets')]
    vi.spyOn(model, 'loadHalves').mockResolvedValue()
    vi.spyOn(model, 'loadChoices').mockResolvedValue()
    vi.spyOn(model, 'loadWarnings').mockResolvedValue()

    const wrapper = await mountPage()
    await flushPromises()

    expect(wrapper.find('[data-testid="model-name"]').text()).toBe('— critterstack')
    expect(wrapper.find('[data-testid="open-halves"]').text()).toBe('2 halves')
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    seedStores()
    const model = useEventModelStore()
    model.descriptor = { ...descriptor(), name: 'critterstack' }
    model.halves = [{ source: 'default', model: 'critterstack', publishedAt: '2026-12-01T00:00:00Z', slices: 1, merged: true, stale: 'pushed 9 days before the newest half' }]
    vi.spyOn(model, 'loadHalves').mockResolvedValue()
    vi.spyOn(model, 'loadChoices').mockResolvedValue()
    vi.spyOn(model, 'loadWarnings').mockResolvedValue()

    const wrapper = await mountPage()
    await flushPromises()
    const indicators = ['[data-testid="open-halves"]', '[data-testid="open-warnings"]', '[data-testid="half-stale"]']
    expect(drawn(wrapper, indicators)).toBeGreaterThan(0)
    expect(untipped(wrapper, indicators)).toEqual([])
  })
})
