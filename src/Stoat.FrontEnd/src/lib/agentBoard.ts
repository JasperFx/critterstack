import type { ClaimRunView, ClaimStepView } from '@/lib/claimSteps'
import type { GateStepView, NodeStatus, PlanStatus } from '@/stores/plans-store'

/**
 * The Agents page as rows: every live agent once, with the cards of the nodes it holds. Pure over the roster
 * (`GET /api/agents`) and the plans store's statuses, so it is tested without a page.
 *
 * ⚠️ A card is the plans store's OWN `NodeStatus` object, never a copy and never a status of its own: the plan board renders the
 * same object, so the two pages cannot disagree about a node. What this adds is placement (which row a session belongs on) and
 * the worker strip under a card (what the session probe says about the agent on it).
 *
 * A session goes in the first group that claims it: a plan's lead, a session holding claims (an ended one still holding a live
 * claim included, as "gone, still holding": decision 8), a live session holding nothing, an ended one.
 */

/** How a person resumes a session that is gone, in its own context. */
export interface AgentResume {
  session: string
  worktree: string
  /** `cd <worktree> && claude --resume <session>`, quoted for the shell. */
  command: string
}

/** One claim on the roster (`SessionClaimView`). */
export interface RosterClaim {
  plan: string
  node: string
  agent: string
  claimedAt: string
  expiresAt: string
  note: string | null
  health: string
  reason: string | null
  sessionId: string | null
  link: string | null
  steps?: ClaimStepView[] | null
  run?: ClaimRunView | null
}

/** What an agent declared about itself: ASSERTED. On an observed session it is intent and activity only. */
export interface RosterDeclaration {
  agent: string
  host: string
  repository: string | null
  intent: string | null
  activity: string | null
  declaredAt: string
  lastReportedAt: string
  expiresAt: string
  live: boolean
}

/** One session on the roster (`AgentSessionView`). */
export interface RosterSession {
  sessionId: string
  name: string | null
  cwd: string
  tree?: string | null
  project: string | null
  branch: string | null
  pid: number
  state: string
  stopCause: string | null
  startedAt: string | null
  lastActivityAt: string | null
  /** The sweep's latest reading, never older than lastActivityAt. */
  activeAt?: string | null
  claims: RosterClaim[]
  /** 'observed' (this box's session files) or 'declared'. */
  provenance: string
  repository?: string | null
  declaration: RosterDeclaration | null
}

export interface RosterTree {
  tree: string
  project: string | null
  owners: string[]
  released?: string[]
  contested: boolean
  needsCleanup: boolean
}

export interface AgentRoster {
  sessions: RosterSession[]
  trees: RosterTree[]
  unlinkedClaims: RosterClaim[]
  /** Each session's latest Bobcat runs, by session id (critterstack#17); absent from an older server. */
  runs?: Record<string, import('@/components/SessionRuns.vue').SessionRun[]> | null
}

/** The session states a live agent is in; anything else has ended (stopped) or cannot be read (unknown). */
export const LIVE_STATES = new Set(['running', 'idle', 'awaiting-input'])

/** How long without a tool call before a live agent is labelled quiet (decision 7). A label only: health stays the probe's. */
export const QUIET_AFTER_MS = 10 * 60_000

/** A running gate step, as the worker strip says it (case 5). */
export interface StepLine {
  step: string
  /** "in step http 2h 14m": counted from the step's own start, never the claim's. */
  text: string
  /** What the step's progress is: the card's bar (a Bobcat run reporting a count), its units, or only an exit code to come. */
  progress: 'bar' | 'units' | 'exit-code-only'
  /** "units 3 of 8 finished", or "no progress reported, exit code only"; null when the card's bar says it. */
  detail: string | null
}

/** What sits under a card: the probe's word about the session on it (design, case 1 and 4). */
export interface WorkerStrip {
  /** The session's live activity: `active 20s ago`. */
  active: string | null
  /** `quiet 47m` once a live session has gone 10 minutes without a tool call (decision 7). */
  quiet: string | null
  /** The claim's lease end, as `lease until 10:42`. */
  lease: string | null
  step: StepLine | null
  /** The session behind it, for the agent page's link. */
  session: string | null
  /** Its session is alive: the probe's word. False for a session gone or never seen. */
  alive: boolean
  /** How to resume the agent in its own context, only when its session is gone: never for one alive. */
  resume: AgentResume | null
}

