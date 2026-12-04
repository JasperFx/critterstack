import { buildNeedsHuman, type RosterSession } from '@/lib/needsHuman'
import { alertCount, alertItems, alertTone } from '@/lib/personAlerts'
import type { PlanStatus, PlanSummary } from '@/stores/plans-store'

/**
 * The ⚑ on the run console's bar (critterstack#56), counted from the SAME reads and the same `buildNeedsHuman` / `alertItems` as the
 * SPA's `NeedsHumanAlert`, so the two bars never disagree. Pure but for the reads; `consoleBar.ts` puts it on the page.
 */

/** What the ⚑ says: how many things wait on a person, how loudly, and the badge's tooltip. */
export interface ConsoleAlert {
  count: number
  tone: 'urgent' | 'waiting' | 'clear'
  title: string
}

/** The ⚑ over the plan statuses and the roster, exactly as the SPA's top bar counts it. */
export function consoleAlert(statuses: Record<string, PlanStatus>, sessions: RosterSession[]): ConsoleAlert {
  const items = alertItems(buildNeedsHuman(statuses, sessions))
  const count = alertCount(items)
  return {
    count,
    tone: alertTone(items),
    title: count === 0 ? 'Nothing is waiting on you' : `${count} waiting on you: opens the list on critterstack's pages`,
  }
}

/** The reads the SPA makes for its ⚑: the plans, each valid plan's status, and the roster. Null when the server cannot say. */
export async function loadConsoleAlert(fetchImpl: typeof fetch = fetch): Promise<ConsoleAlert | null> {
  try {
    const plansResponse = await fetchImpl('/api/plans')
    const agentsResponse = await fetchImpl('/api/agents')
    if (!plansResponse.ok || !agentsResponse.ok) return null

    const summaries = (await plansResponse.json()) as PlanSummary[]
    const statuses: Record<string, PlanStatus> = {}
    await Promise.all(summaries.filter((plan) => plan.valid).map(async (plan) => {
      const response = await fetchImpl(`/api/plans/${encodeURIComponent(plan.slug)}/status`)
      if (response.ok) statuses[plan.slug] = (await response.json()) as PlanStatus
    }))
    const sessions = ((await agentsResponse.json()) as { sessions?: RosterSession[] }).sessions ?? []
    return consoleAlert(statuses, sessions)
  } catch {
    return null
  }
}
