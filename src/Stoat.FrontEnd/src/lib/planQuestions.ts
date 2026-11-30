/**
 * What an agent asked from inside its run (stoat#114), and the answer. The agent parks in `ask_person` until it is
 * answered. A person answers any question here. The plan's lead agent (stoat#120) answers only one marked `agent`, over
 * MCP, and only while Stoat sees its session alive; a question marked `person` is never an agent's to answer.
 */

export interface ClaimQuestion {
  id: string
  text: string
  options: string[]
  agent: string
  session: string | null
  askedAt: string
  /** Who may answer it (stoat#120): `agent` (the plan's lead) or `person`. */
  needs?: 'agent' | 'person'
  /** The lead that handed it on to a person, and why. */
  escalatedBy?: string | null
  escalationReason?: string | null
  /** What the agent goes with if nobody answers (stoat#141). */
  recommended?: string | null
  /** When the agent stopped waiting with it unanswered (stoat#141); the question is still open. */
  timedOutAt?: string | null
}

/** The agent session leading a plan's run (stoat#120). `live` is the session probe's answer, never the lead's word. */
export interface PlanLead {
  session: string
  agent: string
  since: string
  live: boolean
  /** When the lead last called (stoat#120): it is alive while it keeps calling. Null when it has not since the server started. */
  heardAt: string | null
}

/** The card's words for where a question waits. */
export function questionTitle(question: ClaimQuestion, route: 'lead' | 'person' | null | undefined): string {
  const asked = `${question.agent} asks: ${question.text}`
    + (question.recommended ? `\nIf nobody answers: ${question.recommended}` : '')
    + (question.timedOutAt ? '\nIt stopped waiting; the question is still open.' : '')
  if (route === 'lead') return `${asked}\n\nWith the plan's lead agent; you can still answer it.`
  if (question.escalatedBy) {
    return `${asked}\n\nHanded to you by ${question.escalatedBy}${question.escalationReason ? `: ${question.escalationReason}` : ''}`
  }
  return asked
}

/** The header's words for the lead: who, and whether Stoat sees it alive. */
export function leadLabel(lead: PlanLead): string {
  return lead.live ? `lead: ${lead.agent}` : `lead: ${lead.agent} (gone)`
}

/** A person clears the plan's lead (stoat#120); its questions are theirs from then on. */
export async function clearLead(
  slug: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}/lead?by=${encodeURIComponent(by)}`, { method: 'DELETE' })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** Answer a node's open question as the person at the page. */
export async function answerQuestion(
  slug: string,
  node: string,
  questionId: string,
  answer: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const url = `/api/plans/${encodeURIComponent(slug)}/nodes/${encodeURIComponent(node)}/questions/${encodeURIComponent(questionId)}/answer`
  try {
    const response = await fetchImpl(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ answer, by }),
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The prompt a person answers in: the question, and the agent's options when it offered some. */
export function questionPrompt(question: ClaimQuestion): string {
  return question.options.length === 0
    ? question.text
    : `${question.text}\n\nOptions: ${question.options.join(' · ')}`
}
