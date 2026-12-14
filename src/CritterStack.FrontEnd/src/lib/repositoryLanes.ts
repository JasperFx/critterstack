/**
 * The repository lanes' wire — GET /api/repositories/lanes, mirrored by hand from
 * RepositoryLanes.cs as plans-store mirrors the plan views.
 */
import { PERSON_HEADER } from '@/lib/voice'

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
  /** What a person owes on it: the needs panel's kinds (critterstack#55). */
  needs?: string[]
  /** Why it stands where it does, the card's own words: "waits on p0-sdk". */
  why?: string | null
  /** Its open pull request, for an item waiting on a merge. */
  openPr?: { number: number; url: string } | null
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
  /** The framework it ran, from its unit tag or command (critterstack#50, #55). */
  framework?: string | null
  /** Its BOBCAT_RUN_TAG: the node, step or unit it ran for. */
  tag?: string | null
}

export interface RepositoryLane {
  slug: string
  registered: boolean
  agents: LaneAgent[]
  working: LaneItem[]
  ready: LaneItem[]
  /** Issues whose PR is open: they wait on a merge, not an agent, so they are not ready (critterstack#55). */
  merging?: LaneItem[]
  waiting: LaneItem[]
  done: number
  runs: LaneRun[]
  gates?: RepositoryGate[] | null
  /** The checks a person said may end cancelled or timed out without blocking a merge (critterstack#44); `*` is a wildcard. */
  mayCancelChecks?: string[]
  /** The checks a person said may fail, with any ending, without blocking a merge or turning a branch red (critterstack#88). */
  mayFailChecks?: string[]
}

/** A gate the repository declares. */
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

/** A person lets a gate stand in for CI, or takes that back. A person's decision, so it carries the page's person header (critterstack#91). */
export async function setGateStandIn(slug: string, gate: string, standsIn: boolean, by: string, fetchImpl: typeof fetch = fetch): Promise<boolean> {
  const response = await fetchImpl(`/api/repositories/${slug}/gates/${encodeURIComponent(gate)}/stand-in?by=${encodeURIComponent(by)}`, {
    method: standsIn ? 'POST' : 'DELETE',
    headers: { [PERSON_HEADER]: 'critterstack' },
  })
  return response.ok
}

/**
 * A person says a check may end cancelled or timed out without blocking a merge, or takes that back (critterstack#44). The check rides
 * the query string, since a check's name can hold a slash. A person's decision, so it carries the page's person header (critterstack#79).
 */
export async function setCheckMayCancel(slug: string, check: string, mayCancel: boolean, by: string, fetchImpl: typeof fetch = fetch): Promise<boolean> {
  const query = new URLSearchParams({ check, by })
  const response = await fetchImpl(`/api/repositories/${slug}/may-cancel?${query}`, {
    method: mayCancel ? 'POST' : 'DELETE',
    headers: { [PERSON_HEADER]: 'critterstack' },
  })
  return response.ok
}

/**
 * A person says a check may FAIL, with any ending, without blocking a merge or turning a branch red, or takes that back (critterstack#88):
 * a continue-on-error job expected to end red. Like may-cancel, the check rides the query string and the request the person header.
 */
export async function setCheckMayFail(slug: string, check: string, mayFail: boolean, by: string, fetchImpl: typeof fetch = fetch): Promise<boolean> {
  const query = new URLSearchParams({ check, by })
  const response = await fetchImpl(`/api/repositories/${slug}/may-fail?${query}`, {
    method: mayFail ? 'POST' : 'DELETE',
    headers: { [PERSON_HEADER]: 'critterstack' },
  })
  return response.ok
}

/** An item's status in a person's words: an issue no GitHub issue backs yet is "no issue yet", never `unrealized` (critterstack#55). */
export function statusWords(item: Pick<LaneItem, 'kind' | 'status' | 'openPr'>): string {
  if (item.status === 'unrealized') return item.kind === 'issue' ? 'no issue yet' : 'nothing to prove it yet'
  if (item.status === 'pr-open') return item.openPr ? `PR #${item.openPr.number} open` : 'PR open'
  return item.status
}

/** The work columns a lane shows: only those with something in them, so "nothing" never fills the page (critterstack#55). */
export function laneColumns(lane: RepositoryLane): { key: string; title: string; items: LaneItem[] }[] {
  return [
    { key: 'working', title: 'Being worked', items: lane.working },
    { key: 'ready', title: 'Ready', items: lane.ready },
    { key: 'merging', title: 'Waiting on merge', items: lane.merging ?? [] },
    { key: 'waiting', title: 'Waiting', items: lane.waiting },
  ].filter((column) => column.items.length > 0)
}

/** "2 of 4 steps" — the holder's own word on its progress, never a status. */
export function stepProgress(steps: LaneStep[] | null): string | null {
  if (!steps || steps.length === 0) return null
  const done = steps.filter((s) => s.state === 'done' || s.state === 'skipped').length
  return `${done} of ${steps.length} steps`
}
