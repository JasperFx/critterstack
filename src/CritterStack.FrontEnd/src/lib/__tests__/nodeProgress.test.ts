import { describe, expect, it } from 'vitest'
import type { Progress } from '../progress'
import { progressByNode } from '../nodeProgress'

function progress(id: string, overrides: Partial<Progress> = {}): Progress {
  return {
    v: 1, id, name: 'PushGate', state: 'running', session: 's-1', plan: 'outbox', node: 'gate', repository: null, by: 'worker',
    startedAt: '2026-12-03T12:00:00Z', reportedAt: '2026-12-03T12:05:00Z', finishedAt: null, message: null, stalled: false,
    counts: { total: 4, done: 1, running: 1, failed: 0, skipped: 0, queued: 2 }, current: [], steps: [],
    ...overrides,
  }
}

describe('progressByNode (critterstack#51)', () => {
  it('puts the newest running progress of each of this plan’s nodes on its card', () => {
    const byNode = progressByNode([
      progress('older', { reportedAt: '2026-12-03T12:01:00Z' }),
      progress('newer', { reportedAt: '2026-12-03T12:06:00Z' }),
      progress('other-node', { node: 'build' }),
    ], 'outbox')
    expect(byNode.get('gate')!.id).toBe('newer')
    expect(byNode.get('build')!.id).toBe('other-node')
  })

  it('leaves out a finished progress, one tied to no node and one of another plan', () => {
    const byNode = progressByNode([
      progress('done', { state: 'done' }),
      progress('loose', { node: null }),
      progress('elsewhere', { plan: 'inbox' }),
    ], 'outbox')
    expect(byNode.size).toBe(0)
  })
})
