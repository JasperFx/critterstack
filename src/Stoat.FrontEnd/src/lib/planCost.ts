/**
 * A plan's running cost (stoat#178): the sum of what each agent attempt's launcher reported (Claude Code's total_cost_usd),
 * recorded by the plan runner as each attempt exits. A floor, never an invoice: an attempt that was killed reports nothing.
 */
export function costLabel(status: { spentUsd?: number | null; costedAttempts?: number } | null | undefined): string | null {
  if (status?.spentUsd === null || status?.spentUsd === undefined) return null
  const attempts = status.costedAttempts ?? 0
  return `$${status.spentUsd.toFixed(2)} · ${attempts} attempt${attempts === 1 ? '' : 's'}`
}

/** A token count for a person: 840, 12.4K, 270.1M. */
export function tokens(count: number): string {
  if (count < 1_000) return String(count)
  if (count < 1_000_000) return `${(count / 1_000).toFixed(1)}K`
  return `${(count / 1_000_000).toFixed(1)}M`
}

export const costTitle =
  "What this plan's agents have cost so far, from each attempt's own reported cost (Claude Code's total_cost_usd), " +
  'recorded by the plan runner as each attempt exits. A floor: an attempt that was killed reports nothing.'
