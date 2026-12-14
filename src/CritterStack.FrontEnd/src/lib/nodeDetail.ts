import { PERSON_HEADER } from '@/lib/voice'
import type { NodeStatus, PlanStatus } from '@/stores/plans-store'
import type { ClaimQuestion } from '@/lib/planQuestions'
import type { PersonNote } from '@/lib/planNotes'

/**
 * One node, zoomed in: `GET /api/plans/{slug}/nodes/{id}` (everything critterstack knows, from the store, at once)
 * and `GET .../github` (the issue and PR prose, fetched on demand and cached a minute by the server). The modal opens on
 * the first and fills in from the second. The card's own view rides along as `node`, and the page prefers the plans
 * store's copy of it, which SignalR keeps current, so the modal is as live as the board.
 */

export interface NodeNeighbour {
  plan: string
  id: string
  title: string
  kind: string
  status: string
  ready: boolean
}

export interface ClaimStepDetail {
  id: string
  title: string
  state: string
  note: string | null
  /** The BOBCAT_RUN_TAG whose run is the step's evidence, when its holder declared one. */
  runTag?: string | null
}

/**
 * A Bobcat run tagged for the node, one of its gate steps or one of its claim's steps (critterstack#16, NodeRuns.cs), newest
 * first. The runs store's copy is the live one; this is the fallback for a run the page has not heard about.
 */
export interface NodeRunDetail {
  runId: string
  tag: string
  /** The gate step or claim step the tag names; null for the node's own tag. */
  step: string | null
  /** What follows the node's or step's tag: a Bobcat Gate's `{project}.{framework}`. */
  unit: string | null
  suite: string
  /** running | passed | failed | orphaned */
  state: string
  exitCode: number | null
  startedAt: string | null
  total: number | null
  finished: number
  passed: number | null
  failed: number | null
  acceptanceFailing: number | null
  progress: import('@/lib/gateProgress').LiveRunProgress | null
  /** The run on the composed console, on this origin. */
  href: string
  /** The agent session that started the run (Bobcat stamps it), whose page it links back to (critterstack#17). */
  session?: string | null
}

/** A node's run as a run card names it: the suite, then the step and unit it ran for. */
export function nodeRunLabel(run: Pick<NodeRunDetail, 'suite' | 'step' | 'unit'>): string {
  const under = [run.step ? `step ${run.step}` : null, run.unit].filter((x): x is string => !!x)
  return under.length ? `${run.suite} (${under.join(', ')})` : run.suite
}

export interface NodeClaimDetail {
  agent: string
  claimedAt: string
  expiresAt: string
  lastActivityAt: string
  /** False: the claim that WAS on it, released or lapsed. */
  live: boolean
  released: boolean
  session: string | null
  note: string | null
  steps: ClaimStepDetail[]
}

export interface AnsweredQuestion extends ClaimQuestion {
  answer?: string | null
  answeredBy?: string | null
  answeredAt?: string | null
}

export interface GateRunDetail {
  runId: string
  step: string | null
  command: string
  commit: string | null
  host: string | null
  startedAt: string
  finishedAt: string | null
  exitCode: number | null
  outputTail: string | null
}

export interface TimelineLine {
  at: string
  source: string
  provenance: string
  node: string | null
  summary: string
  by: string | null
  session: string | null
  link: string | null
  tone: string | null
  /** The Bobcat run a `run` line is about (critterstack#16). */
  run?: string | null
}

export interface NodeMemory {
  memoryId: string
  title: string
  scope: string
  kind: string
  updatedAt: string
}

export interface NodeDetail {
  node: NodeStatus
  readiness: string
  url: string | null
  brief: string | null
  repository: string | null
  dependsOn: NodeNeighbour[]
  unblocks: NodeNeighbour[]
  claim: NodeClaimDetail | null
  questions: AnsweredQuestion[]
  notes: PersonNote[]
  gateRuns: GateRunDetail[]
  timeline: TimelineLine[]
  /** Every run the console holds that is tagged for the node, newest first (critterstack#16). Absent from an older server. */
  runs?: NodeRunDetail[] | null
  recall: { repository: string | null; repositoryNotes: { markdown: string; by: string; at: string }[]; memories: NodeMemory[] }
}

export interface GitHubComment {
  author: string | null
  body: string
  at: string | null
  url: string | null
}

export interface GitHubCheck {
  name: string
  /** running | passed | failed, else GitHub's own word. */
  state: string
  url: string | null
  summary: string | null
  annotations: string[]
  /** The last lines of a failing GitHub Actions job's log. */
  logTail: string | null
}

export interface GitHubIssueText {
  number: number
  title: string
  body: string | null
  url: string
  state: string
  labels: string[]
  milestone: string | null
  author: string | null
  commentCount: number
  comments: GitHubComment[]
}

export interface GitHubPullRequestText {
  number: number
  title: string
  body: string | null
  url: string
  state: string
  review: string | null
  mergeable: string | null
  mergeState: string | null
  additions: number
  deletions: number
  changedFiles: number
  base: string | null
  head: string | null
  checks: GitHubCheck[]
  commentCount: number
  comments: GitHubComment[]
}

export interface NodeGitHub {
  ref: string | null
  issue: GitHubIssueText | null
  pullRequests: GitHubPullRequestText[]
  fetchedAt: string | null
  /** Why there is no text: no token, not bound, a kind with nothing on GitHub, GitHub's refusal. */
  unavailable: string | null
}

