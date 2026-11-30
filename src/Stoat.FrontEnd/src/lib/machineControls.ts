import type { PlanStatus, SessionLimit } from '@/stores/plans-store'

/** The icon on every step a person does (stoat#236): a person's node, the needs panel's "Ready for you", the ⚑ queue's person items. */
export const PersonIcon = '👤'

/**
 * Who merges a card's PR, as its own icons (stoat#238): 🔎 a person reviews and merges, 🤖 the runner merges on green. Manual review
 * was 👤 (stoat#237), the person-step icon, so an issue a person works under manual review showed one icon meaning two things.
 */
export function mergePolicyIcon(policy: string | null | undefined): string {
  return policy === 'merge-on-green' ? '🤖' : '🔎'
}

/** A claim as the roster serves it (`SessionClaimView`): which node, and whether anyone is there. */
export interface RosterClaim {
  plan: string
  node: string
  health: string
  expiresAt: string
}

/** A roster session as the top bar reads it (stoat#236): its state, and the claims it holds (stoat#238). */
export interface RosterState {
  state: string
  claims?: RosterClaim[]
}

/** `GET /api/agents`, as much as the top bar reads. */
export interface Roster {
  sessions?: RosterState[]
  unlinkedClaims?: RosterClaim[]
}

/**
 * Claims being worked right now, across every active plan (stoat#238): a live claim whose agent is there, so a stalled or orphaned
 * one is not. What "working" means on the top bar. Counting live Claude sessions instead counted this conversation and the one that
 * started it, which work no plan. One per plan/node, whichever session the roster files it under.
 */
export function workingClaims(roster: Roster, now: number = Date.now()): number {
  const all = [...(roster.sessions ?? []).flatMap((s) => s.claims ?? []), ...(roster.unlinkedClaims ?? [])]
  const working = all.filter((c) => c.health !== 'stalled' && c.health !== 'orphaned' && Date.parse(c.expiresAt) > now)
  return new Set(working.map((c) => `${c.plan}/${c.node}`)).size
}

/** Agents running right now on this machine, from the roster (stoat#236): a session doing work, not one idle or gone. */
export function runningAgents(sessions: readonly RosterState[]): number {
  return sessions.filter((x) => x.state === 'running').length
}

/** Live sessions, running or not: what the count's tooltip adds. */
export function liveAgents(sessions: readonly RosterState[]): number {
  return sessions.filter((x) => x.state === 'running' || x.state === 'idle' || x.state === 'awaiting-input').length
}

/**
 * The machine's session limit (stoat#197), from any loaded plan's status: every status carries the machine's limit, whatever plan it is
 * about. Null when none is set.
 */
export function machineLimit(statuses: Record<string, PlanStatus | null | undefined>): SessionLimit | null {
  for (const status of Object.values(statuses)) {
    const limit = status?.limits?.find((x) => x.scope === 'machine')
    if (limit) return limit
  }
  return null
}

/** The top bar's hold toggle: on while the machine's limit is zero. */
export function machineHeld(limit: SessionLimit | null): boolean {
  return limit?.limit === 0
}

/** The limit's own words, beside the hold: ∞ for none (the tooltip says so, since stoat#239 keeps the top bar compact), its use, or what a release restores. */
export function machineLimitLabel(limit: SessionLimit | null): string {
  if (!limit) return '∞'
  if (limit.limit === 0) return limit.previous ? `limit ${limit.previous} when released` : 'held'
  return `${limit.inUse} of ${limit.limit}`
}
