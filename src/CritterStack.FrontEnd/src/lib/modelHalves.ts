/**
 * The producers' halves of the Event Model: the host's `event-model` export and each spec assembly's
 * half, merged by model name. A half an old build left behind keeps merging into today's canvas, so the page lists
 * them and flags one that has not been pushed for a week while a sibling has. Stale is a flag, never a drop: the host's
 * export may simply be pushed less often. A person may remove one; its producer's next push brings it back.
 */

export interface EventModelHalf {
  source: string
  model: string
  publishedAt: string
  /** How many slices this half carries on its own. */
  slices: number
  /** It names the current model, so the canvas folds it in. */
  merged: boolean
  /** Why it looks stale, or null: old beside a sibling half, or pushed from another repository or checkout. */
  stale: string | null
  /** Where the producer pushed from, when it said. */
  root?: string | null
  repository?: string | null
  branch?: string | null
}

/** "JasperFx/wallets on main at /code/wallets": where a half came from, or null when its producer did not say. */
export function halfOrigin(half: EventModelHalf): string | null {
  const parts = [half.repository, half.branch ? `on ${half.branch}` : null, half.root ? `at ${half.root}` : null].filter((x) => !!x)
  return parts.length > 0 ? parts.join(' ') : null
}

export async function fetchHalves(fetchImpl: typeof fetch = fetch): Promise<EventModelHalf[] | null> {
  try {
    const response = await fetchImpl('/api/event-model/halves')
    return response.ok ? ((await response.json()) as EventModelHalf[]) : null
  } catch {
    return null
  }
}

/**
 * A person takes one half out of its model: the run console's own route (Bobcat.Ui's), named by model too, since one
 * source may push halves of several models.
 */
export async function removeHalf(
  half: Pick<EventModelHalf, 'source' | 'model'>,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(
      `/api/event-model/${encodeURIComponent(half.source)}?name=${encodeURIComponent(half.model)}`,
      { method: 'DELETE' },
    )
    return response.ok ? { ok: true } : { ok: false, reason: response.status === 404 ? 'it is already gone' : `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The merged halves that look stale: what the canvas's banner names. */
export function staleHalves(halves: EventModelHalf[]): EventModelHalf[] {
  return halves.filter((x) => x.merged && x.stale !== null)
}

/** "the host's export" for the default source, else the source as pushed. */
export function halfLabel(half: EventModelHalf): string {
  return half.source === 'default' ? "the host's export (default)" : half.source
}

/** The banner's sentence. */
export function staleBanner(stale: EventModelHalf[]): string | null {
  if (stale.length === 0) return null
  const names = stale.map(halfLabel).join(', ')
  return stale.length === 1
    ? `${names} was ${stale[0]!.stale}, and is still in this model. If an old build left it behind, remove it.`
    : `${stale.length} halves (${names}) look stale beside the newest half (older, or pushed from another checkout), and are still in this model.`
}
