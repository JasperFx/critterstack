import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { relayToStore } from '../relayToStore'
import { usePlansStore } from '@/stores/plans-store'

/**
 * critterstack#16: a run tagged for a plan node starting, moving or finishing is pushed as `node_run_activity`, which the plans
 * store keeps as the latest run activity for the node view and the plan's Activity to act on.
 */
describe('node_run_activity', () => {
  beforeEach(() => setActivePinia(createPinia()))

  const run = {
    runId: 'r-1', tag: 'outbox/fix', step: null, unit: null, suite: 'OutboxSpecs', state: 'running', exitCode: null, startedAt: null,
    total: null, finished: 0, passed: null, failed: null, acceptanceFailing: null, progress: null, href: '/runs/r-1',
  }

  it('lands in the plans store', () => {
    relayToStore({ type: 'node_run_activity', data: { plan: 'outbox', node: 'fix', kind: 'run-started', run, at: '2026-11-30T12:00:00Z' } })

    expect(usePlansStore().runActivity).toMatchObject({ plan: 'outbox', node: 'fix', kind: 'run-started' })
  })

  it('ignores one that names no node', () => {
    relayToStore({ type: 'node_run_activity', data: { plan: 'outbox', kind: 'run-started', run } })

    expect(usePlansStore().runActivity).toBeNull()
  })
})
