// Renaming a plan from its page: the title only, through the header change every author already uses
// (PATCH /api/plans/{slug}, PlanHeaderChanged with by and at). The slug is the plan's stream and every
// claim's, gate's and cross-plan reference's key, so it is never renamed.

/** Why a new title cannot be saved, or null when it can. An unchanged one can: saving it just sends nothing. */
export function titleProblem(next: string): string | null {
  return next.trim().length === 0 ? 'A plan needs a title.' : null
}

/** Whether the new title changes anything, so an unchanged save sends nothing. */
export function titleChanged(next: string, current: string): boolean {
  return next.trim().length > 0 && next.trim() !== current.trim()
}

export async function renamePlan(
  slug: string,
  title: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ title: title.trim(), by }),
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}