type Answer<T> = { ok: true; value: T } | { ok: false; reason: string }

function nodeUrl(slug: string, id: string): string {
  return `/api/plans/${encodeURIComponent(slug)}/nodes/${encodeURIComponent(id)}`
}

async function read<T>(url: string, fetchImpl: typeof fetch): Promise<Answer<T>> {
  try {
    const response = await fetchImpl(url)
    if (response.ok) return { ok: true, value: (await response.json()) as T }
    return { ok: false, reason: response.status === 404 ? 'no such node' : `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

export function fetchNodeDetail(slug: string, id: string, fetchImpl: typeof fetch = fetch): Promise<Answer<NodeDetail>> {
  return read<NodeDetail>(nodeUrl(slug, id), fetchImpl)
}

export function fetchNodeGitHub(slug: string, id: string, refresh = false, fetchImpl: typeof fetch = fetch): Promise<Answer<NodeGitHub>> {
  return read<NodeGitHub>(`${nodeUrl(slug, id)}/github${refresh ? '?refresh=true' : ''}`, fetchImpl)
}

/**
 * A person's control on a node, the card's buttons: merge | allow-asserted | reverify | done. POST with a
 * body, or DELETE (withdraw) with `?by=`; what PlanView's `setApproval` sends.
 */
export async function nodeControl(
  slug: string,
  id: string,
  route: 'merge' | 'allow-asserted' | 'reverify' | 'done',
  method: 'POST' | 'DELETE',
  by: string,
  body?: object,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const url = `${nodeUrl(slug, id)}/${route}` + (method === 'DELETE' || !body ? `?by=${encodeURIComponent(by)}` : '')
  try {
    const response = await fetchImpl(url, {
      method,
      // A person's decision, so it carries the page's person header (critterstack#91).
      headers: body ? { [PERSON_HEADER]: 'critterstack', 'Content-Type': 'application/json' } : { [PERSON_HEADER]: 'critterstack' },
      body: body ? JSON.stringify(body) : undefined,
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => null)) as { errors?: string[]; message?: string } | null
    return { ok: false, reason: refusal?.errors?.join(' ') || refusal?.message || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The node's live card from the pushed statuses: its home plan's own nodes, never a borrowed copy. */
export function liveNode(statuses: Record<string, PlanStatus>, slug: string, id: string): NodeStatus | null {
  return statuses[slug]?.nodes.find((n) => n.id === id) ?? null
}

/** How many of the most recent comments show before "show all". */
export const COMMENTS_SHOWN = 3

/** The comments to show: the most recent few, or all when expanded. Oldest first either way. */
export function visibleComments<T>(comments: T[], expanded: boolean, keep = COMMENTS_SHOWN): T[] {
  return expanded || comments.length <= keep ? comments : comments.slice(-keep)
}

/** `+120 −14 in 6 files`: a PR's diff stat. */
export function diffStat(pr: Pick<GitHubPullRequestText, 'additions' | 'deletions' | 'changedFiles'>): string {
  return `+${pr.additions} −${pr.deletions} in ${pr.changedFiles} file${pr.changedFiles === 1 ? '' : 's'}`
}

/** The words a PR's facts come to, in the PR line's vocabulary: state, review, mergeability. */
export function pullRequestFacts(pr: GitHubPullRequestText): string[] {
  const facts = [pr.state]
  if (pr.review) facts.push(`review: ${pr.review.replace(/_/g, ' ')}`)
  if (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty') facts.push(`conflicts with ${pr.base ?? 'its base'}`)
  else if (pr.mergeState === 'behind') facts.push(`behind ${pr.base ?? 'its base'}`)
  else if (pr.mergeable === 'mergeable') facts.push('mergeable')
  return facts
}

/** A neighbour's name from where the modal stands: bare in the same plan, `plan/id` across plans. */
export function neighbourName(neighbour: Pick<NodeNeighbour, 'plan' | 'id'>, from: string): string {
  return neighbour.plan === from ? neighbour.id : `${neighbour.plan}/${neighbour.id}`
}

/**
 * A click on a card opens the modal unless it landed on something of the card's own: a button, a link, a field. Typed
 * without the DOM lib (the vitest config has none), as the target's `closest` when it has one.
 */
export function opensZoom(target: unknown): boolean {
  const element = target as { closest?: (selector: string) => unknown } | null
  if (!element || typeof element.closest !== 'function') return true
  return element.closest('a, button, input, textarea, select, [role="button"]') === null
}

/**
 * A live claim's lease in words: "lease runs out in 25m", "in 1h 40m". The holder renews it with each report, so a lease running
 * down is an agent gone quiet. Null for a claim that is not live, or a stamp that does not read.
 */
export function leaseWords(expiresAt: string, live: boolean, now: number = Date.now()): string | null {
  const at = Date.parse(expiresAt)
  if (!live || Number.isNaN(at)) return null
  const minutes = Math.max(0, Math.round((at - now) / 60_000))
  if (minutes < 1) return 'lease runs out now'
  const hours = Math.floor(minutes / 60)
  const rest = minutes % 60
  return `lease runs out in ${hours ? `${hours}h${rest ? ` ${rest}m` : ''}` : `${minutes}m`}`
}
