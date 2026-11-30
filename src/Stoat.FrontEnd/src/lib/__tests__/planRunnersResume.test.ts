import { describe, expect, it } from 'vitest'
import { behindLine, resumeFor, type PlanRunner } from '@/lib/planRunners'

/** stoat#113: the way back into the agent a runner last ran on a node, read off its callouts. */
function runner(overrides: Partial<PlanRunner> = {}): PlanRunner {
  return {
    runnerId: 'outbox-1', plan: 'outbox', projectDir: '/code/x', repository: null, host: 'box', pid: 1, state: 'running',
    connected: true, registeredAt: 'x', lastSeenAt: 'x', running: [], detail: null, commands: [],
    callouts: [
      { kind: 'give-up', node: 'core-mode', detail: 'given up', at: 'x', resume: { session: 's-1', worktree: '/code/x-core-mode', command: 'cd /code/x-core-mode && claude --resume s-1' } },
      { kind: 'go-ahead', node: 'design', detail: 'waiting', at: 'x', resume: null },
    ],
    ...overrides,
  }
}

describe('resumeFor', () => {
  it('is the resume a callout about the node carries', () => {
    expect(resumeFor(runner(), 'core-mode')?.command).toBe('cd /code/x-core-mode && claude --resume s-1')
  })

  it('is nothing for a node with no resume, no callout, or no runner', () => {
    expect(resumeFor(runner(), 'design')).toBeNull()
    expect(resumeFor(runner(), 'marten')).toBeNull()
    expect(resumeFor(null, 'core-mode')).toBeNull()
  })

  it('is nothing from a runner that is gone', () => {
    expect(resumeFor(runner({ connected: false }), 'core-mode')).toBeNull()
  })
})

describe('behindLine (stoat#118)', () => {
  const drift = (behind: number, conflicts: string[] = []) => ({ base: 'origin/main', behind, conflicts, commits: [] })

  it('says how far behind a base that would merge cleanly is', () => {
    expect(behindLine(runner({ base: drift(3) }))).toBe('3 commits behind origin/main, merges cleanly')
    expect(behindLine(runner({ base: drift(1) }))).toBe('1 commit behind origin/main, merges cleanly')
  })

  it('says nothing when not behind, when it conflicts (that is a callout), or for a runner that is gone', () => {
    expect(behindLine(runner({ base: drift(0) }))).toBeNull()
    expect(behindLine(runner({ base: drift(2, ['src/IEndpointPolicy.cs']) }))).toBeNull()
    expect(behindLine(runner({ base: drift(3), connected: false }))).toBeNull()
    expect(behindLine(runner({ base: null }))).toBeNull()
  })
})
