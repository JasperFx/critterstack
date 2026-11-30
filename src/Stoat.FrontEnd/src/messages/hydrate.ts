import { relayToStore } from './relayToStore'
import { usePlansStore } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'

interface RunSummaryDto {
  runId: string
  orphaned: boolean
  repository: string
  repositorySlug?: string | null
}

/**
 * Seed both halves of the SPA on page load and on every SignalR reconnect, so a fresh tab shows
 * current state immediately instead of waiting for the next live event.
 *
 * The two halves hydrate by genuinely different mechanisms, and that is structural rather than
 * incidental. A run is an event stream whose only faithful reconstruction is a REPLAY; a plan's
 * status is DERIVED from observations the server already holds, so refetching the derivation is
 * not a shortcut past a replay — it is the whole of the state.
 *
 * Both are best-effort and independent: a dead half must not blank the other.
 */
export async function hydrateFromServer(fetchImpl: typeof fetch = fetch): Promise<void> {
  await Promise.all([hydratePlans(fetchImpl), hydrateRuns(fetchImpl)])
}

/**
 * Plans, and the status of every valid one — so the plan list renders node counts without a
 * per-card fetch storm on mount.
 */
async function hydratePlans(fetchImpl: typeof fetch): Promise<void> {
  const plans = usePlansStore()
  await plans.fetchPlans(fetchImpl)
  await Promise.all(
    plans.summaries.filter((p) => p.valid).map((p) => plans.fetchStatus(p.slug, fetchImpl)),
  )
}

/**
 * Seed the runs store from the server's registry.
 *
 * The mechanism is deliberately a REPLAY, not a snapshot DTO: the server's NDJSON archive is
 * the same event stream the live SignalR path delivers, so hydration reuses the store's own
 * fold via relayToStore — one reduction, two transports, nothing to keep in sync. Replay over
 * already-arrived live events is safe because the store's handlers upsert (see the stepId
 * guard in handleStepStarted).
 */
async function hydrateRuns(fetchImpl: typeof fetch): Promise<void> {
  let summaries: RunSummaryDto[]
  try {
    const response = await fetchImpl('/api/runs')
    if (!response.ok) return
    summaries = (await response.json()) as RunSummaryDto[]
  } catch {
    return // Hydration is best-effort; the live stream still works without it.
  }

  const store = useRunsStore()
  store.pruneTo(summaries.map((s) => s.runId))
  store.learnRepositories(summaries)

  for (const summary of summaries) {
    try {
      const response = await fetchImpl(`/api/runs/${summary.runId}/export?format=ndjson`)
      if (!response.ok) continue

      const ndjson = await response.text()
      for (const line of ndjson.split('\n')) {
        const trimmed = line.trim()
        if (!trimmed) continue
        try {
          // Archived lines are flat events with an inline `type` — wrap into the
          // {type, data} envelope shape the dispatcher expects.
          const event = JSON.parse(trimmed) as { type: string }
          relayToStore({ type: event.type, data: event })
        } catch {
          // A torn line must not sink the rest of the replay.
        }
      }

      if (summary.orphaned) store.markOrphaned(summary.runId)
    } catch {
      // Skip this run, keep hydrating the others.
    }
  }
}
