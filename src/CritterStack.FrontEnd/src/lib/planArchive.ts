import type { PlanStatus } from '@/stores/plans-store'

/**
 * What archiving one plan leaves behind (critterstack#76), for the confirmation: the active plans that depend on one of its nodes
 * (they borrow it), and the claims live on it. Pure, over the statuses the page already holds.
 */
export interface ArchiveConsequences {
  /** The titles of active plans that borrow one of its nodes. */
  dependents: string[]
  /** Its nodes held by an agent now: `node (agent)`. */
  liveClaims: string[]
}

export function archiveConsequences(slug: string, statuses: Record<string, PlanStatus>): ArchiveConsequences {
  const dependents = Object.values(statuses)
    .filter((x) => x.slug !== slug && (x.borrowed ?? []).some((node) => node.plan === slug))
    .map((x) => x.title)
    .sort((a, b) => a.localeCompare(b))
  const liveClaims = (statuses[slug]?.nodes ?? [])
    .filter((x) => x.claimedBy && x.claimHealth !== 'orphaned')
    .map((x) => `${x.id} (${x.claimedBy})`)
  return { dependents, liveClaims }
}

/** Archive one plan through the existing route; the server's own refusal, in its words, when it refuses. */
export async function archivePlan(slug: string, by: string, fetchImpl: typeof fetch = fetch): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}?by=${encodeURIComponent(by)}`, { method: 'DELETE' })
    if (response.ok) return { ok: true }
    let reason = `the server answered ${response.status}`
    try {
      const body = (await response.json()) as { errors?: string[]; error?: string }
      reason = body.errors?.join('; ') ?? body.error ?? reason
    } catch {
      // Keep the status.
    }
    return { ok: false, reason }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'the request failed' }
  }
}
