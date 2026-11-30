<script setup lang="ts">
import { onMounted, onUnmounted, ref, watch } from 'vue'
import RepoIcon from '@/components/RepoIcon.vue'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import { externalLink } from '@/lib/nodeLinks'
import { currentActor } from '@/lib/actor'
import { loadLanes, setGateStandIn, stepProgress, type RepositoryGate, type LaneAgent, type LaneItem, type RepositoryLane, type RepositoryLanes } from '@/lib/repositoryLanes'
import { usePlansStore } from '@/stores/plans-store'
import { formatRelative, useNow } from '@/composables/time'

/**
 * Where work stands, one lane per repository (stoat#74): who is in it and doing what, what every
 * plan wants of it — being worked, ready, waiting — and what it last ran. Derived on the server
 * from the same snapshots as the plan pages and the roster, so a lane never disagrees with them.
 */
const plans = usePlansStore()
const now = useNow()

const lanes = ref<RepositoryLanes | null>(null)

async function refresh(): Promise<void> {
  try {
    lanes.value = (await loadLanes()) ?? lanes.value
  } catch {
    // A dead backend keeps the last lanes rather than blanking the page.
  }
}

// A plan-status push means a claim, an observation or the plan itself moved — refetch, debounced
// because one change can push several plans. Sessions coming and going push nothing a plan sees,
// so a slow poll covers them.
let debounce: ReturnType<typeof setTimeout> | null = null
watch(() => plans.statuses, () => {
  if (debounce !== null) clearTimeout(debounce)
  debounce = setTimeout(() => void refresh(), 300)
})

const POLL_MS = 15_000
let timer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  void refresh()
  timer = setInterval(() => void refresh(), POLL_MS)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
  if (debounce !== null) clearTimeout(debounce)
})

/** A person's word that merge-on-green may read this gate instead of CI (stoat#189). */
async function toggleStandIn(slug: string, gate: RepositoryGate): Promise<void> {
  await setGateStandIn(slug, gate.name, !gate.standsIn, currentActor())
  await refresh()
}

/** Waiting work can be long; a lane shows the first few and says how many more. */
const WAITING_SHOWN = 4
const expanded = ref(new Set<string>())

function waitingShown(slug: string, items: LaneItem[]): LaneItem[] {
  return expanded.value.has(slug) ? items : items.slice(0, WAITING_SHOWN)
}

function expand(slug: string): void {
  expanded.value = new Set([...expanded.value, slug])
}

/** The lane's three work columns: in hand, next, later. */
function columnsOf(lane: RepositoryLane): { key: string; title: string; items: LaneItem[] }[] {
  return [
    { key: 'working', title: 'Being worked', items: lane.working },
    { key: 'ready', title: 'Ready', items: lane.ready },
    { key: 'waiting', title: 'Waiting', items: waitingShown(lane.slug, lane.waiting) },
  ]
}

function agentName(agent: LaneAgent): string {
  return agent.name || agent.sessionId.slice(0, 8)
}

function ago(iso: string | null): string {
  return formatRelative(iso, now.value) ?? ''
}

function githubUrl(slug: string): string {
  return `https://github.com/${slug}`
}
</script>

