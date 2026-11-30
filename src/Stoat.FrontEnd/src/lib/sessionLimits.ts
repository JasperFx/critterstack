/** Set, clear or release a session limit (stoat#197). No repository means the whole machine; a limit of 0 is a hold. */
export async function setSessionLimit(
  request: { repository: string | null; limit?: number | null; release?: boolean; reason?: string; by: string },
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl('/api/plans/limits', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    })
    if (response.ok) return { ok: true }
    return { ok: false, reason: `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}
