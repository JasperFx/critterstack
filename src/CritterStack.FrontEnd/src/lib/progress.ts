/**
 * A script's or an agent's progress (critterstack#51): `GET /api/progress`, contract version 1 (docs/reference/progress.md).
 * Described, never decided: nothing here reads into a node's status.
 */
export interface ProgressStep {
  id: string
  title: string
  state: 'queued' | 'running' | 'done' | 'failed' | 'skipped' | string
  done?: number
  total?: number
  unit?: string
  note?: string
  exitCode?: number
  runTag?: string
  run?: { runId: string; verdict: string; done: number; total: number | null; url: string }
  startedAt?: string
  finishedAt?: string
  steps?: ProgressStep[]
}

export interface ProgressCounts {
  total: number
  done: number
  running: number
  failed: number
  skipped: number
  queued: number
}

export interface Progress {
  v: number
  id: string
  name: string
  state: 'running' | 'done' | 'failed' | 'cancelled' | string
  session: string | null
  plan: string | null
  node: string | null
  repository: string | null
  by: string | null
  startedAt: string
  reportedAt: string
  finishedAt: string | null
  message: string | null
  stalled: boolean
  counts: ProgressCounts
  current: string[]
  steps: ProgressStep[]
}

/** The open progresses and those finished within the hour, as the list route answers by default. */
export async function loadProgress(fetchImpl: typeof fetch = fetch, filter: Record<string, string> = {}): Promise<Progress[] | null> {
  try {
    const query = new URLSearchParams(filter).toString()
    const response = await fetchImpl(query ? `/api/progress?${query}` : '/api/progress')
    if (!response.ok) return null
    const body: unknown = await response.json()
    return Array.isArray(body) ? (body as Progress[]) : null
  } catch {
    return null
  }
}

/** Each session's progresses, newest report first. */
export function bySession(progress: Progress[]): Record<string, Progress[]> {
  const grouped: Record<string, Progress[]> = {}
  for (const item of progress) {
    if (!item.session) continue
    ;(grouped[item.session] ??= []).push(item)
  }
  return grouped
}

function find(steps: ProgressStep[] | undefined, id: string): ProgressStep | null {
  for (const step of steps ?? []) {
    if (step.id === id) return step
    const found = find(step.steps, id)
    if (found) return found
  }
  return null
}

/** "PushGate 6/19 · EventStoreExplorerTests 37/120": the line under a session, as the server's summary reads. */
export function progressLine(progress: Progress): string {
  const finished = progress.counts.done + progress.counts.skipped
  const head = `${progress.name} ${finished}/${progress.counts.total}`
  const current = progress.current[0] ? find(progress.steps, progress.current[0]) : null
  if (!current) return progress.state === 'running' ? head : `${head} · ${progress.state}`
  const inner = current.total !== undefined && current.total !== null ? ` ${current.done ?? 0}/${current.total}` : current.done !== undefined ? ` ${current.done}` : ''
  return `${head} · ${current.title}${inner}`
}

/** The bar's segments, as fractions of the leaf steps: done (skipped with it), running, failed, queued. Empty when none. */
export function segments(counts: ProgressCounts): { state: 'done' | 'running' | 'failed' | 'queued'; share: number; count: number }[] {
  if (counts.total === 0) return []
  return ([
    ['done', counts.done + counts.skipped],
    ['running', counts.running],
    ['failed', counts.failed],
    ['queued', counts.queued],
  ] as const)
    .filter(([, count]) => count > 0)
    .map(([state, count]) => ({ state, share: count / counts.total, count }))
}

/** The running step's own bar, as a fraction, or null when it has no known total. */
export function currentShare(progress: Progress): number | null {
  const current = progress.current[0] ? find(progress.steps, progress.current[0]) : null
  if (!current || current.total === undefined || current.total === null || current.total === 0) return null
  return Math.min(1, (current.done ?? 0) / current.total)
}
