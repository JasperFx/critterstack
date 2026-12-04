/**
 * Runs of one suite that passed again and again read as one line (critterstack#65): `CritterStack.ProjectedSpecs ×3 · last passed 3m ago`,
 * carrying the latest run's verdict and link. A run that is running, failed, ran no tests or was orphaned stays a line of its own,
 * since that is the one worth noticing. Pure, and the same rule on the Agents page, a session's page and the Repositories page.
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

/** Folds `runs`, newest first, keeping each line where its newest run stood. */
export function foldRuns<T>(runs: T[], read: (run: T) => FoldableRun): RunFold<T>[] {
  const out: RunFold<T>[] = []
  const passed = new Map<string, RunFold<T>>()
  for (const run of runs) {
    const r = read(run)
    if (r.verdict !== 'passed') {
      out.push({ latest: run, count: 1 })
      continue
    }
    const key = `${r.suite}\u0000${r.framework ?? ''}`
    const fold = passed.get(key)
    if (fold) fold.count++
    else {
      const created = { latest: run, count: 1 }
      passed.set(key, created)
      out.push(created)
    }
  }
  return out
}
