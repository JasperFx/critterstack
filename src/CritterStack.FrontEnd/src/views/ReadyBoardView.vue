<script setup lang="ts">
import PageLoading from '@/components/PageLoading.vue'
import PrActionLink from '@/components/PrActionLink.vue'
import PlanNeedsPanel from '@/components/PlanNeedsPanel.vue'
import { noPlansYet, startAPlanGuide } from '@/lib/emptyPlans'
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { shownTitle, titleTooltip } from '@/lib/nodeTitle'
import { buildReadyBoard, chipWords, leverageLabel, mergingCloses, mergingTitle, mergingWords, type BoardRow } from '@/lib/readyBoard'
import { buildNeedsHuman, type NeedsHumanReason, type RosterSession } from '@/lib/needsHuman'
import { externalLink } from '@/lib/nodeLinks'
import RepoIcon from '@/components/RepoIcon.vue'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import { usePlansStore } from '@/stores/plans-store'
import NodeDetailDialog from '@/components/NodeDetailDialog.vue'
import { opensZoom } from '@/lib/nodeDetail'
import { useChatStore } from '@/stores/chat-store'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { statusTip } from '@/lib/indicatorTips'

/**
 * The cross-plan ready board — the landing page. Every ready node across every plan, coloured
 * by its home plan, sorted by leverage; beneath it, the not-done junctions the most work is
 * waiting on. Derived client-side from the pushed per-plan statuses (lib/readyBoard.ts), so it
 * is live for free: a claim, a close, a publish observed anywhere repaints it.
 */
const plans = usePlansStore()
const chat = useChatStore()

onMounted(() => {
  // Hydration on connect fetches every status; this covers a direct navigation before the
  // socket is up, and is harmless otherwise.
  void plans.fetchPlans().then(() =>
    Promise.all(plans.summaries.filter((p) => p.valid).map((p) => plans.fetchStatus(p.slug))),
  )
})

const board = computed(() => buildReadyBoard(plans.statuses))

/**
 * The "needs a human" strip. The plan half is live with the pushed statuses; the
 * roster is not pushed, so it is polled while the board is open — a prompt that has waited 15
 * seconds longer than it had to is the price of not adding a push for it.
 */
const sessions = ref<RosterSession[]>([])
const ROSTER_POLL_MS = 15_000

async function loadRoster(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) sessions.value = ((await response.json()) as { sessions?: RosterSession[] }).sessions ?? []
  } catch {
    // Keep the last roster; the plan half still shows.
  }
}

let rosterTimer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  void loadRoster()
  rosterTimer = setInterval(() => void loadRoster(), ROSTER_POLL_MS)
})
onUnmounted(() => {
  if (rosterTimer !== null) clearInterval(rosterTimer)
})

const needsHuman = computed(() => buildNeedsHuman(plans.statuses, sessions.value))

// A plan that stopped and says what it needs: on the landing page too, because nobody opens a plan that looks calm.
const stalledPlans = computed(() => Object.values(plans.statuses).filter((x) => x.needs?.stalled))

/** What each row's reason chip means (critterstack#68). */
const REASON_TIP: Record<NeedsHumanReason, string> = {
  prompt: 'An agent is stopped on a permission prompt only a person can answer',
  question: 'An agent asked a question a person answers',
  stalled: 'An agent holds a node, alive and idle: the wait-trap',
  review: 'A pull request ready for your review and merge, or findings to decide',
  person: 'A step a person does, now ready',
  partial: 'Partial work to accept or send back',
}

const REASON_LABEL: Record<NeedsHumanReason, string> = {
  prompt: 'prompt',
  question: 'question',
  stalled: 'stalled',
  review: 'review',
  person: 'yours',
  partial: 'partial',
}

/**
 * Zoom into a row: a click on it that is not one of its links opens the node's modal over the board. Its
 * neighbour links zoom in place; the deep link is the plan page's (/plans/{slug}/nodes/{id}).
 */
const zoomed = ref<{ plan: string; id: string } | null>(null)

