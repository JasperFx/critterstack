/**
 * One node's conversation with its agents (stoat#141): what they asked, who answered, what a resumed agent said back, and
 * what is waiting on an answer now. The server decides where a reply goes (`NodeConversation`): an agent parked in
 * ask_person gets it on its claim; an exited agent's question goes to the plan runner, which resumes its session with it.
 */

export interface ConversationEntry {
  at: string
  who: string
  /** Whose words: `agent`, `person` or `lead`. */
  role: 'agent' | 'person' | 'lead' | string
  /** `asked`, `answered`, `escalated`, `stopped-waiting` or `reply`. */
  kind: string
  text: string
}

export interface WaitingQuestion {
  /** `claim`: an agent parked in ask_person. `runner`: an exited agent's question, kept on the plan (stoat#230). */
  source: 'claim' | 'runner'
  /** Set for a question kept on the plan, which can be dismissed; null for one only a runner's memory holds. */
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
  /** A runner question asked in the agreed form; false for an agent's closing words. */
  asked: boolean
  runnerId: string | null
  /** `question`, or `fix` (stoat#263): the runner stopped fixing the node's PR, and a reply resumes its agent with one more attempt. */
  callout?: 'question' | 'fix' | string
}

export interface ConversationContext {
  claimedBy: string | null
  note: string | null
  session: string | null
  link: string | null
  resume: string | null
  tail: string | null
  agentWorking: boolean
}

export interface AnswerCommand {
  commandId: string
  by: string
  at: string
  state: string
  reason: string | null
  text: string | null
}

export interface NodeConversation {
  plan: string
  node: string
  title: string
  waiting: WaitingQuestion | null
  context: ConversationContext
  entries: ConversationEntry[]
  answers: AnswerCommand[]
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

/** Reply in the chat. The server sends it where the question waits, or says nothing is waiting. */
export async function sendReply(
  plan: string,
  node: string,
  text: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true; sent: 'claim' | 'runner' | 'plan' } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(base(plan, node), {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text, by }),
    })
    const body = (await response.json().catch(() => ({}))) as { sent?: 'claim' | 'runner' | 'plan'; errors?: string[] }
    if (response.ok) return { ok: true, sent: body.sent ?? 'claim' }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** What a reply does, said before it is sent. */
export function replyEffect(waiting: WaitingQuestion | null): string {
  if (!waiting) return 'Nothing is waiting on an answer right now.'
  if (waiting.callout === 'fix') {
    return 'The runner stopped fixing this pull request: your reply resumes its agent with your words as the brief and one more attempt, recorded as yours.'
  }
  if (waiting.source === 'claim') {
    return waiting.timedOutAt
      ? 'The agent stopped waiting, but the question is still open: your answer is recorded, and the agent reads it if it asks again.'
      : 'The agent is parked waiting on this: it carries on with your answer at once.'
  }
  return waiting.questionId
    ? 'The agent has exited: your answer is kept on the plan, and the runner for its repository resumes its session with it (or its next attempt carries it), now or after a restart.'
    : 'The agent has exited: the plan runner resumes its session with your answer, in its worktree, under its claim.'
}

/** Let an exited agent's question kept on the plan go unanswered (stoat#230): the node may run again. A person's. */
export async function dismissQuestion(
  plan: string,
  node: string,
  questionId: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const url =
    `/api/plans/${encodeURIComponent(plan)}/nodes/${encodeURIComponent(node)}/agent-question` +
    `?question=${encodeURIComponent(questionId)}&by=${encodeURIComponent(by)}`
  try {
    const response = await fetchImpl(url, { method: 'DELETE' })
    if (response.ok) return { ok: true }
    const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** A short time for the chat. */
export function when(at: string | null): string {
  if (!at) return ''
  const date = new Date(at)
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })
}
