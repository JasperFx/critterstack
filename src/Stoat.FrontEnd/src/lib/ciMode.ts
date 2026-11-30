/** A repository's CI off on purpose (stoat#224): who, when and why, and the commit gate a change is proved with instead. */
export interface CiOff {
  reason?: string | null
  by: string
  at: string
  gate?: string | null
  gateCommand?: string | null
  scope?: string | null
  sentence: string
}

/** Turn a repository's CI off on purpose, or back on (stoat#224). A person's control. */
export async function setCiMode(
  repository: string,
  off: boolean,
  by: string,
  reason = '',
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const query = new URLSearchParams({ by })
  if (off && reason.trim()) query.set('reason', reason.trim())
  try {
    const response = await fetchImpl(`/api/repositories/${repository}/ci-off?${query}`, { method: off ? 'POST' : 'DELETE' })
    if (response.ok) return { ok: true }
    const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}
