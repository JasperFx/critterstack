import type { FailingTest, GateStepView, GateUnitView, NodeStatus } from '@/stores/plans-store'
import type { RunState } from '@/stores/runs-store'
import { consoleHref } from '@/lib/runConsole'
import { specHref } from '@/lib/specLinks'
import { shortDuration } from '@/lib/gateProgress'
import { formatDuration } from '@/composables/time'
import { EMPTY_VERDICT, NOTHING_RAN, ranNothing } from '@/lib/runVerdict'

/**
 * A test-run gate's declared steps, tallied: what the card says in a few characters while
 * the zoom view lists them. A step's state is the server's word (GateEvidence.StepsAgainst): pending,
 * running, passed, failed, or mismatch (it passed, under another command than declared),
 * which is a failure to the tally because it does not pass the step.
 */
export interface StepTally {
  total: number
  passed: number
  failed: number
  running: number
  pending: number
}

export function stepTally(steps: GateStepView[] | null | undefined): StepTally | null {
  if (!steps?.length) return null
  const tally = { total: steps.length, passed: 0, failed: 0, running: 0, pending: 0 }
  for (const step of steps) {
    if (step.state === 'passed') tally.passed++
    else if (step.state === 'failed' || step.state === 'mismatch') tally.failed++
    else if (step.state === 'running') tally.running++
    else tally.pending++
  }
  return tally
}

/** A gate with steps and one of them running: the card shows its in-progress widget instead of the state pill. */
export function isGateLive(node: Pick<NodeStatus, 'kind' | 'steps'>): boolean {
  return node.kind === 'test-run-gate' && (stepTally(node.steps)?.running ?? 0) > 0
}

/** "3 of 12 steps, 1 failed": how many steps have a verdict, and the failures among them, while one is running. */
export function gateLiveText(tally: StepTally): string {
  const done = tally.passed + tally.failed
  return `${done} of ${tally.total} step${tally.total === 1 ? '' : 's'}${tally.failed > 0 ? `, ${tally.failed} failed` : ''}`
}

/** "4✓ 1✗ 7○": the tally at the card's size. Parts that are zero are left out. */
export function describeTally(tally: StepTally): string {
  const parts: string[] = []
  if (tally.passed > 0) parts.push(`${tally.passed}✓`)
  if (tally.failed > 0) parts.push(`${tally.failed}✗`)
  if (tally.pending + tally.running > 0) parts.push(`${tally.pending + tally.running}○`)
  return parts.join(' ')
}

/** The CSS state of a step: `timed-out` for a failure killed at its timeout, else the server's state. */
export function stepStateClass(step: Pick<GateStepView, 'state' | 'timedOut'>): string {
  return step.state === 'failed' && step.timedOut ? 'timed-out' : step.state
}

/** "4 passed, 1 failed, 7 pending": the tally in words, for the tooltip. */
export function tallyWords(tally: StepTally): string {
  const parts = [`${tally.passed} passed`, `${tally.failed} failed`]
  if (tally.running > 0) parts.push(`${tally.running} running`)
  parts.push(`${tally.pending} pending`)
  return parts.join(', ')
}

/** The step whose Bobcat run is in flight, when there is one: the card's bar follows it. */
export function runningStep(steps: GateStepView[] | null | undefined): GateStepView | null {
  return steps?.find((s) => s.state === 'running' && !!s.runId) ?? null
}

/**
 * The Bobcat run the card's bar follows while a gate with steps runs: the running step's own run, or the first running
 * unit of a step that ran a Bobcat Gate, with the server's snapshot of its count. Null when none is in flight.
 */
export function runningRun(steps: GateStepView[] | null | undefined): { runId: string; progress: GateStepView['progress'] } | null {
  const step = runningStep(steps)
  if (step?.runId) return { runId: step.runId, progress: step.progress }
  for (const s of steps ?? []) {
    const unit = s.state === 'running' ? s.units?.find((u) => u.state === 'running') : undefined
    if (unit) return { runId: unit.runId, progress: unit.progress }
  }
  return null
}