/** One card on the Agents page. */
export interface BoardCard {
  plan: string
  node: string
  /** The plans store's own object; null until the plan's status is in the store (the page fetches it). */
  status: NodeStatus | null
  claim: RosterClaim | null
  strip: WorkerStrip
  /** Worth a person's look: a stance of you or broken, or a stalled or orphaned claim. */
  attention: boolean
}

/** One plan a lead leads (case 2). */
export interface LeadPlan {
  plan: string
  title: string
  since: string
  /** The probe's word on the lead's session (`PlanLeadView.Live` / `State`). */
  live: boolean
  state: string | null
  /** Questions marked for an agent that wait on the lead now. */
  withLead: number
  /** The oldest of them, as an age: `14m`. */
  oldest: string | null
  /** Questions a lead handed to a person. */
  escalated: number
  /** With the lead gone, the questions that would have been its own are a person's (QuestionRouting). */
  toPerson: number
  /** What the plan needs from a person (`PlanStatusView.Needs`) in a few words, `11 need you`; null when it needs nothing. */
  needs: string | null
  stalled: boolean
}

export interface LeadRow {
  sessionId: string
  agent: string
  session: RosterSession | null
  plans: LeadPlan[]
  cards: BoardCard[]
  /** No plan sees the lead's session alive. */
  gone: boolean
  /** Its declaration lapsed while its session lives (gotcha 8): report_activity will be refused. */
  lapsed: boolean
  active: string | null
  quiet: string | null
  attention: boolean
  activeAt: number | null
}

export interface SessionRow {
  session: RosterSession
  cards: BoardCard[]
  /** An ended session still holding a live claim (decision 8): lifted out of the folded list until the lease lapses. */
  goneHolding: boolean
  active: string | null
  quiet: string | null
  attention: boolean
  activeAt: number | null
}

export interface AgentBoard {
  leads: LeadRow[]
  working: SessionRow[]
  idle: SessionRow[]
  ended: SessionRow[]
  unlinkedClaims: BoardCard[]
  trees: RosterTree[]
}

/** A duration in the page's words: `20s`, `41m`, `2h 14m`. */
export function durationWords(ms: number): string {
  const seconds = Math.max(0, Math.floor(ms / 1000))
  if (seconds < 60) return `${seconds}s`
  const minutes = Math.floor(seconds / 60)
  if (minutes < 60) return `${minutes}m`
  const hours = Math.floor(minutes / 60)
  return `${hours}h ${minutes % 60}m`
}

function parse(at: string | null | undefined): number | null {
  if (!at) return null
  const t = Date.parse(at)
  return Number.isNaN(t) ? null : t
}

/** When a session last did anything: the sweep's reading, else its last transition, else its start. */
export function activeAtOf(session: RosterSession): number | null {
  return parse(session.activeAt) ?? parse(session.lastActivityAt) ?? parse(session.startedAt)
}

export function isAlive(session: RosterSession | null | undefined): boolean {
  return !!session && LIVE_STATES.has(session.state)
}

/** `active 20s ago` from the session's live activity. */
export function activeWords(session: RosterSession | null | undefined, now: number): string | null {
  const at = session ? activeAtOf(session) : null
  return at === null ? null : `active ${durationWords(now - at)} ago`
}

/** `quiet 47m` once a LIVE session has gone ten minutes without a tool call (decision 7), else null. Never a health. */
export function quietWords(session: RosterSession | null | undefined, now: number): string | null {
  if (!session || !isAlive(session)) return null
  const at = activeAtOf(session)
  if (at === null || now - at < QUIET_AFTER_MS) return null
  return `quiet ${durationWords(now - at)}`
}

/** A word as a POSIX shell reads it. */
function shellWord(word: string): string {
  return word.length > 0 && /^[A-Za-z0-9\-_./:=@%+,]+$/.test(word) ? word : `'${word.split("'").join("'\\''")}'`
}

/**
 * How to resume an agent in its own context, or null. ⚠️ Only for a session that is GONE: an alive one, idle or
 * waiting, is never offered one, since two processes on one session are two writers. `cd <cwd> && claude --resume <session>`
 * from the session this box observed; a declared session from another machine has nothing here to resume.
 */
export function resumeOf(session: RosterSession | null): AgentResume | null {
  if (!session || session.state !== 'stopped') return null
  if (session.provenance !== 'observed') return null
  const where = session.cwd
  if (!where) return null
  return { session: session.sessionId, worktree: where, command: `cd ${shellWord(where)} && claude --resume ${shellWord(session.sessionId)}` }
}

