/**
 * One node's conversation with its agents (stoat#141): what they asked, who answered, and what is waiting on an answer
 * now. A reply goes to the agent parked in ask_person, on its claim.
 */

export interface ConversationEntry {
  at: string
  who: string
  /** Whose words: `agent`, `person` or `lead`. */
  role: 'agent' | 'person' | 'lead' | string
  /** `asked`, `answered`, `escalated` or `stopped-waiting`. */
  kind: string
  text: string
}

export interface WaitingQuestion {
  questionId: string | null
  text: string
  options: string[]
  /** What the agent goes with if nobody answers. */
  recommended: string | null
  agent: string | null
  askedAt: string | null
  route: string | null
  /** The agent stopped waiting at this time; the question is still open. */
  timedOutAt: string | null
}

export interface ConversationContext {
  claimedBy: string | null
  note: string | null
  session: string | null
  link: string | null
}

export interface NodeConversation {
  plan: string
  node: string
  title: string
  waiting: WaitingQuestion | null
  context: ConversationContext
  entries: ConversationEntry[]
}

const base = (plan: string, node: string) => `/api/plans/${encodeURIComponent(plan)}/nodes/${encodeURIComponent(node)}/conversation`

export async function fetchConversation(plan: string, node: string, fetchImpl: typeof fetch = fetch): Promise<NodeConversation | null> {
  try {
    const response = await fetchImpl(base(plan, node))
    return response.ok ? ((await response.json()) as NodeConversation) : null
  } catch {
    return null
  }
}

/** Reply in the chat. The server sends it to the agent parked on the question, or says nothing is waiting. */
export async function sendReply(
  plan: string,
  node: string,
  text: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(base(plan, node), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text, by }),
    })
    const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
    if (response.ok) return { ok: true }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** What a reply does, said before it is sent. */
export function replyEffect(waiting: WaitingQuestion | null): string {
  if (!waiting) return 'Nothing is waiting on an answer right now.'
  return waiting.timedOutAt
    ? 'The agent stopped waiting, but the question is still open: your answer is recorded, and the agent reads it if it asks again.'
    : 'The agent is parked waiting on this: it carries on with your answer at once.'
}

/** A short time for the chat. */
export function when(at: string | null): string {
  if (!at) return ''
  const date = new Date(at)
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })
}
