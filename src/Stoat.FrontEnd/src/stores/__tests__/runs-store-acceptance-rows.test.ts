import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import type { EventModelDescriptor } from '@jasperfx/event-model-vue'
import { acceptanceFailingOf, foldRows, groupRows, useRunsStore, visibleScenarios } from '../runs-store'
import { outcomeOf, outcomesFor } from '../event-model-store'
import { gateProgress } from '@/lib/gateProgress'

/**
 * stoat#133 (bobcat#545): a failing Acceptance spec arrives as 'AcceptanceFailing', never 'Failed'.
 * stoat#134 (bobcat#569): each theory row is its own spec and names its method in parentSpecId.
 */
const RUN = '9a1f1a1e-0000-0000-0000-000000000133'
const PARENT = 'Discounts/Discount is applied'
const GOLD = 'Discounts/Discount is applied (amount: 100, tier: Gold)'
const SILVER = 'Discounts/Discount is applied [silver]'

type Store = ReturnType<typeof useRunsStore>

function start(store: Store) {
  store.handleRunStarted({
    runId: RUN,
    suite: 'Shop.Specs',
    repository: '/repo',
    branch: 'main',
    mode: 'in-process',
    startedAt: '2026-10-16T10:00:00Z',
    totalScenarios: 3,
  })
}

function finish(store: Store, uid: string, outcome: string, extra: Record<string, unknown> = {}) {
  store.handleScenarioFinished({ runId: RUN, uid, outcome, attempts: 1, durationMs: 5, errorMessage: null, ...extra })
}

beforeEach(() => setActivePinia(createPinia()))

describe('the Acceptance verdict (stoat#133)', () => {
  it('a failing Acceptance spec is its own status, never failed', () => {
    const store = useRunsStore()
    start(store)
    finish(store, 'Cart/Gift wrap', 'AcceptanceFailing', { lifecycle: 'Acceptance', errorMessage: 'not yet' })

    const scenario = store.runById(RUN)!.scenarios['Cart/Gift wrap']!
    expect(scenario.status).toBe('acceptance-failing')
    expect(scenario.lifecycle).toBe('Acceptance')
  })

  it("the run's count is what run_finished said, else what the board saw, else nothing", () => {
    const store = useRunsStore()
    start(store)
    const run = store.runById(RUN)!
    expect(acceptanceFailingOf(run)).toBeNull()

    finish(store, 'Cart/Gift wrap', 'AcceptanceFailing')
    expect(acceptanceFailingOf(run)).toBe(1)

    store.handleRunFinished({
      runId: RUN, exitCode: 0, passed: 2, failed: 0, passedOnRetry: 0, indeterminate: 0,
      finishedAt: '2026-10-16T10:01:00Z', acceptanceFailing: 3,
    })
    expect(run.counts!.acceptanceFailing).toBe(3)
    expect(run.counts!.failed).toBe(0)
    expect(acceptanceFailingOf(run)).toBe(3)
  })

  it('a running gate counts an acceptance-failing scenario as finished', () => {
    const store = useRunsStore()
    start(store)
    finish(store, 'Cart/Gift wrap', 'AcceptanceFailing')
    expect(gateProgress(store.runById(RUN), null)!.done).toBe(1)
  })

  it('the Event Model never colours an acceptance spec not yet passing as failed', () => {
    const store = useRunsStore()
    start(store)
    finish(store, 'Cart/Gift wrap', 'AcceptanceFailing')
    const model: EventModelDescriptor = {
      name: 'Shop',
      slices: [{ name: 'GiftWrap', elements: [], edges: [], specifications: [{ identity: 'Cart/Gift wrap', resolvedTypes: [] }] }],
    }
    expect(outcomesFor(model, store.runById(RUN)!.scenarios)['Cart/Gift wrap']).toBe('notRun')
  })
})

describe('theory rows under their method (stoat#134)', () => {
  it('a parent is failed when any row failed and green only when every row passed', () => {
    expect(foldRows(['CleanPass', 'Failed', 'PassOnRetry'])).toBe('Failed')
    expect(foldRows(['CleanPass', 'PassOnRetry'])).toBe('PassOnRetry')
    expect(foldRows(['CleanPass', 'CleanPass'])).toBe('CleanPass')
    expect(foldRows(['CleanPass', 'AcceptanceFailing'])).toBe('AcceptanceFailing')
    expect(foldRows(['CleanPass', null])).toBeNull()
  })

  it('rows group under the parent they name, and a row-looking uid with no parent stays its own', () => {
    const store = useRunsStore()
    start(store)
    store.handleScenarioStarted({ runId: RUN, uid: GOLD, feature: 'Discounts', scenario: 'x', attempt: 1, at: '2026-10-16T10:00:01Z', parentSpecId: PARENT })
    finish(store, GOLD, 'CleanPass', { parentSpecId: PARENT })
    finish(store, SILVER, 'Failed', { parentSpecId: PARENT })
    finish(store, 'Discounts/Discount is applied (amount: 1)', 'CleanPass')

    const entries = groupRows(visibleScenarios(store.runById(RUN)!))
    expect(entries.map((e) => (e.kind === 'parent' ? `parent:${e.identity}` : e.scenario.uid))).toEqual([
      `parent:${PARENT}`,
      'Discounts/Discount is applied (amount: 1)',
    ])
    const parent = entries[0]!
    if (parent.kind !== 'parent') throw new Error('expected a parent')
    expect(parent.rows.map((r) => r.uid)).toEqual([GOLD, SILVER])
    expect(parent.outcome).toBe('Failed')
    expect(parent.status).toBe('failed')
  })

  it('the Event Model reads a bound method through its rows rather than as not run', () => {
    const store = useRunsStore()
    start(store)
    finish(store, GOLD, 'CleanPass', { parentSpecId: PARENT })
    finish(store, SILVER, 'CleanPass', { parentSpecId: PARENT })
    const scenarios = store.runById(RUN)!.scenarios
    const model: EventModelDescriptor = {
      name: 'Shop',
      slices: [{ name: 'ApplyDiscount', elements: [], edges: [], specifications: [{ identity: PARENT, resolvedTypes: [] }] }],
    }

    expect(outcomesFor(model, scenarios)[PARENT]).toBe('passed')

    finish(store, SILVER, 'Failed', { parentSpecId: PARENT })
    expect(outcomeOf(scenarios, PARENT)).toBe('Failed')
    expect(outcomesFor(model, scenarios)[PARENT]).toBe('failed')
  })
})
