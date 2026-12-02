import { describe, expect, it } from 'vitest'
import type { RunState } from '@/stores/runs-store'
import { describeProgress, describeSplit, elapsedMs, gateProgress, progressPercent, shortDuration, type GateProgress } from '../gateProgress'

/** A running gate's live count, preferring the store's live run to the server snapshot; and its verdict split. */
function run(overrides: Partial<RunState> = {}): RunState {
  return {
    runId: 'run-1', suite: 'CoreTests', repository: '/code/wolverine', branch: 'main', mode: 'supervised',
    startedAt: '2026-10-14T12:00:00Z', totalScenarios: 120, finished: false, orphaned: false, exitCode: null,
    counts: null, finishedAt: null, lastEventAt: '2026-10-14T12:05:00Z', scenarios: {}, lanes: [], recycles: [],
    faults: [], stalls: [], progress: null, droppedEvents: null,
    ...overrides,
  } as RunState
}

function scenario(uid: string, status: string, attempt = 1) {
  return { uid, feature: 'F', scenario: uid, status, attempt } as never
}

function heartbeat(overrides: Partial<NonNullable<RunState['progress']>> = {}): NonNullable<RunState['progress']> {
  return {
    elapsedMs: 1, completed: 37, total: 120, inFlight: 4, longestRunningUid: null, longestRunningDisplayName: null,
    longestRunningMs: null, peakWorkerRssBytes: null, at: 'x', passed: null, failed: null, retried: null, workersBusy: null,
    ...overrides,
  }
}

function progress(overrides: Partial<GateProgress> = {}): GateProgress {
  return { done: 37, total: 120, stalled: 0, inFlight: 4, passed: null, failed: null, retried: null, workersBusy: null, elapsedMs: null, startedAt: null, ...overrides }
}

describe('gateProgress', () => {
  it('counts the supervisor heartbeat when there is one', () => {
    const live = gateProgress(run({ progress: heartbeat() }), null)
    expect(live).toMatchObject({ done: 37, total: 120, stalled: 0, inFlight: 4 })
  })

  it('drops a total the run has already passed rather than reading 16 / 6 (bobcat#893)', () => {
    expect(gateProgress(run({ progress: heartbeat({ completed: 16, total: 6 }) }), null)).toMatchObject({ done: 16, total: null })
    expect(describeProgress(gateProgress(run({ progress: heartbeat({ completed: 16, total: 6 }) }), null)!)).toContain('16 finished')
  })

  it('carries the heartbeat’s verdict split, busy workers and clock', () => {
    const live = gateProgress(run({ progress: heartbeat({ elapsedMs: 252_000, completed: 143, total: 275, passed: 140, failed: 3, retried: 2, workersBusy: 4 }) }), null)
    expect(live).toMatchObject({ done: 143, total: 275, passed: 140, failed: 3, retried: 2, workersBusy: 4, elapsedMs: 252_000, startedAt: '2026-10-14T12:00:00Z' })
  })

  it('leaves the split unsaid when an older publisher’s heartbeat has none, rather than counting behind its back', () => {
    const live = gateProgress(run({ progress: heartbeat(), scenarios: { a: scenario('a', 'passed') } }), null)
    expect(live).toMatchObject({ done: 37, passed: null, failed: null, retried: null, workersBusy: null })
  })

  it('counts settled scenarios, and colours them, when no heartbeat has arrived', () => {
    const scenarios = {
      a: scenario('a', 'passed'), b: scenario('b', 'running'), c: scenario('c', 'failed'),
      d: scenario('d', 'passed-on-retry', 2), e: scenario('e', 'retry-scheduled', 1),
    }
    const live = gateProgress(run({ scenarios }), null)
    expect(live).toMatchObject({ done: 3, passed: 2, failed: 1, retried: 1, inFlight: 2, workersBusy: null, elapsedMs: null })
  })

  it('counts a stalled test only until it finishes', () => {
    const stalls = [
      { uid: 'a', displayName: 'A', inFlightMs: 90_000, lane: 1, at: 'x' },
      { uid: 'b', displayName: 'B', inFlightMs: 90_000, lane: 2, at: 'x' },
    ]
    const live = gateProgress(run({ stalls, scenarios: { a: scenario('a', 'passed'), b: scenario('b', 'running') } }), null)
    expect(live!.stalled).toBe(1)
  })

  it('shows no count once the run has finished: the verdict speaks then', () => {
    expect(gateProgress(run({ finished: true }), null)).toBeNull()
    expect(gateProgress(run({ orphaned: true }), null)).toBeNull()
  })

  it('falls back to the server snapshot for a run the store has not seen, split included', () => {
    expect(gateProgress(undefined, { runId: 'r', done: 5, total: 9, inFlight: 1, stalled: 2, longest: null }))
      .toEqual(progress({ done: 5, total: 9, stalled: 2, inFlight: 1 }))
    expect(gateProgress(undefined, { runId: 'r', done: 5, total: 9, inFlight: 1, stalled: 0, longest: null, passed: 4, failed: 1, retried: 0, workersBusy: 2, elapsedMs: 9000 }))
      .toMatchObject({ passed: 4, failed: 1, retried: 0, workersBusy: 2, elapsedMs: 9000 })
    expect(gateProgress(undefined, null)).toBeNull()
  })

  it('says it in a few words', () => {
    expect(describeProgress(progress({ done: 37, total: 120, stalled: 2 }))).toBe('37 / 120 · 2 stalled')
    expect(describeProgress(progress({ done: 4, total: null, stalled: 0 }))).toBe('4 finished')
  })

  it('says the split the publisher sent, and only that', () => {
    expect(describeSplit(progress({ passed: 140, failed: 3, retried: 2, workersBusy: 4 }))).toBe('140 passed · 3 failed · 2 retried · 4 workers busy')
    expect(describeSplit(progress({ passed: 10, failed: 0, retried: 0, workersBusy: 1 }))).toBe('10 passed · 0 failed · 1 worker busy')
    expect(describeSplit(progress())).toBe('')
  })

  it('measures the bar and the clock', () => {
    expect(progressPercent(progress({ done: 30, total: 120 }))).toBe(25)
    expect(progressPercent(progress({ total: null }))).toBeNull()
    expect(elapsedMs(progress({ elapsedMs: 5000 }), 0)).toBe(5000)
    expect(elapsedMs(progress({ startedAt: '2026-10-14T12:00:00Z' }), Date.parse('2026-10-14T12:01:30Z'))).toBe(90_000)
    expect(elapsedMs(progress(), 0)).toBeNull()
    expect(shortDuration(7000)).toBe('7s')
    expect(shortDuration(92_000)).toBe('1m 32s')
    expect(shortDuration(3_840_000)).toBe('1h 4m')
  })
})
