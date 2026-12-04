import { describe, expect, it } from 'vitest'
import type { GateStepView } from '@/stores/plans-store'
import type { RunState } from '@/stores/runs-store'
import { describeTally, gateLiveText, isGateLive, runCard, runningRun, runningStep, stepDuration, unitCard, stepLimit, stepStateClass, stepStateWord, stepTally, tallyWords } from '../gateSteps'

/** A gate's steps tallied for the card, and a step's run as the zoom view's card reads it. */
function step(id: string, state: string, overrides: Partial<GateStepView> = {}): GateStepView {
  return { id, title: null, run: null, state, exitCode: null, at: null, ...overrides }
}

function run(overrides: Partial<RunState> = {}): RunState {
  return {
    runId: 'run-1', suite: 'CoreTests', repository: '/code/wolverine', branch: 'main', mode: 'supervised',
    startedAt: '2026-10-14T12:00:00Z', totalScenarios: 120, finished: false, orphaned: false, exitCode: null,
    counts: null, finishedAt: null, lastEventAt: '2026-10-14T12:05:00Z', scenarios: {}, lanes: [], recycles: [],
    faults: [], stalls: [], progress: null, droppedEvents: null,
    ...overrides,
  } as RunState
}

describe('stepTally', () => {
  const steps = [step('core', 'passed'), step('postgres', 'running', { runId: 'run-1' }), step('sql', 'failed'), step('docs', 'pending'), step('http', 'mismatch')]

  it('counts each state, with a mismatch as a failure because it does not pass the step', () => {
    expect(stepTally(steps)).toEqual({ total: 5, passed: 1, failed: 2, running: 1, pending: 1 })
    expect(stepTally([])).toBeNull()
    expect(stepTally(null)).toBeNull()
  })

  it('makes a gate live while one of its steps runs', () => {
    expect(isGateLive({ kind: 'test-run-gate', steps })).toBe(true)
    expect(isGateLive({ kind: 'test-run-gate', steps: [step('core', 'passed'), step('docs', 'pending')] })).toBe(false)
    expect(isGateLive({ kind: 'issue', steps })).toBe(false)
    // A gate with no steps has no step to be live on: its own run's bar speaks for it.
    expect(isGateLive({ kind: 'test-run-gate', steps: null })).toBe(false)
  })

  it('says how far through the steps it is while one runs: steps with a verdict, of the total, and the failures', () => {
    expect(gateLiveText(stepTally(steps)!)).toBe('3 of 5 steps, 2 failed')
    expect(gateLiveText({ total: 12, passed: 3, failed: 0, running: 1, pending: 8 })).toBe('3 of 12 steps')
    expect(gateLiveText({ total: 1, passed: 0, failed: 0, running: 1, pending: 0 })).toBe('0 of 1 step')
  })

  it('tallies compactly for the card, in words for the tooltip', () => {
    expect(describeTally(stepTally(steps)!)).toBe('1✓ 2✗ 2○')
    expect(describeTally({ total: 3, passed: 3, failed: 0, running: 0, pending: 0 })).toBe('3✓')
    expect(tallyWords(stepTally(steps)!)).toBe('1 passed, 2 failed, 1 running, 1 pending')
    expect(tallyWords({ total: 3, passed: 2, failed: 0, running: 0, pending: 1 })).toBe('2 passed, 0 failed, 1 pending')
  })

  it('follows the running unit of a step that ran a Bobcat Gate when no step has a run of its own', () => {
    const units = [
      { name: 'CoreTests.net10.0', runId: 'u1', suite: 'CoreTests', state: 'passed', exitCode: 0, at: null },
      { name: 'CoreTests.net9.0', runId: 'u2', suite: 'CoreTests', state: 'running', exitCode: null, at: null },
    ]
    expect(runningRun([step('core', 'passed'), step('postgres', 'running', { units })])!.runId).toBe('u2')
    expect(runningRun([step('core', 'passed')])).toBeNull()
  })

  it('names a unit by project and framework, from the run store or from the server alone', () => {
    const unit = { name: 'CoreTests.net9.0', runId: 'run-1', suite: 'CoreTests', state: 'failed', exitCode: 1, at: null }
    expect(unitCard(unit, undefined).words).toBe('CoreTests.net9.0 failed (exit 1)')
    expect(unitCard(unit, run()).words).toBe('CoreTests.net9.0 running')
    expect(unitCard({ ...unit, state: 'passed', exitCode: 0 }, undefined).outcome).toBe('passed')
  })

  it('finds the step whose Bobcat run is in flight, and only one with a run', () => {
    expect(runningStep(steps)!.id).toBe('postgres')
    expect(runningStep([step('core', 'running')])).toBeNull()
  })

  it('names a state in the zoom view and measures an exec step', () => {
    expect(stepStateWord(step('x', 'mismatch'))).toBe('ran another command')
    expect(stepStateWord(step('x', 'passed'))).toBe('passed')
    expect(stepStateWord(step('x', 'empty'))).toBe('no tests ran: it does not pass the step')
    // A pass on a dirty tree says why it does not count.
    expect(stepStateWord(step('x', 'stale'))).toContain('stale')
    expect(stepTally([step('x', 'stale')])!.pending).toBe(1)
    // A step killed at its declared timeout is still a failure to the verdict, and says which kind.
    expect(stepStateWord(step('x', 'failed', { timedOut: true }))).toBe('timed out')
    expect(stepStateClass(step('x', 'failed', { timedOut: true }))).toBe('timed-out')
    expect(stepStateClass(step('x', 'failed'))).toBe('failed')
    expect(stepTally([step('x', 'failed', { timedOut: true })])!.failed).toBe(1)
    expect(stepLimit(step('x', 'pending', { timeout: '00:20:00' }))).toBe('20m')
    expect(stepLimit(step('x', 'pending', { timeout: '01:30:00' }))).toBe('1h 30m')
    expect(stepLimit(step('x', 'pending', { timeout: '1.02:00:00' }))).toBe('26h')
    expect(stepLimit(step('x', 'pending', { timeout: '00:00:45' }))).toBe('45s')
    expect(stepLimit(step('x', 'pending'))).toBeNull()
    expect(stepDuration(step('x', 'passed', { durationMs: 92_000 }))).toBe('1m 32s')
    expect(stepDuration(step('x', 'pending'))).toBeNull()
  })
})