/**
 * The running step of a gate, as the strip says it (case 5): which step and for how long, counted from the step's own start
 * (`GateStepView.at`, its exec run's start), never the claim's. A step with no Bobcat run reports no count, so it says it will
 * have an exit code only, rather than an empty bar; a step that ran a Bobcat Gate says how many of its units finished.
 */
export function stepLine(node: NodeStatus | null, now: number): StepLine | null {
  if (!node || node.kind !== 'test-run-gate' || node.status !== 'running') return null
  const step: GateStepView | undefined = node.steps?.find((s) => s.state === 'running')
  if (!step) return null
  const started = parse(step.at)
  const text = `in step ${step.id}${started === null ? '' : ` ${durationWords(now - started)}`}`
  if (step.units?.length) {
    const finished = step.units.filter((u) => u.state !== 'running').length
    return { step: step.id, text, progress: 'units', detail: `units ${finished} of ${step.units.length} finished` }
  }
  if (step.runId || step.progress) return { step: step.id, text, progress: 'bar', detail: null }
  return { step: step.id, text, progress: 'exit-code-only', detail: 'no progress reported, exit code only' }
}

function leaseWords(claim: RosterClaim | null): string | null {
  const at = parse(claim?.expiresAt)
  if (at === null) return null
  const d = new Date(at)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `lease until ${pad(d.getHours())}:${pad(d.getMinutes())}`
}

function nodeOf(statuses: Record<string, PlanStatus>, plan: string, node: string): NodeStatus | null {
  return statuses[plan]?.nodes.find((n) => n.id === node) ?? null
}

function attentionOf(status: NodeStatus | null, claim: RosterClaim | null): boolean {
  const stance = status?.stance
  const health = claim?.health ?? status?.claimHealth
  return stance === 'you' || stance === 'broken' || health === 'stalled' || health === 'orphaned'
}

interface CardInput {
  plan: string
  node: string
  claim: RosterClaim | null
  session: RosterSession | null
}

function card(input: CardInput, statuses: Record<string, PlanStatus>, now: number): BoardCard {
  const status = nodeOf(statuses, input.plan, input.node)
  const { session, claim } = input
  const strip: WorkerStrip = {
    active: activeWords(session, now),
    quiet: quietWords(session, now),
    lease: leaseWords(claim),
    step: stepLine(status, now),
    session: session?.sessionId ?? claim?.sessionId ?? null,
    alive: isAlive(session),
    resume: resumeOf(session),
  }
  return { plan: input.plan, node: input.node, status, claim, strip, attention: attentionOf(status, claim) }
}

/**
 * The plan's needs as the lead row says them: how many things wait on a person, counted over the panel's groups. The server's
 * headline ("Nothing is running. To continue:") leads into the panel's list, so it is not a sentence on its own.
 */
function needsWords(status: PlanStatus): string | null {
  const total = (status.needs?.actions ?? []).reduce((sum, action) => sum + action.count, 0)
  return total > 0 ? `${total} need${total === 1 ? 's' : ''} you` : null
}

function byAttentionThenActivity<T extends { attention: boolean; activeAt: number | null }>(a: T, b: T): number {
  return Number(b.attention) - Number(a.attention) || (b.activeAt ?? -Infinity) - (a.activeAt ?? -Infinity)
}

/**
 * The board. `statuses` is the plans store's record (`plans.statuses`): a card is looked up in it, and a plan's lead is read off
 * it, so a lead is found only for a plan whose status is loaded (the page loads every valid plan's).
 */