function zoom(event: { target: unknown }, row: BoardRow): void {
  if (opensZoom(event.target)) zoomed.value = { plan: row.plan, id: row.node.id }
}

function who(row: BoardRow): string | null {
  if (!row.node.claimedBy) return null

  // A stalled or orphaned claim is the whole reason to look twice at a node that reads "taken".
  const held = row.node.note ? `${row.node.claimedBy} — ${row.node.note}` : row.node.claimedBy
  const alarm = row.node.claimHealth
  return alarm === 'stalled' || alarm === 'orphaned' ? `${held} (${alarm})` : held
}
</script>

<template>
  <div class="bm-board">
    <div class="bm-board-header">
      <h2>Ready</h2>
      <div class="bm-legend">
        <router-link
          v-for="p in board.plans"
          :key="p.slug"
          :to="{ name: 'plan', params: { slug: p.slug } }"
          class="bm-legend-chip"
          :style="{ '--plan-color': p.color }"
        >
          <span class="bm-swatch" />{{ p.title }}
          <IndicatorTip :tip="`${p.ready} ready for an agent to take; ${p.done} of ${p.total} done`">
            <span class="bm-legend-count" data-testid="chip-count">{{ chipWords(p) }}</span>
          </IndicatorTip>
        </router-link>
        <router-link :to="{ name: 'plans' }" class="bm-legend-all">all plans</router-link>
      </div>
    </div>

    <PageLoading v-if="!plans.listed" />
    <el-empty v-else-if="board.plans.length === 0" :description="noPlansYet">
      <a :href="startAPlanGuide" target="_blank" rel="noopener">Start a plan</a>
    </el-empty>

    <template v-else>
      <PlanNeedsPanel v-for="stalled in stalledPlans" :key="stalled.slug" :needs="stalled.needs!" :plan="stalled" />

      <section v-if="needsHuman.length > 0" id="needs-a-human" class="bm-section bm-needs-human" aria-label="Needs a human">
        <h3>Needs a human <span class="bm-muted">— waiting on a person, not an agent</span></h3>
        <div v-for="item in needsHuman" :key="item.key" class="bm-human-row" :data-reason="item.reason" :style="{ '--plan-color': item.color ?? 'transparent' }">
          <span class="bm-row-bar" />
          <IndicatorTip :tip="REASON_TIP[item.reason]">
            <span class="bm-human-reason">{{ REASON_LABEL[item.reason] }}</span>
          </IndicatorTip>
          <!-- a question opens a chat with its agent. -->
          <button
            v-if="item.reason === 'question' && item.plan && item.node"
            type="button"
            class="bm-human-title bm-human-chat"
            data-testid="strip-chat"
            @click="chat.open(item.plan, item.node)"
          >{{ item.title }} — answer…</button>
          <a v-else-if="item.href" :href="item.href" target="_blank" rel="noopener" class="bm-human-title bm-ext">{{ item.title }} ↗</a>
          <router-link v-else-if="item.to" :to="item.to" class="bm-human-title">{{ item.title }}</router-link>
          <span class="bm-human-why" :title="item.why">{{ item.why }}</span>
        </div>
      </section>

      <section class="bm-section">
        <h3>Ready now <span class="bm-muted">— sorted by what each step unblocks</span></h3>
        <div v-if="board.ready.length === 0" class="bm-muted">nothing — everything is blocked, running, or done</div>
        <div
          v-for="row in board.ready"
          :key="`${row.plan}/${row.node.id}`"
          class="bm-row"
          :data-node-id="`${row.plan}/${row.node.id}`"
          :style="{ '--plan-color': row.color }"
          @click="zoom($event, row)"
        >
          <span class="bm-row-bar" />
          <span class="bm-row-kind"><RepoIcon :repository="row.node.repository" :size="13" /><NodeKindIcon :kind="row.node.kind" />{{ row.node.kind }}</span>
          <router-link :to="{ name: 'plan', params: { slug: row.plan } }" class="bm-row-title" :title="titleTooltip(row.node)">
            {{ shownTitle(row.node) }}
          </router-link>
          <a
            v-if="externalLink(row.node)"
            class="bm-row-ref bm-ext"
            :href="externalLink(row.node)!"
            target="_blank"
            rel="noopener"
            :title="`open ${row.node.ref}`"
          >{{ row.node.ref }} ↗</a>
          <PrActionLink :prs="row.node.prs" :merge="row.node.merge" :gates="row.node.localGates" compact />
          <router-link
            v-if="who(row) && row.node.claimSession"
            class="bm-row-claim"
            :to="{ name: 'agent', params: { sessionId: row.node.claimSession } }"
            :title="`${who(row)} — open the agent page`"
          >⚑ {{ who(row) }}</router-link>
          <span v-else-if="who(row)" class="bm-row-claim" :title="who(row)!">⚑ {{ who(row) }}</span>
          <span v-if="leverageLabel(row.node)" class="bm-row-leverage">{{ leverageLabel(row.node) }}</span>
          <IndicatorTip v-if="row.node.status !== 'open'" :tip="statusTip(row.node.status)">
            <span class="bm-row-status">{{ row.node.status }}</span>
          </IndicatorTip>
        </div>
      </section>

      <!-- What waits on a merge (critterstack#61): one row per PR, the issues it closes, its CI and mergeability. Never ready work. -->
      <section v-if="board.merging.length > 0" class="bm-section" data-testid="merging">
        <h3>Merging <span class="bm-muted">— waiting on a pull request, not on an agent taking it</span></h3>
        <div
          v-for="row in board.merging"
          :key="`${row.plan}/${row.pr.url}`"
          class="bm-row bm-row-merging"
          data-testid="merging-row"
          :style="{ '--plan-color': row.color }"
        >
          <span class="bm-row-bar" />
          <span class="bm-row-kind"><RepoIcon :repository="row.repository" :size="13" /><NodeKindIcon kind="pr" />pr</span>
          <a class="bm-row-title bm-ext" :href="row.pr.url" target="_blank" rel="noopener" :title="row.nodes.map((x) => shownTitle(x)).join('\n')">{{ mergingTitle(row) }} ↗</a>
          <span v-if="mergingCloses(row)" class="bm-row-detail" data-testid="merging-closes">{{ mergingCloses(row) }}</span>
          <IndicatorTip tip="Where the pull request stands: a draft, a conflict or red CI is the agent side's to fix; ready for review is a person's merge">
            <span class="bm-row-status" data-testid="merging-state">{{ mergingWords(row.pr).join(' · ') }}</span>
          </IndicatorTip>
        </div>
      </section>

      <section v-if="board.blocking.length > 0" class="bm-section">
        <h3>Blocked on <span class="bm-muted">— the junctions the most work is waiting for</span></h3>
        <div
          v-for="row in board.blocking"
          :key="`${row.plan}/${row.node.id}`"
          class="bm-row bm-row-blocking"
          :data-node-id="`${row.plan}/${row.node.id}`"
          :style="{ '--plan-color': row.color }"
          @click="zoom($event, row)"
        >
          <span class="bm-row-bar" />
          <span class="bm-row-kind"><NodeKindIcon :kind="row.node.kind" />{{ row.node.kind }}</span>
          <router-link :to="{ name: 'plan', params: { slug: row.plan } }" class="bm-row-title" :title="titleTooltip(row.node)">
            {{ shownTitle(row.node) }}
          </router-link>
          <a
            v-if="externalLink(row.node)"
            class="bm-row-ref bm-ext"
            :href="externalLink(row.node)!"
            target="_blank"
            rel="noopener"
            :title="`open ${row.node.ref}`"
          >{{ row.node.ref }} ↗</a>
          <PrActionLink :prs="row.node.prs" :merge="row.node.merge" :gates="row.node.localGates" compact />
          <IndicatorTip :tip="statusTip(row.node.status)">
            <span class="bm-row-status">{{ row.node.status }}</span>
          </IndicatorTip>
          <span class="bm-row-leverage">{{ leverageLabel(row.node) }}</span>
          <span v-if="row.node.detail" class="bm-row-detail" :title="row.node.detail">{{ row.node.detail }}</span>
        </div>
      </section>
    </template>

    <NodeDetailDialog
      v-if="zoomed"
      :slug="zoomed.plan"
      :node-id="zoomed.id"
      :open="true"
      @close="zoomed = null"
      @zoom="(plan: string, id: string) => (zoomed = { plan, id })"
    />
  </div>
</template>

<style scoped>
.bm-board-header {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 16px;
  flex-wrap: wrap;
}

.bm-legend {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
  align-items: center;
  /* The legend takes the header's remaining width, so "all plans" stays on the chips' line (critterstack#62). */
  flex: 1 1 0;
  justify-content: flex-end;
  min-width: 0;
}

.bm-legend-all {
  white-space: nowrap;
}

.bm-legend-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 2px 10px 2px 6px;
  border: 1px solid var(--plan-color);
  border-radius: 999px;
  font-size: 12px;
  color: inherit;
  text-decoration: none;
}

