<script setup lang="ts">
import IndicatorTip from '@/components/IndicatorTip.vue'
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { buildNeedsHuman, type NeedsHumanItem, type RosterSession } from '@/lib/needsHuman'
import { alertCount, alertItems, alertTone } from '@/lib/personAlerts'
import { usePlansStore } from '@/stores/plans-store'
import PersonQueue from '@/components/PersonQueue.vue'
import { PersonIcon } from '@/lib/cardIcons'

/**
 * "Waiting on you", in the top bar on every page: a count of what waits on a person, questions first, and a
 * dropdown of them. The plan half is live with the pushed statuses; the roster is not pushed, so it is polled, as the
 * ready board polls it. Clicking an item, or "Work through them", opens the queue: one item at a
 * time, each ready to act on, moving on by itself as each clears.
 */
const plans = usePlansStore()

const sessions = ref<RosterSession[]>([])
const open = ref(false)
const queueOpen = ref(false)
const queueStart = ref<string | null>(null)

// The run console's bar links its ⚑ here with ?waiting=open (critterstack#56): the list opens, as a click on this one would.
const route = useRoute()
watch(() => route?.query.waiting, (waiting) => {
  if (waiting === 'open') open.value = true
}, { immediate: true })

const POLL_MS = 15_000
let timer: ReturnType<typeof setInterval> | null = null

async function poll(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) sessions.value = ((await response.json()) as { sessions?: RosterSession[] }).sessions ?? []
  } catch {
    // Keep the last roster.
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

const items = computed(() => alertItems(buildNeedsHuman(plans.statuses, sessions.value)))
const tone = computed(() => alertTone(items.value))
const count = computed(() => alertCount(items.value))

/** The queue, at this item: everything goes through it, so working through the rest is Next from there. */
function go(item: NeedsHumanItem): void {
  open.value = false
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
    <IndicatorTip :tip="!plans.complete ? 'Reading the plans…' : count === 0 ? 'Nothing is waiting on you' : `${count} waiting on you: questions first, then merges, partial work, stalled claims and your own steps`" placement="bottom">
      <button
        type="button"
        class="bm-alert-badge"
        data-testid="alert-badge"
        :aria-expanded="open"
        @click="open = !open"
      >
        <span class="bm-alert-icon">⚑</span>
        <!-- No number until every plan's status is in (critterstack#62): a partial count is never the count. -->
        <span v-if="plans.complete" class="bm-alert-count" data-testid="alert-count">{{ count }}</span>
      </button>
    </IndicatorTip>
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
