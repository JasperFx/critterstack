<script setup lang="ts">
import { ref } from 'vue'
import type { AgentResume } from '@/lib/agentBoard'

/**
 * The way back into the context of an agent whose session is gone (stoat#113): `cd <worktree> && claude --resume <session>`,
 * with a copy button. Compact on a card (an icon whose tooltip is the command), the command in full otherwise.
 */
const props = defineProps<{ resume: AgentResume; compact?: boolean }>()

const copied = ref(false)
let copiedTimer: ReturnType<typeof setTimeout> | null = null

// Typed through globalThis rather than the DOM lib, so the vitest config (`lib: []`) can check what imports this.
type Clipboard = { writeText(text: string): Promise<void> }

async function copy(): Promise<void> {
  const clipboard = (globalThis as { navigator?: { clipboard?: Clipboard } }).navigator?.clipboard
  if (!clipboard) return
  await clipboard.writeText(props.resume.command)
  copied.value = true
  if (copiedTimer !== null) clearTimeout(copiedTimer)
  copiedTimer = setTimeout(() => (copied.value = false), 2000)
}

const title = `Resume the agent in its own context (session ${props.resume.session}) — click to copy:\n${props.resume.command}`
</script>

<template>
  <!-- Icon-only when compact: a card's row cannot grow. The tooltip says what it is and the command. -->
  <button v-if="compact" type="button" class="bm-resume is-compact" :title="title" aria-label="resume the agent" @click="copy">
    {{ copied ? '✓' : '↩' }}
  </button>
  <span v-else class="bm-resume">
    <code class="bm-resume-command" :title="title">{{ resume.command }}</code>
    <button type="button" class="bm-resume-copy" :title="title" @click="copy">{{ copied ? 'copied' : 'copy' }}</button>
  </span>
</template>

<style scoped>
.bm-resume {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}

.bm-resume-command {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 11px;
  color: var(--stoat-neutral-300);
}

.bm-resume-copy,
.bm-resume.is-compact {
  flex: none;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 18px;
  color: var(--stoat-neutral-300);
  cursor: pointer;
  white-space: nowrap;
}

.bm-resume.is-compact {
  border-color: var(--bm-state-retrying);
  color: var(--bm-state-retrying);
}
</style>