export function agentBoard(roster: AgentRoster, statuses: Record<string, PlanStatus>, now: number): AgentBoard {
  const sessionById = new Map(roster.sessions.map((s) => [s.sessionId, s]))

  /** Sessions already placed; a session is listed once. */
  const placed = new Set<string>()

  const sessionCards = (session: RosterSession): BoardCard[] =>
    session.claims.map((c) => card({ plan: c.plan, node: c.node, claim: c, session }, statuses, now))

  // 1. Leads, read off each plan's status: one row per session, however many plans it leads.
  const leadsBySession = new Map<string, LeadRow>()
  for (const status of Object.values(statuses)) {
    const lead = status.lead
    if (!lead) continue
    const nodes = status.nodes
    const withLead = nodes.filter((n) => n.question && n.questionRoute === 'lead')
    const oldest = withLead.map((n) => parse(n.question!.askedAt)).filter((t): t is number => t !== null)
    const plan: LeadPlan = {
      plan: status.slug,
      title: status.title,
      since: lead.since,
      live: lead.live,
      state: lead.state ?? null,
      withLead: withLead.length,
      oldest: oldest.length ? durationWords(now - Math.min(...oldest)) : null,
      escalated: nodes.filter((n) => n.question?.escalatedBy).length,
      // QuestionRouting: with the lead gone, a question marked for an agent waits on a person.
      toPerson: lead.live ? 0 : nodes.filter((n) => n.question && n.question.needs === 'agent' && !n.question.escalatedBy).length,
      needs: needsWords(status),
      stalled: !!status.needs?.stalled,
    }
    const session = sessionById.get(lead.session) ?? null
    const row = leadsBySession.get(lead.session) ?? {
      sessionId: lead.session,
      agent: lead.agent,
      session,
      plans: [],
      cards: [],
      gone: true,
      lapsed: false,
      active: activeWords(session, now),
      quiet: quietWords(session, now),
      attention: false,
      activeAt: session ? activeAtOf(session) : null,
    }
    row.plans.push(plan)
    leadsBySession.set(lead.session, row)
  }
  const leads = [...leadsBySession.values()].map((row) => {
    placed.add(row.sessionId)
    row.plans.sort((a, b) => a.plan.localeCompare(b.plan))
    row.gone = !row.plans.some((p) => p.live)
    // Gotcha 8: the session lives and its declaration lapsed, so report_activity is refused while await_questions answers "quiet".
    row.lapsed = isAlive(row.session) && row.session?.declaration?.live === false
    row.cards = row.session ? sessionCards(row.session) : []
    row.attention = row.gone || row.lapsed || row.cards.some((c) => c.attention)
    return row
  }).sort(byAttentionThenActivity)

  // 2-4. The rest of the sessions, by what they hold and whether they live.
  const working: SessionRow[] = []
  const idle: SessionRow[] = []
  const ended: SessionRow[] = []
  for (const session of roster.sessions) {
    if (placed.has(session.sessionId)) continue
    placed.add(session.sessionId)
    const cards = sessionCards(session)
    const alive = isAlive(session)
    const row: SessionRow = {
      session,
      cards,
      goneHolding: !alive && cards.length > 0,
      active: activeWords(session, now),
      // Quiet is news on an agent at work: one holding a claim, or one the probe calls running. An idle session holding
      // nothing already says it is not working, and "quiet 74h" on every forgotten terminal is noise.
      quiet: cards.length > 0 || session.state === 'running' ? quietWords(session, now) : null,
      attention: cards.some((c) => c.attention) || (!alive && cards.length > 0),
      activeAt: activeAtOf(session),
    }
    if (cards.length > 0) working.push(row)
    else if (alive) idle.push(row)
    else ended.push(row)
  }
  working.sort(byAttentionThenActivity)
  idle.sort(byAttentionThenActivity)
  ended.sort((a, b) => (b.activeAt ?? -Infinity) - (a.activeAt ?? -Infinity))

  const unlinkedClaims = roster.unlinkedClaims
    .map((c) => card({ plan: c.plan, node: c.node, claim: c, session: null }, statuses, now))

  return { leads, working, idle, ended, unlinkedClaims, trees: roster.trees }
}

/**
 * The plans the board needs a status for that the store does not have yet: every claim's. The page fetches them, so the Agents
 * page has its cards without a plan page having been opened first.
 */
export function missingPlans(roster: AgentRoster | null, statuses: Record<string, PlanStatus>): string[] {
  const wanted = new Set<string>()
  for (const s of roster?.sessions ?? []) for (const c of s.claims) wanted.add(c.plan)
  for (const c of roster?.unlinkedClaims ?? []) wanted.add(c.plan)
  return [...wanted].filter((p) => !(p in statuses)).sort()
}

/**
 * One session's claims as cards (the agent page): the same cards the Agents page draws for that session, wherever the
 * board placed it.
 */
export function cardsOf(session: RosterSession, statuses: Record<string, PlanStatus>, now: number): BoardCard[] {
  return session.claims.map((claim) => card({ plan: claim.plan, node: claim.node, claim, session }, statuses, now))
}
