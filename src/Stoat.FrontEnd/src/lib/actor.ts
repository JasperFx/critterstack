import { ref } from 'vue'

/**
 * Who this browser's person is, for every write that records it: a merge policy, an answer, a note, a memory revision.
 * critterstack has no sign-in, so this is the name the topbar's "You" field gave, kept in this browser only. Before the
 * walkthrough of 2026-10-27 it was set only on the memories screen ("Editing as"), so most people never set it and
 * every control was recorded as `stoat-ui` (now `critterstack-ui`). The storage keys keep their earlier names, so a
 * name this browser gave before is still found.
 */
const KEY = 'stoat.by'
// The memories screen's own key, read so a name set there before is not lost.
const LEGACY = 'stoat.memories.by'

function stored(): string {
  try {
    for (const key of [KEY, LEGACY]) {
      const value = localStorage.getItem(key)?.trim()
      if (value) return value
    }
  } catch {
    // Storage unavailable: nobody said.
  }
  return ''
}

/** The name as the topbar field shows it; empty when nobody said. */
export const actorName = ref(stored())

/** Set the name, for this browser. */
export function setActorName(value: string): void {
  actorName.value = value
  try {
    localStorage.setItem(KEY, value.trim())
  } catch {
    // Not remembered next time; what is recorded now still carries it.
  }
}

/** Who a write is recorded as when nobody said; the server records the same when no name comes. */
export const ANONYMOUS = 'critterstack-ui'

/** True for the anonymous name, including `stoat-ui`, which an earlier Stoat recorded for the same. Never shown as a name. */
export function isAnonymous(name: string | null | undefined): boolean {
  return name === ANONYMOUS || name === 'stoat-ui'
}

/** Who a write is recorded as: the name this browser gave, else `critterstack-ui`. Read at the moment of the write. */
export function currentActor(): string {
  return stored() || ANONYMOUS
}
