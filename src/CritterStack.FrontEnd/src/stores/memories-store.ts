import { ref } from 'vue'
import { defineStore } from 'pinia'
import { holdsAny, loadFacets } from '@/lib/memoriesApi'

export interface MemoryChange {
  memoryId: string
  scope: string
  change: string
  by: string
  at: string
}

/**
 * Memory pushes. The push names WHICH memory changed, not its
 * new content, so the screen re-reads instead of folding — one definition of how a memory loads.
 * `changes` is a counter a view can watch; `last` says which memory, so an open one can refresh.
 */
export const useMemoriesStore = defineStore('memories', () => {
  const changes = ref(0)
  const last = ref<MemoryChange | null>(null)

  /**
   * Whether the store holds any memory, archived ones included (critterstack#57): the Memories tab shows only then. Null until
   * asked. A `memory_changed` push makes it true: something was recorded.
   */
  const any = ref<boolean | null>(null)

  function notify(change: MemoryChange): void {
    last.value = change
    changes.value++
    any.value = true
  }

  async function checkAny(fetchImpl: typeof fetch = fetch): Promise<void> {
    try {
      const facets = await loadFacets(true, fetchImpl)
      if (facets) any.value = holdsAny(facets)
    } catch {
      // Keep what we knew.
    }
  }

  return { changes, last, any, notify, checkAny }
})

