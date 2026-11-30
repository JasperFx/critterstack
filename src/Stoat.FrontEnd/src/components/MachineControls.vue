<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { usePlansStore } from '@/stores/plans-store'
import { currentActor } from '@/lib/actor'
import { setSessionLimit } from '@/lib/sessionLimits'
import {
  liveAgents, machineHeld, machineLimit, machineLimitLabel, runningAgents, workingClaims, type Roster, type RosterState,
} from '@/lib/machineControls'

/**
 * The machine, in the top bar on every page (stoat#236): how many agents are running now, and its hold and session limit (stoat#197),
 * which used to be a plan header's "Hold machine" although it holds every plan. The roster is not pushed, so it is polled, gently.
 */
const plans = usePlansStore()
const roster = ref<Roster>({})
const sessions = computed<RosterState[]>(() => roster.value.sessions ?? [])
const editing = ref(false)
const value = ref<number | null>(null)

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
const limit = computed(() => machineLimit(plans.statuses))
const held = computed(() => machineHeld(limit.value))
const limitLabel = computed(() => machineLimitLabel(limit.value))

async function refresh(): Promise<void> {
  await Promise.all(Object.keys(plans.statuses).map((slug) => plans.fetchStatus(slug)))
}

async function toggleHold(): Promise<void> {
  if (held.value) {
    const sent = await setSessionLimit({ repository: null, release: true, by: currentActor() })
    if (!sent.ok) ElMessage.error(`The release did not land: ${sent.reason}`)
    await refresh()
    return
  }
  let reason = ''
  try {
    const answer = await ElMessageBox.prompt('Why? Every held node says this, so people know when it can lift.', 'Hold the whole machine?', {
      confirmButtonText: 'Hold', cancelButtonText: 'Cancel',
    })
    reason = (answer as { value?: string }).value ?? ''
  } catch {
    return
  }
  const sent = await setSessionLimit({ repository: null, limit: 0, reason, by: currentActor() })
  if (!sent.ok) ElMessage.error(`The hold did not land: ${sent.reason}`)
  await refresh()
}

function edit(): void {
  value.value = limit.value && limit.value.limit > 0 ? limit.value.limit : 2
  editing.value = true
}

async function save(next: number | null): Promise<void> {
  const sent = await setSessionLimit({ repository: null, limit: next, by: currentActor() })
  if (!sent.ok) ElMessage.error(`The limit did not land: ${sent.reason}`)
  editing.value = false
  await refresh()
}
</script>

<template>
  <div class="bm-machine" data-testid="machine-controls">
    <span
      class="bm-machine-agents"
      :class="{ 'is-busy': working > 0 }"
      data-testid="running-agents"
      :title="`${working} claim${working === 1 ? '' : 's'} being worked across active plans · ${live} Claude session${live === 1 ? '' : 's'} on this machine, ${running} running`"
    >⟳ {{ working }}</span>
    <button
      type="button"
      class="bm-machine-hold"
      :class="{ 'is-on': held }"
      :aria-pressed="held"
      data-testid="machine-hold"
      :aria-label="held ? 'The machine is held: release it' : 'Hold the machine'"
      :title="held
        ? `The machine is on hold${limit?.reason ? `: ${limit.reason}` : ''}. No new work on any plan; running work carries on. Click to release.`
        : 'Hold the machine: no new work on any plan until someone releases it. Work already running carries on.'"
      @click="toggleHold"
    >⏸<span v-if="held"> Held</span></button>
    <template v-if="editing">
      <input v-model.number="value" type="number" min="1" class="bm-machine-input" data-testid="machine-limit-input" aria-label="Machine session limit" />
      <button type="button" data-testid="machine-limit-save" @click="save(value)">set</button>
      <button v-if="limit && limit.limit > 0" type="button" data-testid="machine-limit-clear" @click="save(null)">clear</button>
      <button type="button" @click="editing = false">cancel</button>
    </template>
    <button
      v-else-if="!held"
      type="button"
      class="bm-machine-limit"
      :aria-pressed="!!limit"
      data-testid="machine-limit"
      :title="limit
        ? `${limitLabel} sessions working on this machine: how many may work at once, across every plan and runner. Click to change it.`
        : 'No machine limit: any number of sessions may work at once. Click to set one.'"
      @click="edit"
    >{{ limitLabel }}</button>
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

.bm-machine-hold,
.bm-machine-limit {
  padding: 2px 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-300);
  font-size: 12px;
  cursor: pointer;
  white-space: nowrap;
}

.bm-machine-hold.is-on {
  border-color: var(--bm-state-failed);
  color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-machine-limit[aria-pressed='true'] {
  border-color: var(--el-color-warning);
}

.bm-machine-input {
  width: 48px;
}
</style>
