import { describe, expect, it } from 'vitest'
import { bySession, currentShare, progressLine, segments, type Progress } from '@/lib/progress'

/** A progress as the Agents page draws it (critterstack#51): the line, the bar, and each session's own. */
function progress(overrides: Partial<Progress> = {}): Progress {
  return {
    v: 1, id: 'pg', name: 'PushGate', state: 'running', session: 'sess-1', plan: null, node: null, repository: null, by: null,
    startedAt: '2026-12-03T10:00:00Z', reportedAt: '2026-12-03T10:05:00Z', finishedAt: null, message: null, stalled: false,
    counts: { total: 19, done: 5, running: 1, failed: 0, skipped: 1, queued: 12 },
    current: ['explorer'],
    steps: [{ id: 'suites', title: 'Gate suites', state: 'running', steps: [{ id: 'explorer', title: 'EventStoreExplorerTests', state: 'running', done: 37, total: 120 }] }],
    ...overrides,
  }
}

describe('progress', () => {
  it('reads the steps finished out of all, then the running step and its count', () => {
    expect(progressLine(progress())).toBe('PushGate 6/19 · EventStoreExplorerTests 37/120')
    expect(progressLine(progress({ current: [], state: 'failed' }))).toBe('PushGate 6/19 · failed')
  })

  it('cuts the bar into done, running, failed and queued, skipped counting as done', () => {
    expect(segments(progress().counts).map((s) => [s.state, s.count])).toEqual([['done', 6], ['running', 1], ['queued', 12]])
    expect(segments({ total: 0, done: 0, running: 0, failed: 0, skipped: 0, queued: 0 })).toEqual([])
  })

  it('draws the running step’s own bar only when its total is known', () => {
    expect(currentShare(progress())).toBeCloseTo(37 / 120)
    expect(currentShare(progress({ steps: [{ id: 'explorer', title: 'x', state: 'running', done: 3 }] }))).toBeNull()
  })

  it('groups by session and leaves out a progress no session reported', () => {
    expect(Object.keys(bySession([progress(), progress({ id: 'b', session: null })]))).toEqual(['sess-1'])
  })
})
