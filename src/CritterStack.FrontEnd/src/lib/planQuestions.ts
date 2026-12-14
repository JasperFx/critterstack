import { PERSON_HEADER } from '@/lib/voice'
/**
 * What an agent asked from inside its run, and the answer. The agent parks in `ask_person` until it is
 * answered. A person answers any question here. The plan's lead agent answers only one marked `agent`, over
 * MCP, and only while critterstack sees its session alive; a question marked `person` is never an agent's to answer.
 */

export interface ClaimQuestion {
  id: string
  text: string
  options: string[]
  agent: string
  session: string | null
  askedAt: string
  /** Who may answer it: `agent` (the plan's lead) or `person`. */
  needs?: 'agent' | 'person'
  /** The lead that handed it on to a person, and why. */
  escalatedBy?: string | null
  escalationReason?: string | null
  /** What the agent goes with if nobody answers. */
  recommended?: string | null
  /** When the agent stopped waiting with it unanswered; the question is still open. */
  timedOutAt?: string | null
}

/** The agent session leading a plan's run. `live` is the session probe's answer, never the lead's word. */
export interface PlanLead {
  session: string
  agent: string
  since: string
  live: boolean
  /** When the lead last called: it is alive while it keeps calling, unless the session probe sees it gone. Null when it has not since the server started. */
  heardAt?: string | null
  /** What the session probe sees of the lead's session (running, idle, awaiting-input, stopped), or null when it sees nothing. */
  state?: string | null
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

/** The header's words for the lead: who, and whether critterstack sees it alive. */
export function leadLabel(lead: PlanLead): string {
  return lead.live ? `lead: ${lead.agent}` : `lead: ${lead.agent} (gone)`
}

/** A person clears the plan's lead; its questions are theirs from then on. A person's, so it carries the page's person header (critterstack#91). */
export async function clearLead(
  slug: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}/lead?by=${encodeURIComponent(by)}`, {
      method: 'DELETE',
      headers: { [PERSON_HEADER]: 'critterstack' },
    })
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
