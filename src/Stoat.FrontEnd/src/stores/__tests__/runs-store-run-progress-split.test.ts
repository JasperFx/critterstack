import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useRunsStore } from '../runs-store'

/**
 * stoat#157 — the fields bobcat#767 adds: run_progress's verdict split and busy workers, run_finished's
 * dropped-event count. Null from an older publisher, never zero.
 */
const RUN = '9a1f1a1e-0000-0000-0000-000000000157'

function start(store: ReturnType<typeof useRunsStore>) {
  store.handleRunStarted({ runId: RUN, suite: 'CoreTests', repository: '/repo', branch: 'main', mode: 'supervised', startedAt: '2026-10-22T10:00:00Z', totalScenarios: 275 })
}

describe('runs-store run_progress split', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('keeps the split and the busy workers the supervisor sends', () => {
    const store = useRunsStore()
    start(store)
    store.handleRunProgress({
      runId: RUN, elapsedMs: 252_000, completed: 143, total: 275, inFlight: 4, longestRunningUid: 'Orders/a', longestRunningDisplayName: 'Orders / a',
      longestRunningMs: 94_000, peakWorkerRssBytes: null, at: '2026-10-22T10:04:12Z', passed: 140, failed: 3, retried: 2, workersBusy: 4,
    })

    expect(store.runById(RUN)!.progress).toMatchObject({ completed: 143, passed: 140, failed: 3, retried: 2, workersBusy: 4 })
  })

  it('reads an older publisher’s heartbeat as a count with no split', () => {
    const store = useRunsStore()
    start(store)
    store.handleRunProgress({
      runId: RUN, elapsedMs: 1000, completed: 10, total: 275, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
      longestRunningMs: null, peakWorkerRssBytes: null, at: '2026-10-22T10:00:01Z',
    })

    expect(store.runById(RUN)!.progress).toMatchObject({ completed: 10, passed: null, failed: null, retried: null, workersBusy: null })
  })

  it('keeps the dropped-event count run_finished reports, and null when it reports none', () => {
    const store = useRunsStore()
    start(store)
    expect(store.runById(RUN)!.droppedEvents).toBeNull()

    store.handleRunFinished({ runId: RUN, exitCode: 1, passed: 270, failed: 5, passedOnRetry: 2, indeterminate: 0, finishedAt: '2026-10-22T10:06:00Z', droppedEvents: 37 })
    expect(store.runById(RUN)!.droppedEvents).toBe(37)

    store.handleRunFinished({ runId: RUN, exitCode: 0, passed: 275, failed: 0, passedOnRetry: 0, indeterminate: 0, finishedAt: '2026-10-22T10:06:00Z' })
    expect(store.runById(RUN)!.droppedEvents).toBeNull()
  })
})
