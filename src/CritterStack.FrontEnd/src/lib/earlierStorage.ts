/**
 * This browser's settings under the keys an earlier version wrote, moved once to today's (critterstack#72). ⚠️ The only
 * place in the page that spells the earlier name: a migration has to name what it migrates from. A key already set under
 * today's name wins; the earlier one is removed either way.
 */
const MOVES: ReadonlyArray<readonly [earlier: string, current: string]> = [
  ['stoat.by', 'critterstack.by'],
  ['stoat.memories.by', 'critterstack.by'],
  ['stoat.planLens.stalledDefault', 'critterstack.planLens.stalledDefault'],
]

let moved = false

/** Move the earlier keys, once per page load. Storage can be missing or refuse: then nothing moves. */
export function moveEarlierKeys(storage: Storage | undefined = globalThis.localStorage): void {
  if (moved || !storage) return
  moved = true
  try {
    for (const [earlier, current] of MOVES) {
      const value = storage.getItem(earlier)
      if (value === null) continue
      if (!storage.getItem(current)?.trim() && value.trim()) storage.setItem(current, value)
      storage.removeItem(earlier)
    }
  } catch {
    // Not moved; the setting is asked for again.
  }
}

/** For tests: let the next call move again. */
export function resetEarlierKeysMove(): void {
  moved = false
}
