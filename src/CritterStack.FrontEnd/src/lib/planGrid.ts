import { ANONYMOUS } from '@/lib/actor'
import type { PlanStatus, PlanSummary } from '@/stores/plans-store'

/**
 * The plans page's table mode: one row per plan, for reviewing many plans at once and acting on
 * a selection of them. Read straight off the summaries and the pushed statuses, so a row is as
 * live as a card.
 */
export interface PlanRow {
  slug: string
  title: string
  color: string
  valid: boolean
  source: string
  nodes: number
  /** Nodes done, out of {@link nodes}. Null until the plan's status has arrived. */
  done: number | null
  /** Ready-to-start nodes. Null until the status has arrived. */
  ready: number | null
  /** Nodes holding a live claim. */
  claimed: number | null
  /** An agent is working it right now. */
  live: boolean
  lastActivityAt: string | null
  /** Done as a fraction of the plan, for sorting. A plan with no nodes, or no status yet, is null. */
  progress: number | null
}

export function planRows(
  summaries: PlanSummary[],
  statusOf: (slug: string) => PlanStatus | null,
): PlanRow[] {
  return summaries.map((plan) => {
    const status = statusOf(plan.slug)
    const nodes = status?.nodes ?? null
    const done = nodes ? nodes.filter((n) => n.status === 'done').length : null
    const total = nodes ? nodes.length : plan.nodes
    return {
      slug: plan.slug,
      title: plan.title,
      color: plan.color,
      valid: plan.valid,
      source: plan.source,
      nodes: total,
      done,
      ready: status ? status.ready.length : null,
      claimed: nodes ? nodes.filter((n) => n.claimedBy !== null).length : null,
      live: status?.live ?? false,
      lastActivityAt: status?.lastActivityAt ?? null,
      progress: done === null || total === 0 ? null : done / total,
    }
  })
}

/** Narrow the rows to those whose title or slug contains every word of the filter. */
export function filterRows(rows: PlanRow[], text: string): PlanRow[] {
  const words = text.toLowerCase().split(/\s+/).filter((w) => w.length > 0)
  if (words.length === 0) return rows
  return rows.filter((row) => {
    const haystack = `${row.title} ${row.slug}`.toLowerCase()
    return words.every((w) => haystack.includes(w))
  })
}

/** What one plan's part of a bulk action came to. */
export interface BulkOutcome {
  slug: string
  ok: boolean
  /** Why it failed, in words — shown beside the plan, which stays selected. */
  reason?: string
}

/**
 * An action the table can take on a selection. New actions are entries here: the bar renders
 * every one, the confirm names the plans, and the runner applies it one plan at a time, so a
 * failure on one plan never hides the others' results.
 */
export interface BulkAction {
  id: string
  label: string
  /** The label in the past tense, for the result: "Archived 3 plans." */
  done: string
  /** Shown in the confirm — what the action does, said once for the whole selection. */
  consequence: string
  /** Rendered as a danger button, and confirmed as one. */
  danger: boolean
  /** Whether a plan can take this action at all — a row that cannot is left out of the run. */
  applies?: (row: PlanRow) => boolean
  run: (slug: string, fetchImpl: typeof fetch) => Promise<BulkOutcome>
  /** Whether a plan this action succeeded on leaves the active set (so the page drops it). */
  removes: boolean
}

async function failure(slug: string, response: Response): Promise<BulkOutcome> {
  let reason = `HTTP ${response.status}`
  try {
    const body = (await response.json()) as { errors?: string[] }
    if (body.errors?.length) reason = body.errors.join(' ')
  } catch {
    // No body worth reading — the status says enough.
  }
  return { slug, ok: false, reason }
}

export const BULK_ACTIONS: BulkAction[] = [
  {
    id: 'archive',
    label: 'Archive',
    done: 'Archived',
    consequence: 'Each leaves every board. Its history stays, and importing its document again brings it back.',
    danger: true,
    removes: true,
    async run(slug, fetchImpl) {
      try {
        const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}?by=${ANONYMOUS}`, { method: 'DELETE' })
        return response.ok ? { slug, ok: true } : await failure(slug, response)
      } catch (e) {
        return { slug, ok: false, reason: e instanceof Error ? e.message : 'request failed' }
      }
    },
  },
]

/** The rows of a selection this action applies to. */
export function applicable(action: BulkAction, rows: PlanRow[]): PlanRow[] {
  return action.applies ? rows.filter(action.applies) : rows
}

/**
 * Apply an action to each plan in turn. Sequential on purpose: each is its own command against
 * the store, and a burst of them buys nothing on a localhost tool but contention.
 */
export async function runBulk(action: BulkAction, slugs: string[], fetchImpl: typeof fetch = fetch): Promise<BulkOutcome[]> {
  const outcomes: BulkOutcome[] = []
  for (const slug of slugs) outcomes.push(await action.run(slug, fetchImpl))
  return outcomes
}

/** One line for the toast: what happened, and to how many. */
export function summarize(action: BulkAction, outcomes: BulkOutcome[]): string {
  const ok = outcomes.filter((o) => o.ok).length
  const failed = outcomes.length - ok
  const verb = action.label.toLowerCase()
  if (failed === 0) return `${action.done} ${plural(ok)}.`
  if (ok === 0) return `Could not ${verb} ${plural(failed)}.`
  return `${action.done} ${plural(ok)}; could not ${verb} ${plural(failed)}.`
}

export function plural(n: number): string {
  return `${n} plan${n === 1 ? '' : 's'}`
}
