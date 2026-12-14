import { PERSON_HEADER } from '@/lib/voice'
/**
 * A review node's findings, and a person's decisions on them. A finding is the review agent's proposal; it
 * becomes plan work only when a person accepts it here, and the review is done only once every finding is decided (a
 * review that found nothing, once a person signs it off). There is no agent path to any of these.
 */

export interface ReviewFinding {
  id: string
  title: string
  brief: string
  severity: string | null
  steps: { id: string; title: string | null; run: string | null }[] | null
  decision: 'accepted' | 'rejected' | null
  nodeId: string | null
  reason: string | null
  by: string | null
  /** A red gate's finding: its cause, the repository the worker suggests, the fix kind it suggests, and what it saw. */
  cause?: string | null
  repository?: string | null
  fixKind?: string | null
  evidence?: FindingEvidence | null
}

/** What a gate's worker saw: the failing tests, the step, the framework and what re-running them alone showed. */
export interface FindingEvidence {
  failingTests: string[] | null
  step: string | null
  framework: string | null
  rerun: string | null
}

export interface ReviewRecord {
  submitted: boolean
  agent: string | null
  summary: string | null
  findings: ReviewFinding[]
  signedOffBy: string | null
}

/** What a person changes about a proposed fix node before it is added; anything blank keeps the proposal's. */
export interface FixEdits {
  id: string
  title: string
  brief: string
  /** A gate finding's fix kind: issue (the default) or person, for an environment only a person sets up. */
  kind?: string
  /** A gate finding's repository for its issue; a person node names none. */
  repo?: string
}

/** The fix kinds a person picks between for a gate's finding. */
export const GateFixKinds = ['issue', 'person'] as const

/** What a gate finding's fix is proposed as before anyone edits it: the worker's suggestion, else an issue. */
export function proposedFixKind(finding: ReviewFinding): string {
  return finding.fixKind === 'person' ? 'person' : 'issue'
}

type Answer = { ok: true } | { ok: false; reason: string }

async function post(url: string, body: unknown, fetchImpl: typeof fetch): Promise<Answer> {
  try {
    const response = await fetchImpl(url, {
      method: 'POST',
      // Every review decision is a person's (accept, reject, sign-off), so each carries the page's person header (critterstack#91).
      headers: { [PERSON_HEADER]: 'critterstack', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

const base = (slug: string, node: string) => `/api/plans/${encodeURIComponent(slug)}/nodes/${encodeURIComponent(node)}`

/** The id the server proposes for a finding's fix node, so the dialog can show it before anyone edits it. */
export function proposedFixId(review: string, finding: string): string {
  return `${review}-${finding}`
}

/** Accept a finding: its fix node is added (with the edits) upstream of the review. */
export function acceptFinding(slug: string, node: string, finding: string, edits: FixEdits, by: string, fetchImpl: typeof fetch = fetch): Promise<Answer> {
  const spec: Record<string, string> = {}
  if (edits.id.trim()) spec.id = edits.id.trim()
  if (edits.title.trim()) spec.title = edits.title.trim()
  if (edits.brief.trim()) spec.brief = edits.brief.trim()
  if (edits.kind?.trim()) spec.kind = edits.kind.trim()
  if (edits.repo?.trim() && edits.kind !== 'person') spec.repo = edits.repo.trim()
  return post(`${base(slug, node)}/findings/${encodeURIComponent(finding)}/accept`, { node: Object.keys(spec).length ? spec : null, by }, fetchImpl)
}

export function rejectFinding(slug: string, node: string, finding: string, reason: string, by: string, fetchImpl: typeof fetch = fetch): Promise<Answer> {
  return post(`${base(slug, node)}/findings/${encodeURIComponent(finding)}/reject`, { reason, by }, fetchImpl)
}

export function signOffReview(slug: string, node: string, by: string, fetchImpl: typeof fetch = fetch): Promise<Answer> {
  return post(`${base(slug, node)}/review/sign-off?by=${encodeURIComponent(by)}`, undefined, fetchImpl)
}

/** "2 findings to decide" / "nothing found — sign off" / "3 decided" — the card's word on a submitted review. */
export function reviewLabel(review: ReviewRecord | null | undefined): string | null {
  if (!review?.submitted) return null
  const open = review.findings.filter((x) => x.decision === null).length
  if (open > 0) return `${open} finding${open === 1 ? '' : 's'} to decide`
  if (review.findings.length === 0) return review.signedOffBy ? 'found nothing' : 'nothing found — sign off'
  return `${review.findings.length} decided`
}
