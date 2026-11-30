import { ref } from 'vue'
import { defineStore } from 'pinia'

export interface MemoryChange {
  memoryId: string
  scope: string
  change: string
  by: string
  at: string
}

/**
 * Memory pushes (stoat#39, surfaced by stoat#73). The push names WHICH memory changed, not its
 * new content, so the screen re-reads instead of folding — one definition of how a memory loads.
 * `changes` is a counter a view can watch; `last` says which memory, so an open one can refresh.
 */
export const useMemoriesStore = defineStore('memories', () => {
  const changes = ref(0)
  const last = ref<MemoryChange | null>(null)

  function notify(change: MemoryChange): void {
    last.value = change
    changes.value++
  }

  return { changes, last, notify }
})