/**
 * One unit's card in the zoom view: the run store's live copy when it has the run, else the server's word for
 * it, so a page opened after the run left the store still lists every unit. The unit's name leads, since one Gate's units
 * share a suite name across frameworks.
 */
export function unitCard(unit: GateUnitView, run: RunState | undefined): RunCard {
  const label = unit.name ?? unit.suite
  if (run) {
    const card = runCard(run)
    return { ...card, words: card.words.startsWith(run.suite) ? `${label}${card.words.slice(run.suite.length)}` : `${label}: ${card.words}` }
  }
  const outcome: RunCard['outcome'] =
    unit.state === 'running' ? 'running' : unit.state === 'passed' ? 'passed' : unit.state === EMPTY_VERDICT ? 'empty' : 'failed'
  return {
    runId: unit.runId,
    suite: unit.suite,
    outcome,
    words: outcome === 'failed'
      ? `${label} failed${unit.exitCode !== null ? ` (exit ${unit.exitCode})` : ''}`
      : outcome === 'empty' ? `${label}: ${NOTHING_RAN}` : `${label} ${outcome}`,
    duration: null,
    href: consoleHref(`/runs/${unit.runId}`),
    droppedEvents: null,
  }
}

/** What a step's state is called in the zoom view: a failure killed at its declared timeout says so. */
export function stepStateWord(step: Pick<GateStepView, 'state' | 'timedOut'>): string {
  if (step.state === 'failed' && step.timedOut) return 'timed out'
  if (step.state === 'stale') return 'stale: passed on a tree with uncommitted changes, which does not count'
  if (step.state === EMPTY_VERDICT) return `${NOTHING_RAN}: it does not pass the step`
  return step.state === 'mismatch' ? 'ran another command' : step.state
}

/** A step's declared timeout as the wire carries it (`00:20:00`, `1.02:00:00`), said shortly: `20m`, `1h 30m`, `26h`. */
export function stepLimit(step: Pick<GateStepView, 'timeout'>): string | null {
  const match = step.timeout?.match(/^(?:(\d+)\.)?(\d+):(\d+):(\d+)/)
  if (!match) return step.timeout ?? null
  const hours = Number(match[1] ?? 0) * 24 + Number(match[2])
  const minutes = Number(match[3])
  const seconds = Number(match[4])
  const parts: string[] = []
  if (hours) parts.push(`${hours}h`)
  if (minutes) parts.push(`${minutes}m`)
  if (seconds || parts.length === 0) parts.push(`${seconds}s`)
  return parts.join(' ')
}

/** `7s`, `1m 32s`: a finished exec step's duration, from the server's milliseconds. */
export function stepDuration(step: Pick<GateStepView, 'durationMs'>): string | null {
  return step.durationMs === null || step.durationMs === undefined ? null : shortDuration(step.durationMs)
}

/** One Bobcat run as the zoom view's run card reads it, from the run store's live copy. */
export interface RunCard {
  runId: string
  suite: string
  /** `empty`: it finished and ran no tests (bobcat#906), amber, never green. */
  outcome: 'running' | 'passed' | 'failed' | 'orphaned' | 'empty'
  /** "CoreTests passed (118 clean, 2 on retry)". */
  words: string
  /** How long it took, once it has both stamps; null while running. */
  duration: string | null
  /** The run on `bobcat ui`. */
  href: string
  /** Events the publisher dropped (bobcat#767): the per-test detail under this run is incomplete. */
  droppedEvents: number | null
}

