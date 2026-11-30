/**
 * stoat#55 — the wire shape of an agent's declared steps on a claim, as GET /api/agents serves them.
 * The `state` is the agent's word; `evidence` is observed (a run carrying the step's BOBCAT_RUN_TAG).
 */
export interface ClaimStepView {
  id: string
  title: string
  state: string
  note: string | null
  exitCode: number | null
  gate: string | null
  evidence: { source: string; tag: string; verdict: string; runId: string | null } | null
  startedAt: string | null
  updatedAt: string | null
  stalled: boolean
}

/** The latest run tagged {plan}/{node} — the node's own evidence. */
export interface ClaimRunView {
  runId: string
  suite: string
  finished: boolean
  exitCode: number | null
  passed: number | null
  failed: number | null
  verdict: string
}
