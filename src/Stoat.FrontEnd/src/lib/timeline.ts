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
