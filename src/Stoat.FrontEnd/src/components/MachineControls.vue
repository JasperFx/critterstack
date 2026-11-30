<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { liveAgents, runningAgents, workingClaims, type Roster, type RosterState } from '@/lib/machineControls'

/**
 * The machine, in the top bar on every page (stoat#236): how many claims are being worked now. The roster is not pushed, so it is
 * polled, gently.
 */
const roster = ref<Roster>({})
const sessions = computed<RosterState[]>(() => roster.value.sessions ?? [])

const POLL_MS = 30_000
let timer: ReturnType<typeof setInterval> | null = null

async function poll(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) roster.value = (await response.json()) as Roster
  } catch {
    // Keep the last roster.
  }
}

onMounted(() => {
  void poll()
  timer = setInterval(() => void poll(), POLL_MS)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
})

const working = computed(() => workingClaims(roster.value))
const running = computed(() => runningAgents(sessions.value))
const live = computed(() => liveAgents(sessions.value))
</script>

<template>
  <div class="bm-machine" data-testid="machine-controls">
    <span
      class="bm-machine-agents"
      :class="{ 'is-busy': working > 0 }"
      data-testid="running-agents"
      :title="`${working} claim${working === 1 ? '' : 's'} being worked across active plans · ${live} Claude session${live === 1 ? '' : 's'} on this machine, ${running} running`"
    >⟳ {{ working }}</span>
  </div>
</template>

<style scoped>
.bm-machine {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 12px;
}

.bm-machine-agents {
  color: var(--stoat-neutral-400);
  white-space: nowrap;
}

.bm-machine-agents.is-busy {
  color: var(--bm-state-running);
}
</style>
