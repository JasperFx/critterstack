<script setup lang="ts">
import PageLoading from '@/components/PageLoading.vue'
import { verdictWords } from '@/lib/runVerdict'
import { foldRuns } from '@/lib/runFold'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { claimHealthTip, sessionStateTip, statusTip, verdictTip } from '@/lib/indicatorTips'
import { onMounted, onUnmounted, ref, watch } from 'vue'
import RepoIcon from '@/components/RepoIcon.vue'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import { externalLink } from '@/lib/nodeLinks'
import { currentActor } from '@/lib/actor'
import { laneColumns, loadLanes, setCheckMayCancel, setCheckMayFail, setGateStandIn, statusWords, stepProgress, type RepositoryGate, type LaneAgent, type LaneItem, type RepositoryLane, type RepositoryLanes } from '@/lib/repositoryLanes'
import { usePlansStore } from '@/stores/plans-store'
import { formatRelative, useNow } from '@/composables/time'

/**
 * Where work stands, one lane per repository: who is in it and doing what, what every
 * plan wants of it — being worked, ready, waiting — and what it last ran. Derived on the server
 * from the same snapshots as the plan pages and the roster, so a lane never disagrees with them.
 */
const plans = usePlansStore()
const now = useNow()

const lanes = ref<RepositoryLanes | null>(null)
/** The first answer has come (critterstack#74): until then the page says it is loading, never that there are no repositories. */
const loaded = ref(false)