.bm-swatch {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--plan-color);
}

.bm-legend-count,
.bm-legend-all,
.bm-muted {
  color: var(--cs-neutral-500);
  font-size: 12px;
  font-weight: 400;
}

.bm-section {
  margin-top: 20px;
}

.bm-section h3 {
  margin: 0 0 8px;
  font-size: 14px;
}

.bm-row {
  /* A click on the row zooms into the node. */
  cursor: zoom-in;
  display: grid;
  grid-template-columns: 4px 96px minmax(200px, 2fr) auto;
  grid-auto-flow: column;
  align-items: center;
  gap: 10px;
  padding: 6px 10px 6px 0;
  border-bottom: 1px solid var(--bm-divider);
  font-size: 13px;
}

.bm-row-bar {
  width: 4px;
  align-self: stretch;
  border-radius: 2px;
  background: var(--plan-color);
}

.bm-row-kind {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 11px;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--cs-neutral-500);
  text-decoration: none;
}

a.bm-row-kind:hover {
  color: var(--bm-link);
}

.bm-row-title {
  color: inherit;
  text-decoration: none;
  font-weight: 600;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

a.bm-row-claim {
  text-decoration: none;
}

a.bm-row-claim:hover {
  text-decoration: underline;
}

.bm-row-claim,
.bm-row-leverage,
.bm-row-status,
.bm-row-detail {
  font-size: 12px;
  color: var(--cs-neutral-400);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  max-width: 360px;
}

.bm-row-leverage {
  color: var(--cs-neutral-200);
  font-weight: 600;
}

/* The external link is a visible chip in the link colour, not the kind label — the
   kind label was the link before, and nobody found it. */
.bm-row-ref {
  font-size: 12px;
  font-family: var(--el-font-family-monospace, ui-monospace, monospace);
  white-space: nowrap;
}

.bm-ext {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-ext:hover {
  text-decoration: underline;
}

.bm-needs-human {
  padding: 8px 12px;
  border: 1px solid var(--bm-state-retrying);
  border-radius: 8px;
}

.bm-human-row {
  display: grid;
  grid-template-columns: 4px 72px minmax(200px, 3fr) minmax(160px, 2fr);
  align-items: center;
  gap: 10px;
  padding: 5px 0;
  font-size: 13px;
}

.bm-human-reason {
  font-size: 11px;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--bm-state-retrying);
  font-weight: 600;
}

.bm-human-title {
  font-weight: 600;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.bm-human-chat {
  border: none;
  background: none;
  padding: 0;
  text-align: left;
  font: inherit;
  font-weight: 600;
  color: inherit;
  cursor: pointer;
}

a.bm-human-title:not(.bm-ext) {
  color: inherit;
  text-decoration: none;
}

.bm-human-why {
  font-size: 12px;
  color: var(--cs-neutral-400);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.bm-row-blocking .bm-row-title {
  color: var(--cs-neutral-400);
}
</style>
