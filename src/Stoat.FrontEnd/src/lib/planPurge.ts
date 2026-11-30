import { ANONYMOUS } from '@/lib/actor'
/**
 * Hard archive (stoat#96): the archived plans, and purging one. A purge deletes an archived plan,
 * its claims and its baselines after the server writes its YAML out, and cannot be undone except
 * by importing that file. The server asks for the slug typed again, so a stray request cannot purge.
 */

export interface ArchivedPlan {
  slug: string
  title: string
  color: string | null
  nodes: number
  archivedAt: string
  archivedBy: string
}

export type PurgeOutcome =
  | { ok: true; slug: string; exportPath: string; streamsDeleted: number }
  | { ok: false; slug: string; reason: string }

export async function fetchArchived(fetchImpl: typeof fetch = fetch): Promise<ArchivedPlan[]> {
  const response = await fetchImpl('/api/plans/archived')
  if (!response.ok) throw new Error(`HTTP ${response.status}`)
  return (await response.json()) as ArchivedPlan[]
}

export async function purgePlan(slug: string, confirm: string, fetchImpl: typeof fetch = fetch): Promise<PurgeOutcome> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}/purge`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ confirm, by: ANONYMOUS }),
    })
    const body = (await response.json().catch(() => ({}))) as {
      exportPath?: string
      streamsDeleted?: number
      errors?: string[]
    }
    if (!response.ok) return { ok: false, slug, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
    return { ok: true, slug, exportPath: body.exportPath ?? '', streamsDeleted: body.streamsDeleted ?? 0 }
  } catch (e) {
    return { ok: false, slug, reason: e instanceof Error ? e.message : 'request failed' }
  }
}