<template>
  <div>
    <h2>Repositories</h2>
    <el-empty
      v-if="lanes && lanes.lanes.length === 0"
      description="No repositories yet: none registered, none named by a plan, no agent in one, no run from one"
    />

    <section v-for="lane in lanes?.lanes ?? []" :key="lane.slug" class="bm-lane" :data-slug="lane.slug">
      <header class="bm-lane-head">
        <a :href="githubUrl(lane.slug)" target="_blank" rel="noopener" class="bm-lane-slug"><RepoIcon :repository="lane.slug" :size="16" />{{ lane.slug }}</a>
        <span v-if="!lane.registered" class="bm-lane-unregistered" title="Named by a plan, a session or a run, but never registered">unregistered</span>
        <span class="bm-lane-counts">
          <span v-if="lane.working.length">{{ lane.working.length }} in progress</span>
          <span v-if="lane.ready.length">{{ lane.ready.length }} ready</span>
          <span v-if="lane.waiting.length">{{ lane.waiting.length }} waiting</span>
          <span v-if="lane.done">{{ lane.done }} done</span>
        </span>
      </header>
      <div v-if="lane.gates?.some((x) => x.role)" class="bm-lane-gates" data-test="lane-gates">
        <span v-for="gate in lane.gates.filter((x) => x.role)" :key="gate.name" class="bm-lane-gate" :title="gate.command">
          {{ gate.name }} ({{ gate.role }}{{ gate.checkout === 'primary' ? ', primary checkout' : '' }})
          <button type="button" data-test="gate-stand-in" :title="gate.standsIn ? `${gate.standsInBy} lets merge-on-green read this instead of CI` : 'Let merge-on-green read this gate instead of CI'" @click="toggleStandIn(lane.slug, gate)">
            {{ gate.standsIn ? 'stands in for CI ✓' : 'stand in for CI' }}
          </button>
        </span>
      </div>

      <div class="bm-lane-grid">
        <div class="bm-lane-col">
          <h4>Agents</h4>
          <p v-if="lane.agents.length === 0" class="bm-lane-none">nobody here</p>
          <router-link
            v-for="agent in lane.agents"
            :key="agent.sessionId"
            :to="{ name: 'agent', params: { sessionId: agent.sessionId } }"
            class="bm-lane-agent"
            :data-state="agent.state"
          >
            <span class="bm-lane-agent-head">
              <span class="bm-state-dot" />
              <span class="bm-lane-agent-name">{{ agentName(agent) }}</span>
              <span class="bm-lane-muted">{{ agent.state }}<span v-if="agent.provenance === 'declared'"> · declared</span></span>
            </span>
            <span v-if="agent.activity || agent.intent" class="bm-lane-agent-doing">{{ agent.activity ?? agent.intent }}</span>
            <span class="bm-lane-muted">
              <span v-if="agent.branch">{{ agent.branch }} · </span>{{ ago(agent.lastActivityAt) }}
              <span v-if="agent.claims.length"> · holds {{ agent.claims.map((c) => c.node).join(', ') }}</span>
            </span>
          </router-link>
        </div>

        <div v-for="column in columnsOf(lane)" :key="column.key" class="bm-lane-col" :data-column="column.key">
          <h4>{{ column.title }}</h4>
          <p v-if="column.items.length === 0" class="bm-lane-none">nothing</p>
          <div v-for="item in column.items" :key="`${item.plan}/${item.node}`" class="bm-lane-item" :style="{ '--plan-color': item.planColor }">
            <span class="bm-lane-item-head">
              <a v-if="externalLink(item)" :href="externalLink(item)!" target="_blank" rel="noopener" class="bm-lane-kind" :title="item.ref ?? ''">
                <NodeKindIcon :kind="item.kind" />
              </a>
              <NodeKindIcon v-else :kind="item.kind" class="bm-lane-kind" />
              <router-link :to="{ name: 'plan', params: { slug: item.plan } }" class="bm-lane-item-title" :title="`${item.plan} / ${item.node}`">
                {{ item.title }}
              </router-link>
            </span>
            <span class="bm-lane-muted">
              <span class="bm-lane-plan">{{ item.plan }}</span> · {{ item.status }}
            </span>
            <span v-if="item.claimedBy" class="bm-lane-claim" :data-health="item.claimHealth ?? 'unlinked'">
              <span class="bm-state-dot" />
              <router-link v-if="item.claimSession" :to="{ name: 'agent', params: { sessionId: item.claimSession } }">{{ item.claimedBy }}</router-link>
              <span v-else>{{ item.claimedBy }}</span>
              <span class="bm-lane-muted"> · {{ item.claimHealth ?? 'unlinked' }}</span>
              <span v-if="stepProgress(item.steps)" class="bm-lane-muted"> · {{ stepProgress(item.steps) }}</span>
            </span>
          </div>
          <button
            v-if="column.key === 'waiting' && lane.waiting.length > column.items.length"
            type="button"
            class="bm-lane-more"
            @click="expand(lane.slug)"
          >
            {{ lane.waiting.length - column.items.length }} more
          </button>
        </div>

        <div class="bm-lane-col">
          <h4>Recent runs</h4>
          <p v-if="lane.runs.length === 0" class="bm-lane-none">none observed</p>
          <router-link
            v-for="run in lane.runs"
            :key="run.runId"
            :to="{ name: 'run', params: { runId: run.runId } }"
            class="bm-lane-run"
            :data-verdict="run.verdict"
          >
            <span class="bm-state-dot" />
            <span class="bm-lane-run-suite">{{ run.suite }}</span>
            <span class="bm-lane-muted">
              {{ run.verdict }}<span v-if="run.failed"> ({{ run.failed }} failed)</span> · {{ ago(run.finishedAt ?? run.startedAt) }}
            </span>
          </router-link>
        </div>
      </div>
    </section>

    <section v-if="lanes && lanes.unplaced.length" class="bm-lane bm-lane-unplaced">
      <header class="bm-lane-head">
        <span class="bm-lane-slug">No repository</span>
        <span class="bm-lane-muted">agents whose checkout names no git remote this box could read</span>
      </header>
      <div class="bm-lane-unplaced-list">
        <router-link
          v-for="agent in lanes.unplaced"
          :key="agent.sessionId"
          :to="{ name: 'agent', params: { sessionId: agent.sessionId } }"
          class="bm-lane-agent"
          :data-state="agent.state"
        >
          <span class="bm-lane-agent-head">
            <span class="bm-state-dot" />
            <span class="bm-lane-agent-name">{{ agentName(agent) }}</span>
            <span class="bm-lane-muted">{{ agent.state }}</span>
          </span>
        </router-link>
      </div>
    </section>
  </div>