describe('runCard', () => {
  it('reads a finished run’s verdict, its duration and where it lives on bobcat ui', () => {
    const card = runCard(run({
      finished: true, exitCode: 0, finishedAt: '2026-10-14T12:01:30Z',
      counts: { passed: 118, failed: 0, passedOnRetry: 2, indeterminate: 0, acceptanceFailing: null },
    }))
    expect(card).toMatchObject({ outcome: 'passed', words: 'CoreTests passed (118 clean, 2 on retry)', duration: '1m30s', droppedEvents: null })
    expect(card.href).toBe('/runs/run-1')
  })

  it('reads a failed run, and the events its publisher dropped on the way (bobcat#767)', () => {
    const card = runCard(run({
      finished: true, exitCode: 1, finishedAt: '2026-10-14T12:00:07Z', droppedEvents: 37,
      counts: { passed: 100, failed: 3, passedOnRetry: 0, indeterminate: 1, acceptanceFailing: 2 },
    }))
    expect(card.words).toBe('CoreTests failed (3 failed, 1 indeterminate, exit 1)')
    expect(card.droppedEvents).toBe(37)
  })

  it('reads a running and an orphaned run', () => {
    expect(runCard(run())).toMatchObject({ outcome: 'running', words: 'CoreTests running', duration: null })
    expect(runCard(run({ orphaned: true })).outcome).toBe('orphaned')
  })

  it('never reads a finished run that ran no tests as passed: amber, no tests ran (bobcat#906)', () => {
    const nothing = { passed: 0, failed: 0, passedOnRetry: 0, indeterminate: 0, acceptanceFailing: null }
    expect(runCard(run({ finished: true, exitCode: 0, counts: nothing }))).toMatchObject({ outcome: 'empty', words: 'CoreTests: no tests ran' })
    // Something broke before any test: red says that better than amber.
    expect(runCard(run({ finished: true, exitCode: 1, counts: nothing })).outcome).toBe('failed')
    const unit = { name: 'CoreTests.net10.0', runId: 'u1', suite: 'CoreTests', state: 'empty', exitCode: 0, at: null }
    expect(unitCard(unit, undefined)).toMatchObject({ outcome: 'empty', words: 'CoreTests.net10.0: no tests ran' })
  })
})