export function runCard(run: RunState): RunCard {
  const counts = run.counts
  let outcome: RunCard['outcome']
  let words: string
  if (run.orphaned) {
    outcome = 'orphaned'
    words = `${run.suite} orphaned — its publisher stopped without finishing`
  } else if (!run.finished) {
    outcome = 'running'
    words = `${run.suite} running`
  } else if (run.exitCode === 0 && ranNothing(run)) {
    outcome = 'empty'
    words = `${run.suite}: ${NOTHING_RAN}`
  } else if (run.exitCode === 0) {
    outcome = 'passed'
    const parts = [`${counts?.passed ?? 0} clean`]
    if (counts?.passedOnRetry) parts.push(`${counts.passedOnRetry} on retry`)
    if (counts?.acceptanceFailing) parts.push(`acceptance: failing ${counts.acceptanceFailing}`)
    words = `${run.suite} passed (${parts.join(', ')})`
  } else {
    outcome = 'failed'
    const parts = [`${counts?.failed ?? 0} failed`]
    if (counts?.indeterminate) parts.push(`${counts.indeterminate} indeterminate`)
    parts.push(`exit ${run.exitCode ?? '?'}`)
    words = `${run.suite} failed (${parts.join(', ')})`
  }
  return {
    runId: run.runId,
    suite: run.suite,
    outcome,
    words,
    duration: formatDuration(run.startedAt, run.finishedAt),
    href: consoleHref(`/runs/${run.runId}`),
    droppedEvents: run.droppedEvents ?? null,
  }
}

type FailureFacts = Pick<GateStepView, 'failure' | 'failedTests'>

/**
 * What a red step's chip adds after its id: `build ✕` (drawn hatched), `tests ✕ 12`, `timeout ✕`, `gone ✕`. Null for a
 * step that is not red, a mismatch (its chip is already dashed) or one nothing says the kind of. Description only: the server decided
 * the step's state without it.
 */
export function failureChip(x: FailureFacts): string | null {
  switch (x.failure) {
    case 'build':
      return 'build ✕'
    case 'tests':
      return x.failedTests ? `tests ✕ ${x.failedTests}` : 'tests ✕'
    case 'timeout':
      return 'timeout ✕'
    case 'abandoned':
      return 'gone ✕'
    default:
      return null
  }
}

/** The kind of red in words, for a tooltip and the zoom. */
export function failureWords(x: FailureFacts): string | null {
  switch (x.failure) {
    case 'build':
      return 'the build failed: no test result arrived'
    case 'tests':
      return x.failedTests ? `${x.failedTests} test${x.failedTests === 1 ? '' : 's'} failed` : 'tests failed'
    case 'timeout':
      return 'killed at its timeout'
    case 'mismatch':
      return 'passed under another command than it declares'
    case 'abandoned':
      return 'never finished: its process is gone'
    default:
      return null
  }
}

/**
 * One failing test as a line: its name, then the first line of its message when the run carried one. A supervised suite's
 * forwarded test has no message yet (JasperFx/bobcat#825), so it is its name alone, never "no message".
 */
export function failingLine(test: FailingTest): string {
  return test.message ? `${test.name}: ${test.message}` : test.name
}

/** The `failing_spec` read of a failing test: its specification page on `bobcat ui`, in the run it failed in. */
export function failingHref(test: FailingTest): string {
  return consoleHref(specHref(test.runId, test.uid))
}

type FailingFacts = Pick<GateStepView, 'failure' | 'failing'>

/**
 * The failing tests the zoom lists: the node detail's read, which names every one, when it says the same kind of red as
 * the pushed card in front; else the card's own (at most five), so a detail fetched before the latest push never stands in for it.
 */
export function zoomFailing(shown: FailingFacts, read: FailingFacts | null | undefined): FailingTest[] {
  const mine = shown.failing ?? []
  const theirs = read && read.failure === shown.failure ? read.failing ?? [] : []
  return theirs.length > mine.length ? theirs : mine
}

/** What a red chip's tooltip adds: the kind in words and the failing tests it carries, with how many more there are. */
export function failureTitle(x: FailureFacts & Pick<GateStepView, 'failing'>): string {
  const words = failureWords(x)
  if (!words) return ''
  const failing = x.failing ?? []
  const more = (x.failedTests ?? failing.length) - failing.length
  return [words, ...failing.map(failingLine), ...(failing.length && more > 0 ? [`…and ${more} more`] : [])].join('\n')
}