</template>

<style scoped>
.bm-lane {
  margin-bottom: 14px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 8px;
  background: var(--stoat-surface);
}

.bm-lane-head {
  display: flex;
  align-items: baseline;
  gap: 12px;
  padding: 10px 14px;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-lane-slug {
  font-weight: 500;
  color: var(--stoat-coat);
  text-decoration: none;
}

a.bm-lane-slug:hover {
  color: var(--bm-link);
}

.bm-lane-unregistered {
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-lane-gates {
  display: flex;
  flex-wrap: wrap;
  font-size: 12px;
  gap: 12px;
  padding: 4px 10px 8px;
}

.bm-lane-counts {
  display: flex;
  gap: 12px;
  margin-left: auto;
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-lane-grid {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
}

@media (max-width: 1100px) {
  .bm-lane-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 640px) {
  .bm-lane-grid {
    grid-template-columns: 1fr;
  }
}

.bm-lane-col {
  min-width: 0;
  padding: 8px 12px 12px;
  border-right: 1px solid var(--bm-divider);
}

.bm-lane-col:last-child {
  border-right: none;
}

.bm-lane-col h4 {
  margin: 0 0 6px;
  font-size: 11px;
  font-weight: 500;
  letter-spacing: 0.04em;
  text-transform: uppercase;
  color: var(--stoat-neutral-500);
}

.bm-lane-none {
  margin: 0;
  font-size: 12px;
  color: var(--stoat-neutral-600);
}

.bm-lane-muted {
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-lane-agent,
.bm-lane-item,
.bm-lane-run {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin-bottom: 6px;
  padding: 6px 8px;
  border-radius: 6px;
  background: var(--stoat-surface-soft);
  color: inherit;
  text-decoration: none;
  font-size: 13px;
  min-width: 0;
}

.bm-lane-item {
  border-left: 3px solid var(--plan-color, var(--stoat-neutral-700));
}

a.bm-lane-agent:hover,
a.bm-lane-run:hover {
  background: var(--bm-menu-hover);
}

.bm-lane-agent-head,
.bm-lane-item-head {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
}

.bm-lane-agent-name,
.bm-lane-item-title,
.bm-lane-run-suite {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-lane-item-title {
  color: var(--stoat-coat);
  text-decoration: none;
}

.bm-lane-item-title:hover {
  color: var(--bm-link);
}

.bm-lane-agent-doing {
  font-size: 12px;
  color: var(--stoat-neutral-300);
}

.bm-lane-kind {
  display: inline-flex;
  flex: none;
  color: var(--stoat-neutral-400);
}

.bm-lane-claim {
  display: flex;
  align-items: center;
  gap: 4px;
  font-size: 12px;
}

.bm-lane-claim a {
  color: var(--bm-link);
}

.bm-lane-run {
  flex-direction: row;
  align-items: center;
  gap: 6px;
}

.bm-lane-more {
  padding: 0;
  border: none;
  background: none;
  font-size: 12px;
  color: var(--bm-link);
  cursor: pointer;
}

.bm-state-dot {
  flex: none;
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--stoat-neutral-600);
}

[data-state='running'] .bm-state-dot,
[data-health='held'] .bm-state-dot,
[data-verdict='passed'] .bm-state-dot {
  background: var(--bm-state-passed);
}

[data-state='awaiting-input'] .bm-state-dot,
[data-state='idle'] .bm-state-dot,
[data-health='stalled'] .bm-state-dot {
  background: var(--bm-state-retrying);
}

[data-health='orphaned'] .bm-state-dot,
[data-verdict='failed'] .bm-state-dot,
[data-verdict='orphaned'] .bm-state-dot {
  background: var(--bm-state-failed);
}

[data-verdict='running'] .bm-state-dot {
  background: var(--bm-state-running);
}

.bm-lane-unplaced-list {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  padding: 10px 14px;
}
</style>
