<script setup lang="ts">
import { computed, ref } from 'vue'
import { startCommand } from '@/lib/startCommand'

// A copy-to-start line for a node nobody has started (stoat#186). Stoat launches nothing; a person runs this from a checkout.
const props = defineProps<{ plan: string; node: { id: string; skills?: string[] | null } }>()

const command = computed(() => startCommand(props.plan, props.node))
const copied = ref(false)

// Typed through globalThis rather than the DOM lib, so the vitest config (`lib: []`) can check what imports this.
type Clipboard = { writeText(text: string): Promise<void> }

async function copy(): Promise<void> {
  const clipboard = (globalThis as { navigator?: { clipboard?: Clipboard } }).navigator?.clipboard
  if (!clipboard) return
  await clipboard.writeText(command.value)
  copied.value = true
  setTimeout(() => (copied.value = false), 2000)
}
</script>

<template>
  <div class="bm-start-node" data-test="start-node">
    <code>{{ command }}</code>
    <button type="button" title="Run it from a checkout of this node's repository" @click="copy">{{ copied ? 'copied' : 'copy' }}</button>
  </div>
</template>

<style scoped>
.bm-start-node {
  align-items: flex-start;
  display: flex;
  font-size: 12px;
  gap: 8px;
  margin-top: 4px;
}

.bm-start-node code {
  overflow-wrap: anywhere;
}
</style>
