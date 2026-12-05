/**
 * The Timeline page's wire (critterstack#52): `GET /api/timeline`, newest first. Each line names its agent, its repository and its
 * plan node when it has them, and whether it is an agent's word (`asserted`) or `observed`.
 */
export interface TimelineLine {
  at: string
  kind: 'progress' | 'run' | 'claim' | 'gate' | 'journal' | 'question' | string
  provenance: 'asserted' | 'observed' | string
  summary: string
  session: string | null
  agent: string | null
  repository: string | null
  plan: string | null
  node: string | null
  link: string | null
  tone: 'passed' | 'failed' | 'running' | string | null
  progress: string | null
  run: string | null
  /** A run line's suite; absent from an older server. */
  suite?: string | null
}

/** A line as the page shows it: one line, or a session's runs that followed one another, folded (critterstack#67). */
export type TimelineRow =
  | { folded: false; line: TimelineLine }
  | { folded: true; first: TimelineLine; runs: TimelineLine[]; summary: string; tone: 'passed' | 'failed' | 'empty' }

/** Who a line is about: the agent's name, else "unknown session" for a session critterstack never saw (critterstack#67). */
export function agentWords(line: Pick<TimelineLine, 'agent' | 'session'>): string | null {
  return line.agent ?? (line.session ? 'unknown session' : null)
}

/**
 * A session's runs that follow one another, in one repository with nothing else between them, are one line: `CritterWatch Work ran
 * 14 suites: 13 passed, McpTests failed`, which opens to the suites (critterstack#67, the Agents page's rule from #65). A running run
 * keeps a line of its own until it finishes, and so does a run alone.
 */
export function foldTimeline(lines: TimelineLine[]): TimelineRow[] {
  const rows: TimelineRow[] = []
  let streak: TimelineLine[] = []
  const flush = (): void => {
    if (streak.length >= 2) rows.push(fold(streak))
    else for (const line of streak) rows.push({ folded: false, line })
    streak = []
  }
  for (const line of lines) {
    const foldable = line.kind === 'run' && line.tone !== 'running' && !!line.session
    const joins = foldable && streak.length > 0 && streak[0]!.session === line.session && (streak[0]!.repository ?? '') === (line.repository ?? '')
    if (!joins) flush()
    if (foldable) streak.push(line)
    else rows.push({ folded: false, line })
  }
  flush()
  return rows
}

function fold(runs: TimelineLine[]): TimelineRow {
  const first = runs[0]!
  const passed = runs.filter((x) => x.tone === 'passed').length
  const failed = runs.filter((x) => x.tone === 'failed').map((x) => x.suite ?? 'a suite')
  const empty = runs.filter((x) => x.tone === 'empty').length
  const parts = [`${passed} passed`]
  if (failed.length) parts.push(`${failed.length > 2 ? `${failed.slice(0, 2).join(', ')} and ${failed.length - 2} more` : failed.join(' and ')} failed`)
  if (empty) parts.push(`${empty} ran no tests`)
  // No session name: the agent column beside it already says whose runs these are (critterstack#74).
  return {
    folded: true,
    first,
    runs,
    summary: `ran ${runs.length} suites: ${parts.join(', ')}`,
    tone: failed.length ? 'failed' : empty ? 'empty' : 'passed',
  }
}

export interface TimelineFilter {
  agent: string | null
  repository: string | null
  plan: string | null
  kind: string | null
}

/** The kinds a person filters by, in their words. */
export const TIMELINE_KINDS = [
  { value: 'progress', label: 'progress' },
  { value: 'run', label: 'test runs' },
  { value: 'claim', label: 'claims and reports' },
  { value: 'gate', label: 'gate runs' },
  { value: 'journal', label: 'commits and PRs' },
  { value: 'question', label: 'questions' },
] as const

export async function loadTimeline(fetchImpl: typeof fetch = fetch): Promise<TimelineLine[] | null> {
  try {
    const response = await fetchImpl('/api/timeline')
    if (!response.ok) return null
    const body: unknown = await response.json()
    return Array.isArray(body) ? (body as TimelineLine[]) : null
  } catch {
    return null
  }
}

/** The lines the filters keep. A line with no agent, repository or plan is kept only while that filter is off. */
export function filterTimeline(lines: TimelineLine[], filter: TimelineFilter): TimelineLine[] {
  return lines.filter((line) =>
    (!filter.agent || line.agent === filter.agent)
    && (!filter.repository || (line.repository ?? '').toLowerCase() === filter.repository.toLowerCase())
    && (!filter.plan || line.plan === filter.plan)
    && (!filter.kind || line.kind === filter.kind))
}

/** What each filter can choose: the agents, repositories and plans the lines name, sorted. */
export function timelineChoices(lines: TimelineLine[]): { agents: string[]; repositories: string[]; plans: string[] } {
  const distinct = (values: (string | null)[]) => [...new Set(values.filter((x): x is string => !!x))].sort((a, b) => a.localeCompare(b))
  return {
    agents: distinct(lines.map((x) => x.agent)),
    repositories: distinct(lines.map((x) => x.repository)),
    plans: distinct(lines.map((x) => x.plan)),
  }
}
