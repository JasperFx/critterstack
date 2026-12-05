/**
 * Runs of one suite in a row with the same outcome read as one line (critterstack#65, widened by #74): `CoreTests ×4 · last no tests
 * ran`, carrying the newest run's verdict and link. Whatever the outcome: passed, no tests ran, anything but a run that failed, is
 * running or was orphaned, which stays a line of its own, since that is the one worth noticing. Only runs that follow one another
 * fold. Pure, and the same rule on the Agents page, a session's page and the Repositories page.
 */
export interface FoldableRun {
  suite: string
  framework?: string | null
  verdict: string
}

export interface RunFold<T> {
  /** The newest run of the fold: its verdict, time and link stand for the line. */
  latest: T
  /** How many runs the line stands for; 1 for a run of its own. */
  count: number
}

const OWN_LINE = new Set(['failed', 'running', 'orphaned'])

/** Folds `runs`, newest first: each run joins the line above it when it is the same suite, framework and outcome. */
export function foldRuns<T>(runs: T[], read: (run: T) => FoldableRun): RunFold<T>[] {
  const out: RunFold<T>[] = []
  let last: { key: string; fold: RunFold<T> } | null = null
  for (const run of runs) {
    const r = read(run)
    if (OWN_LINE.has(r.verdict)) {
      out.push({ latest: run, count: 1 })
      last = null
      continue
    }
    const key = `${r.suite}\u0000${r.framework ?? ''}\u0000${r.verdict}`
    if (last && last.key === key) {
      last.fold.count++
      continue
    }
    const fold = { latest: run, count: 1 }
    out.push(fold)
    last = { key, fold }
  }
  return out
}
