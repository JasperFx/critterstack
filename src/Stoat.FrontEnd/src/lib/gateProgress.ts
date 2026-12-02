import type { RunState } from '@/stores/runs-store'

/**
 * A running gate's progress as the card shows it: finished of total, and how many are stalled. The
 * verdict split (from Bobcat's run_progress since bobcat#767) colours the zoom view's bar;
 * each part is null when nothing said it, so an older publisher's bar is a count and no colours.
 */
export interface GateProgress {
  done: number
  total: number | null
  stalled: number
  inFlight: number
  passed: number | null
  failed: number | null
  retried: number | null
  workersBusy: number | null
  /** The run's own clock, when the supervisor sends one; else the viewer counts from `startedAt`. */
  elapsedMs: number | null
  startedAt: string | null
}

/** The server's live snapshot of a running gate's run, taken when the status was derived. */
export interface LiveRunProgress {
  runId: string
  done: number
  total: number | null
  inFlight: number
  stalled: number
  longest: string | null
  /** The verdict split and the busy workers; absent from an older server. */
  passed?: number | null
  failed?: number | null
  retried?: number | null
  workersBusy?: number | null
  elapsedMs?: number | null
}

// 'acceptance-failing' is settled too: an Acceptance spec not yet passing has its verdict.
const settled = new Set(['passed', 'passed-on-retry', 'failed', 'aborted', 'acceptance-failing'])
const green = new Set(['passed', 'passed-on-retry'])
const red = new Set(['failed', 'aborted'])

/**
 * The freshest progress for a running gate. The run board's store is fed by every run
 * event over SignalR, so it is newer than the status the plan page last fetched; the server's snapshot
 * (`fallback`) is used when the store has not seen the run, e.g. a page opened mid-run. Null once the
 * run has finished: a finished gate shows its verdict, not a count.
 */
export function gateProgress(run: RunState | undefined, fallback: LiveRunProgress | null | undefined): GateProgress | null {
  if (run) {
    if (run.finished || run.orphaned) return null
    const scenarios = Object.values(run.scenarios)
    const heartbeat = run.progress
    const done = heartbeat?.completed ?? scenarios.filter((s) => settled.has(s.status)).length
    // A total the run has already passed was the wrong one (a whole project's count under a filter): no denominator,
    // as the run console reads it since bobcat#893
    const declared = heartbeat?.total ?? run.totalScenarios
    const total = declared !== null && declared !== undefined && done > declared ? null : declared
    const finished = new Set(scenarios.filter((s) => settled.has(s.status)).map((s) => s.uid))
    const stalled = run.stalls.filter((s) => !finished.has(s.uid)).length
    // The heartbeat is the authority when there is one, even when it predates the split: the scenarios
    // it did not count are not folded in behind its back. Without one, the viewer's own fold colours.
    const split = heartbeat
      ? { passed: heartbeat.passed, failed: heartbeat.failed, retried: heartbeat.retried, workersBusy: heartbeat.workersBusy }
      : {
          passed: scenarios.filter((s) => green.has(s.status)).length,
          failed: scenarios.filter((s) => red.has(s.status)).length,
          retried: scenarios.filter((s) => s.status === 'passed-on-retry' || s.attempt > 1).length,
          workersBusy: null,
        }
    return {
      done,
      total,
      stalled,
      inFlight: heartbeat?.inFlight ?? scenarios.filter((s) => s.status === 'running' || s.status === 'retry-scheduled').length,
      ...split,
      elapsedMs: heartbeat?.elapsedMs ?? null,
      startedAt: run.startedAt,
    }
  }
  return fallback
    ? {
        done: fallback.done,
        total: fallback.total,
        stalled: fallback.stalled,
        inFlight: fallback.inFlight,
        passed: fallback.passed ?? null,
        failed: fallback.failed ?? null,
        retried: fallback.retried ?? null,
        workersBusy: fallback.workersBusy ?? null,
        elapsedMs: fallback.elapsedMs ?? null,
        startedAt: null,
      }
    : null
}

/** "37 / 120 · 2 stalled", or "37 finished" when the total is not known yet. */
export function describeProgress(progress: GateProgress): string {
  const count = progress.total === null ? `${progress.done} finished` : `${progress.done} / ${progress.total}`
  return progress.stalled > 0 ? `${count} · ${progress.stalled} stalled` : count
}

/** "140 passed · 3 failed · 2 retried · 4 workers busy": the parts the publisher said, and only those. */
export function describeSplit(progress: GateProgress): string {
  const parts: string[] = []
  if (progress.passed !== null) parts.push(`${progress.passed} passed`)
  if (progress.failed !== null) parts.push(`${progress.failed} failed`)
  if (progress.retried) parts.push(`${progress.retried} retried`)
  if (progress.workersBusy !== null) parts.push(`${progress.workersBusy} worker${progress.workersBusy === 1 ? '' : 's'} busy`)
  return parts.join(' · ')
}

/** How far along, 0–100, or null while the total is unknown. */
export function progressPercent(progress: GateProgress): number | null {
  return progress.total ? Math.min(100, Math.round((progress.done / progress.total) * 100)) : null
}

/** How long the run has been going: its own clock when it sends one, else the viewer's against its start. */
export function elapsedMs(progress: GateProgress, now: number): number | null {
  if (progress.elapsedMs !== null) return progress.elapsedMs
  if (!progress.startedAt) return null
  const started = Date.parse(progress.startedAt)
  return Number.isNaN(started) ? null : Math.max(0, now - started)
}

/** `7s`, `1m 32s`, `1h 4m`: the same shape the server's gate detail uses. */
export function shortDuration(ms: number): string {
  const seconds = Math.round(ms / 1000)
  if (seconds < 60) return `${seconds}s`
  const minutes = Math.floor(seconds / 60)
  if (minutes < 60) return `${minutes}m ${seconds % 60}s`
  return `${Math.floor(minutes / 60)}h ${minutes % 60}m`
}
