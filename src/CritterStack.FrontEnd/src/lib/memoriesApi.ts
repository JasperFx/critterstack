/**
 * The memories screen's wire: GET /api/memories, /search, /facets, /{id}, and the
 * writes. Types mirror MemoryEndpoints.cs by hand, as plans-store does for plans.
 */
export interface MemorySummary {
  id: string
  title: string
  kind: string
  tags: string[]
  scope: string
  confidence: number
  immutable: boolean
  archived: boolean
  updatedAt: string
  lastChangedBy: string
  excerpt: string
}

export interface MemoryHit {
  memory: MemorySummary
  rank: number
  matchedBy: string[]
}

export interface MemoryLink {
  id: string
  relationship: string
  title: string | null
  exists: boolean
  archived: boolean
  by: string
  at: string
}

export interface MemoryHistoryEntry {
  version: number
  type: string
  by: string
  at: string
  data: Record<string, unknown>
}

export interface MemoryDetail {
  summary: MemorySummary
  body: string
  source: string
  createdAt: string
  version: number
  links: MemoryLink[]
  linkedFrom: MemoryLink[]
  history: MemoryHistoryEntry[]
}

export interface MemoryFacet {
  value: string
  count: number
}

export interface MemoryFacets {
  scopes: MemoryFacet[]
  kinds: MemoryFacet[]
  tags: MemoryFacet[]
}

export interface MemoryFilters {
  q: string
  scope: string | null
  kind: string | null
  tags: string[]
  archived: boolean
}

export const KINDS = ['decision', 'gotcha', 'convention', 'how-to', 'reference', 'todo'] as const

function params(filters: MemoryFilters): URLSearchParams {
  const query = new URLSearchParams()
  if (filters.scope) query.set('scope', filters.scope)
  if (filters.kind) query.set('kind', filters.kind)
  for (const tag of filters.tags) query.append('tag', tag)
  if (filters.archived) query.set('archived', 'true')
  return query
}

/** Search when there is text, list when there is not — one call shape for the screen. */
export async function findMemories(filters: MemoryFilters, fetchImpl: typeof fetch = fetch): Promise<MemoryHit[]> {
  const query = params(filters)
  if (filters.q.trim()) {
    query.set('q', filters.q.trim())
    query.set('limit', '50')
    const response = await fetchImpl(`/api/memories/search?${query}`)
    return response.ok ? ((await response.json()) as MemoryHit[]) : []
  }

  query.set('pageSize', '100')
  const response = await fetchImpl(`/api/memories?${query}`)
  if (!response.ok) return []
  return ((await response.json()) as MemorySummary[]).map((memory, index) => ({ memory, rank: index + 1, matchedBy: [] }))
}

export async function loadFacets(archived: boolean, fetchImpl: typeof fetch = fetch): Promise<MemoryFacets | null> {
  const response = await fetchImpl(`/api/memories/facets${archived ? '?archived=true' : ''}`)
  return response.ok ? ((await response.json()) as MemoryFacets) : null
}

export async function loadMemory(id: string, fetchImpl: typeof fetch = fetch): Promise<MemoryDetail | null> {
  const response = await fetchImpl(`/api/memories/${encodeURIComponent(id)}`)
  return response.ok ? ((await response.json()) as MemoryDetail) : null
}

/** A write: the errors when refused, null when it went through. */
export async function writeMemory(
  id: string,
  verb: 'revise' | 'archive' | 'restore',
  body: Record<string, unknown>,
  fetchImpl: typeof fetch = fetch,
): Promise<string[] | null> {
  const response = await fetchImpl(`/api/memories/${encodeURIComponent(id)}/${verb}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  })
  if (response.ok) return null
  const refusal = (await response.json().catch(() => null)) as { errors?: string[]; message?: string } | null
  return refusal?.errors ?? (refusal?.message ? [refusal.message] : [`${verb} failed (${response.status})`])
}

/** Every memory has a kind, so the kinds' counts (archived included) say whether there is one. */
export function holdsAny(facets: MemoryFacets): boolean {
  return facets.kinds.some((kind) => kind.count > 0)
}
