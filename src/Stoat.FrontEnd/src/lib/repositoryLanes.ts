/**
 * The repository lanes' wire (stoat#74) — GET /api/repositories/lanes, mirrored by hand from
 * RepositoryLanes.cs as plans-store mirrors the plan views.
 */
export interface LaneStep {
  id: string
  title: string
  state: string
  stalled: boolean
}

export interface LaneClaim {
  plan: string
  node: string
  agent: string
  health: string
  steps: LaneStep[] | null
}

export interface LaneAgent {
  sessionId: string
  name: string | null
  state: string
  provenance: string
  branch: string | null
  intent: string | null
  activity: string | null
  lastActivityAt: string | null
  claims: LaneClaim[]
}

export interface LaneItem {
  plan: string
  planColor: string
  node: string
  kind: string
  title: string
  status: string
  ready: boolean
  ref: string | null
  claimedBy: string | null
  claimHealth: string | null
  claimSession: string | null
  note: string | null
  steps: LaneStep[] | null
}

export interface LaneRun {
  runId: string
  suite: string
  branch: string | null
  verdict: string
  passed: number | null
  failed: number | null
  startedAt: string | null
  finishedAt: string | null
}

export interface RepositoryLane {
  slug: string
  registered: boolean
  agents: LaneAgent[]
  working: LaneItem[]
  ready: LaneItem[]
  waiting: LaneItem[]
  done: number
  runs: LaneRun[]
  gates?: RepositoryGate[] | null
}

/** A gate the repository declares (stoat#189). */
export interface RepositoryGate {
  name: string
  command: string
  role?: string | null
  checkout?: string | null
  standsIn: boolean
  standsInBy?: string | null
}

export interface RepositoryLanes {
  lanes: RepositoryLane[]
  unplaced: LaneAgent[]
}

export async function loadLanes(fetchImpl: typeof fetch = fetch): Promise<RepositoryLanes | null> {
  const response = await fetchImpl('/api/repositories/lanes')
  return response.ok ? ((await response.json()) as RepositoryLanes) : null
}

/** A person lets a gate stand in for CI, or takes that back (stoat#189). */
export async function setGateStandIn(slug: string, gate: string, standsIn: boolean, by: string, fetchImpl: typeof fetch = fetch): Promise<boolean> {
  const response = await fetchImpl(`/api/repositories/${slug}/gates/${encodeURIComponent(gate)}/stand-in?by=${encodeURIComponent(by)}`, {
    method: standsIn ? 'POST' : 'DELETE',
  })
  return response.ok
}

/** "2 of 4 steps" — the holder's own word on its progress, never a status. */
export function stepProgress(steps: LaneStep[] | null): string | null {
  if (!steps || steps.length === 0) return null
  const done = steps.filter((s) => s.state === 'done' || s.state === 'skipped').length
  return `${done} of ${steps.length} steps`
}
