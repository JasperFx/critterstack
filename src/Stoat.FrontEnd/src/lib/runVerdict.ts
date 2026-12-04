import type { RunCounts } from '@/stores/runs-store'

/**
 * A finished run that ran no tests (bobcat#906) reads amber, "no tests ran", never green: green on a run that proved nothing looks
 * like proof and is not. The server says it as the verdict `empty` (`RunVerdicts`); a run the page holds live is judged here by
 * the run console's own rule: finished, not orphaned, and nothing passed, failed, passed on retry or came out indeterminate.
 * Skipped tests are not tests that ran.
 */
export const EMPTY_VERDICT = 'empty'
export const NOTHING_RAN = 'no tests ran'

export function ranNothing(run: { finished: boolean; orphaned: boolean; counts: RunCounts | null }): boolean {
  const counts = run.counts
  if (!run.finished || run.orphaned || !counts) return false
  return counts.passed + counts.failed + counts.passedOnRetry + counts.indeterminate === 0
}

/** A verdict as a page says it: `empty` is "no tests ran", every other word is itself. */
export function verdictWords(verdict: string): string {
  return verdict === EMPTY_VERDICT ? NOTHING_RAN : verdict
}
