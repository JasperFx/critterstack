import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it } from 'vitest'
import { relayToStore } from '../relayToStore'
import { usePlansStore, type PlanStatus } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'

/**
 * The merge itself: one dispatcher serving both halves of the SPA.
 *
 * The coordination case had NO test before the merge — critterstack's SPA covered its stores and its
 * layout helpers but never its relay — so mis-wiring `plan_status_updated` into the merged
 * switch would have gone unnoticed. These are that missing test plus the one the merge makes
 * newly meaningful: a single batched frame carrying both vocabularies.
 */
const status = (slug: string): PlanStatus => ({
  slug,
  title: 'Proof',
  color: '#2563eb',
  nodes: [],
  ready: [],
  borrowed: [],
})

describe('relayToStore across both halves', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('routes a plan status push to the plans store', () => {
    relayToStore({ type: 'plan_status_updated', data: { slug: 'alpha', status: status('alpha') } })

    expect(usePlansStore().statusOf('alpha')?.title).toBe('Proof')
  })

  it('ignores a plan status push that names no plan', () => {
    relayToStore({ type: 'plan_status_updated', data: { slug: '', status: status('') } })

    expect(Object.keys(usePlansStore().statuses)).toHaveLength(0)
  })

  it('dispatches run events and plan status from ONE batched frame', () => {
    // The outer envelope is ambiguous by construction — both hosts emit a record named
    // BatchedWebSocketPayload — so the frame cannot say which half it came from. This asserts
    // that it does not need to: the inner items carry the discriminator.
    const runId = '11111111-1111-1111-1111-111111111111'
    relayToStore({
      type: 'batched_web_socket_payload',
      data: {
        items: [
          {
            type: 'run_started',
            data: {
              runId,
              suite: 'Merged',
              repository: '/repo',
              branch: 'main',
              mode: 'in-process',
              startedAt: '2026-09-18T10:00:00Z',
              totalScenarios: 1,
            },
          },
          { type: 'plan_status_updated', data: { slug: 'beta', status: status('beta') } },
        ],
      },
    })

    expect(useRunsStore().allRuns.find((r) => r.runId === runId)?.suite).toBe('Merged')
    expect(usePlansStore().statusOf('beta')?.slug).toBe('beta')
  })
})