async function refresh(): Promise<void> {
  try {
    lanes.value = (await loadLanes()) ?? lanes.value
  } catch {
    // A dead backend keeps the last lanes rather than blanking the page.
  } finally {
    loaded.value = true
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

/** A person's word that merge-on-green may read this gate instead of CI. */
async function toggleStandIn(slug: string, gate: RepositoryGate): Promise<void> {
  await setGateStandIn(slug, gate.name, !gate.standsIn, currentActor())
  await refresh()
}

/** The check a person is typing in each lane, to let it end cancelled or timed out (critterstack#44). */
const newCheck = ref<Record<string, string>>({})

/** A person's word that a check may end cancelled or timed out without blocking a merge, or taking it back. */
async function setMayCancel(slug: string, check: string, mayCancel: boolean): Promise<void> {
  if (!check.trim()) return
  if (await setCheckMayCancel(slug, check.trim(), mayCancel, currentActor())) newCheck.value = { ...newCheck.value, [slug]: '' }
  await refresh()
}

/** The check a person is typing in each lane, to let it fail (critterstack#88). */
const newFailing = ref<Record<string, string>>({})

/** A person's word that a check may fail, with any ending, without blocking a merge or turning a branch red, or taking it back. */
async function setMayFail(slug: string, check: string, mayFail: boolean): Promise<void> {
  if (!check.trim()) return
  if (await setCheckMayFail(slug, check.trim(), mayFail, currentActor())) newFailing.value = { ...newFailing.value, [slug]: '' }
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

/** The lane's work columns with something in them: in hand, free to take, waiting on a merge, later (critterstack#55). */
function columnsOf(lane: RepositoryLane): { key: string; title: string; items: LaneItem[] }[] {
  return laneColumns(lane).map((column) => column.key === 'waiting' ? { ...column, items: waitingShown(lane.slug, column.items) } : column)
}

/** How many columns a lane draws: agents and runs only when it has some (critterstack#55). A lane with none is its header alone. */
function columnCount(lane: RepositoryLane): number {
  return (lane.agents.length > 0 ? 1 : 0) + columnsOf(lane).length + (lane.runs.length > 0 ? 1 : 0)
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
    <PageLoading v-if="!loaded" />
    <el-empty
      v-else-if="lanes && lanes.lanes.length === 0"
      description="No repositories yet: none registered, none named by a plan, no agent in one, no run from one"
    />

    <section v-for="lane in lanes?.lanes ?? []" :key="lane.slug" class="bm-lane" :data-slug="lane.slug">
      <header class="bm-lane-head">
        <a :href="githubUrl(lane.slug)" target="_blank" rel="noopener" class="bm-lane-slug"><RepoIcon :repository="lane.slug" :size="16" />{{ lane.slug }}</a>
        <IndicatorTip v-if="lane.registered" tip="Registered: its packages, CI, gates and notes are recorded">
          <span class="bm-lane-registered" data-testid="lane-registered">registered</span>
        </IndicatorTip>
        <span class="bm-lane-counts">
          <span v-if="lane.working.length">{{ lane.working.length }} in progress</span>
          <span v-if="lane.ready.length">{{ lane.ready.length }} ready</span>
          <span v-if="lane.merging?.length" data-testid="lane-merging-count">{{ lane.merging.length }} merging</span>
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

      <div v-if="lane.registered" class="bm-lane-gates" data-test="lane-may-cancel">
        <IndicatorTip tip="Checks that may end cancelled or timed out without blocking a merge: with every failed check one of these, the PR's CI reads passed. A check that failed still fails.">
          <span class="bm-lane-may-cancel-label">may be cancelled:</span>
        </IndicatorTip>
        <span v-for="check in lane.mayCancelChecks ?? []" :key="check" class="bm-lane-gate" data-test="may-cancel-check">
          {{ check }}
          <button type="button" data-test="may-cancel-remove" :title="`A cancelled or timed-out ${check} blocks a merge again`" @click="setMayCancel(lane.slug, check, false)">✕</button>
        </span>
        <span v-if="!(lane.mayCancelChecks ?? []).length" class="bm-lane-may-cancel-none">none</span>
        <form class="bm-lane-may-cancel-add" @submit.prevent="setMayCancel(lane.slug, newCheck[lane.slug] ?? '', true)">
          <input v-model="newCheck[lane.slug]" data-test="may-cancel-input" placeholder="check name, * for any" aria-label="A check that may be cancelled" />
          <button type="submit" data-test="may-cancel-add" :disabled="!(newCheck[lane.slug] ?? '').trim()">+ may cancel</button>
        </form>
      </div>

      <div v-if="lane.registered" class="bm-lane-gates" data-test="lane-may-fail">
        <IndicatorTip tip="Checks that may fail, with any ending, without blocking a merge: a continue-on-error job expected to end red. With every failed check one of these (or one that may be cancelled), the PR's CI reads passed, and such a check never turns the default branch red. It still shows on the PR.">
          <span class="bm-lane-may-cancel-label">may fail:</span>
        </IndicatorTip>
        <span v-for="check in lane.mayFailChecks ?? []" :key="check" class="bm-lane-gate" data-test="may-fail-check">
          {{ check }}
          <button type="button" data-test="may-fail-remove" :title="`A failed ${check} blocks a merge again`" @click="setMayFail(lane.slug, check, false)">✕</button>
        </span>
        <span v-if="!(lane.mayFailChecks ?? []).length" class="bm-lane-may-cancel-none">none</span>
        <form class="bm-lane-may-cancel-add bm-lane-may-fail-add" @submit.prevent="setMayFail(lane.slug, newFailing[lane.slug] ?? '', true)">
          <input v-model="newFailing[lane.slug]" data-test="may-fail-input" placeholder="check name, * for any" aria-label="A check that may fail" />
          <button type="submit" data-test="may-fail-add" :disabled="!(newFailing[lane.slug] ?? '').trim()">+ may fail</button>
        </form>
      </div>

      <div v-if="columnCount(lane) > 0" class="bm-lane-grid" :style="{ '--bm-lane-cols': columnCount(lane) }">
        <div v-if="lane.agents.length > 0" class="bm-lane-col" data-column="agents">
          <h4>Agents</h4>
          <router-link
            v-for="agent in lane.agents"
            :key="agent.sessionId"
            :to="{ name: 'agent', params: { sessionId: agent.sessionId } }"
            class="bm-lane-agent"
            :data-state="agent.state"
          >
            <span class="bm-lane-agent-head">
              <IndicatorTip :tip="sessionStateTip(agent.state)"><span class="bm-state-dot" /></IndicatorTip>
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
          <div v-for="item in column.items" :key="`${item.plan}/${item.node}`" class="bm-lane-item" :style="{ '--plan-color': item.planColor }">
            <span class="bm-lane-item-head">
              <a v-if="externalLink(item)" :href="externalLink(item)!" target="_blank" rel="noopener" class="bm-lane-kind" :title="item.ref ?? ''">
                <NodeKindIcon :kind="item.kind" />
              </a>
              <NodeKindIcon v-else :kind="item.kind" class="bm-lane-kind" />
              <!-- The title first (critterstack#74), the GitHub title once observed; the id beneath, for finding the node. -->
              <router-link :to="{ name: 'plan', params: { slug: item.plan } }" class="bm-lane-item-title" data-testid="lane-item-title" :title="`${item.plan} / ${item.node}`">
                {{ item.title }}
              </router-link>
            </span>
            <span class="bm-lane-muted">
              <span class="bm-lane-plan">{{ item.plan }}</span>
              <span v-if="item.title !== item.node" class="bm-lane-node" data-testid="lane-item-id"> · {{ item.node }}</span>
              <template v-if="item.openPr"> · <a :href="item.openPr.url" target="_blank" rel="noopener" data-testid="lane-item-pr">{{ statusWords(item) }}</a></template>
              <template v-else-if="statusWords(item)"> · <IndicatorTip :tip="statusTip(item.status)"><span data-testid="lane-item-status">{{ statusWords(item) }}</span></IndicatorTip></template>
            </span>
            <span v-if="column.key !== 'working' && item.why" class="bm-lane-why" data-testid="lane-item-why">{{ item.why }}</span>
            <span v-if="item.claimedBy" class="bm-lane-claim" :data-health="item.claimHealth ?? 'unlinked'">
              <IndicatorTip :tip="claimHealthTip(item.claimHealth ?? 'unlinked')"><span class="bm-state-dot" /></IndicatorTip>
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

        <div v-if="lane.runs.length > 0" class="bm-lane-col" data-column="runs">
          <h4>Recent runs</h4>
          <!-- A suite that passed again and again is one line (critterstack#65): its newest run's verdict and link. -->
          <router-link
            v-for="{ latest: run, count } in foldRuns(lane.runs, (x) => x)"
            :key="run.runId"
            :to="{ name: 'run', params: { runId: run.runId } }"
            class="bm-lane-run"
            :data-verdict="run.verdict"
            data-testid="lane-run"
          >
            <IndicatorTip :tip="verdictTip(run.verdict)"><span class="bm-state-dot" /></IndicatorTip>
            <span class="bm-lane-run-suite">{{ run.suite }}<span v-if="count > 1" data-testid="lane-run-count"> ×{{ count }}</span></span>
            <span v-if="run.framework" class="bm-lane-run-framework" data-testid="lane-run-framework">{{ run.framework }}</span>
            <span v-if="run.tag" class="bm-lane-muted bm-lane-run-tag" data-testid="lane-run-tag" :title="`BOBCAT_RUN_TAG ${run.tag}`">{{ run.tag }}</span>
            <span class="bm-lane-muted">
              {{ count > 1 ? 'last ' : '' }}{{ verdictWords(run.verdict) }}<span v-if="run.failed"> ({{ run.failed }} failed)</span> · {{ ago(run.finishedAt ?? run.startedAt) }}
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
            <IndicatorTip :tip="sessionStateTip(agent.state)"><span class="bm-state-dot" /></IndicatorTip>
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
  border: 1px solid var(--cs-neutral-800);
  border-radius: 8px;
  background: var(--cs-surface);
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
  color: var(--cs-coat);
  text-decoration: none;
}

a.bm-lane-slug:hover {
  color: var(--bm-link);
}

.bm-lane-registered {
  font-size: 11px;
  color: var(--cs-neutral-500);
}

.bm-lane-may-cancel-label,
.bm-lane-may-cancel-none {
  color: var(--cs-neutral-500);
}

.bm-lane-may-cancel-add {
  display: inline-flex;
  gap: 4px;
}

.bm-lane-may-cancel-add input {
  font-size: 12px;
  width: 160px;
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
  grid-template-columns: repeat(var(--bm-lane-cols, 5), minmax(0, 1fr));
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
  color: var(--cs-neutral-500);
}

.bm-lane-why {
  font-size: 12px;
  color: var(--cs-neutral-400);
}

.bm-lane-run-framework {
  font-size: 11px;
  font-family: var(--bm-mono, monospace);
  color: var(--cs-neutral-300);
}

.bm-lane-run-tag {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-lane-muted {
  font-size: 11px;
  color: var(--cs-neutral-500);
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
  background: var(--cs-surface-soft);
  color: inherit;
  text-decoration: none;
  font-size: 13px;
  min-width: 0;
}

.bm-lane-item {
  border-left: 3px solid var(--plan-color, var(--cs-neutral-700));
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
  color: var(--cs-coat);
  text-decoration: none;
}

.bm-lane-item-title:hover {
  color: var(--bm-link);
}

.bm-lane-agent-doing {
  font-size: 12px;
  color: var(--cs-neutral-300);
}

.bm-lane-kind {
  display: inline-flex;
  flex: none;
  color: var(--cs-neutral-400);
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
  background: var(--cs-neutral-600);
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

[data-verdict='empty'] .bm-state-dot {
  background: var(--bm-state-retrying);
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
