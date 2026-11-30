<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { buildNeedsHuman, type NeedsHumanItem, type RosterSession } from '@/lib/needsHuman'
import { alertCount, alertItems, alertTarget, alertTone } from '@/lib/personAlerts'
import { fetchPlanRunners, type PlanRunner } from '@/lib/planRunners'
import { usePlansStore } from '@/stores/plans-store'
import PersonQueue from '@/components/PersonQueue.vue'
import { PersonIcon } from '@/lib/machineControls'

/**
 * "Waiting on you", in the top bar on every page (stoat#141): a count of what waits on a person, questions first, and a
 * dropdown of them. The plan half is live with the pushed statuses; the roster and the runners are not pushed, so they
 * are polled, as the ready board polls them. Clicking an item, or "Work through them", opens the queue (stoat#223): one item at a
 * time, each ready to act on, moving on by itself as each clears.
 */
const plans = usePlansStore()
const router = useRouter()

const sessions = ref<RosterSession[]>([])
const runners = ref<PlanRunner[]>([])
const open = ref(false)
const queueOpen = ref(false)
const queueStart = ref<string | null>(null)

const POLL_MS = 15_000
let timer: ReturnType<typeof setInterval> | null = null

async function poll(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) sessions.value = ((await response.json()) as { sessions?: RosterSession[] }).sessions ?? []
  } catch {
    // Keep the last roster.
  }
  try {
    runners.value = await fetchPlanRunners()
  } catch {
    // Keep the last runners.
  }
}

onMounted(() => {
  // The statuses arrive with the socket's hydration; a direct load fetches them for pages that do not.
  if (Object.keys(plans.statuses).length === 0) {
    void plans.fetchPlans().then(() => Promise.all(plans.summaries.filter((p) => p.valid).map((p) => plans.fetchStatus(p.slug))))
  }
  void poll()
  timer = setInterval(() => void poll(), POLL_MS)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
})

const items = computed(() => alertItems(buildNeedsHuman(plans.statuses, sessions.value, runners.value)))
const tone = computed(() => alertTone(items.value))
const count = computed(() => alertCount(items.value))

/** The queue, at this item: everything goes through it, so working through the rest is Next from there. Information is not an ask,
 * so it keeps today's behaviour of going straight to its page. */
function go(item: NeedsHumanItem): void {
  open.value = false
  if (item.info) {
    const target = alertTarget(item)
    if (target?.kind === 'route') void router.push(target.to)
    return
  }
  queueStart.value = item.key
  queueOpen.value = true
}

function workThrough(): void {
  open.value = false
  queueStart.value = null
  queueOpen.value = true
}
</script>

<template>
  <div class="bm-alert" :data-tone="tone">
    <button
      type="button"
      class="bm-alert-badge"
      data-testid="alert-badge"
      :title="count === 0 ? 'Nothing is waiting on you' : `${count} waiting on you`"
      :aria-expanded="open"
      @click="open = !open"
    >
      <span class="bm-alert-icon">⚑</span>
      <span class="bm-alert-count">{{ count }}</span>
    </button>
    <div v-if="open" class="bm-alert-menu" role="menu" data-testid="alert-menu">
      <div v-if="items.length === 0" class="bm-alert-empty">Nothing is waiting on you.</div>
      <button v-else-if="count > 0" type="button" class="bm-alert-work" data-testid="alert-work-through" @click="workThrough">
        Work through them ({{ count }}) ▶
      </button>
      <button
        v-for="item in items"
        :key="item.key"
        type="button"
        class="bm-alert-item"
        role="menuitem"
        :data-reason="item.reason"
        :class="{ 'is-info': item.info }"
        :style="{ '--plan-color': item.color ?? 'transparent' }"
        @click="go(item)"
      >
        <span class="bm-alert-reason"><template v-if="item.reason === 'person'">{{ PersonIcon }} </template>{{ item.reason }}</span>
        <span class="bm-alert-title">{{ item.title }}</span>
        <span class="bm-alert-why">{{ item.why }}</span>
      </button>
    </div>
    <PersonQueue :open="queueOpen" :items="items" :start="queueStart" @close="queueOpen = false" />
  </div>
</template>

<style scoped>
.bm-alert {
  position: relative;
  align-self: center;
}

.bm-alert-badge {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  border: 1px solid var(--bm-divider);
  background: none;
  border-radius: 12px;
  padding: 2px 10px;
  font-size: 12px;
  color: var(--bm-menu-text);
  cursor: pointer;
}

.bm-alert[data-tone='waiting'] .bm-alert-badge {
  color: var(--bm-state-running);
  border-color: currentColor;
}

.bm-alert[data-tone='urgent'] .bm-alert-badge {
  color: #fff;
  background: var(--bm-state-failed);
  border-color: var(--bm-state-failed);
}

.bm-alert-menu {
  position: absolute;
  right: 0;
  top: calc(100% + 6px);
  z-index: 50;
  width: 420px;
  max-height: 60vh;
  overflow: auto;
  background: var(--el-bg-color-overlay, #fff);
  border: 1px solid var(--bm-divider);
  border-radius: 8px;
  box-shadow: 0 8px 24px rgba(0, 0, 0, 0.12);
  padding: 4px;
}

.bm-alert-work {
  width: 100%;
  border: none;
  border-bottom: 1px solid var(--bm-divider);
  background: none;
  padding: 8px;
  font-weight: 600;
  text-align: left;
  cursor: pointer;
}

.bm-alert-work:hover {
  background: var(--bm-menu-hover);
}

.bm-alert-empty {
  padding: 10px;
  font-size: 12px;
  color: var(--stoat-neutral-500);
}

.bm-alert-item {
  display: grid;
  grid-template-columns: 70px 1fr;
  gap: 2px 8px;
  width: 100%;
  text-align: left;
  border: none;
  border-left: 3px solid var(--plan-color);
  background: none;
  padding: 6px 8px;
  cursor: pointer;
  border-radius: 4px;
}

.bm-alert-item.is-info {
  opacity: 0.7;
}

.bm-alert-item:hover {
  background: var(--bm-menu-hover);
}

.bm-alert-reason {
  grid-row: span 2;
  font-size: 11px;
  text-transform: uppercase;
  color: var(--stoat-neutral-500);
}

.bm-alert-title {
  font-size: 13px;
}

.bm-alert-why {
  font-size: 12px;
  color: var(--stoat-neutral-500);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
