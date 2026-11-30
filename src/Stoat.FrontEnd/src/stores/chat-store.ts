import { defineStore } from 'pinia'
import { ref } from 'vue'

/**
 * Which node's agent chat is open (stoat#141). One dialog for the whole app, mounted beside the top bar, so the alert,
 * the ready board's strip and a card's question all open the same conversation.
 */
export const useChatStore = defineStore('chat', () => {
  const target = ref<{ plan: string; node: string } | null>(null)

  function open(plan: string, node: string) {
    target.value = { plan, node }
  }

  function close() {
    target.value = null
  }

  return { target, open, close }
})
