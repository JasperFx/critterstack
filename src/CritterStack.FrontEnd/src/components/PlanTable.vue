<script setup lang="ts">
import RepoIcon from '@/components/RepoIcon.vue'
import { computed } from 'vue'
import { shownTitle } from '@/lib/nodeTitle'
import type { NodeStatus } from '@/stores/plans-store'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import PrLines from '@/components/PrLines.vue'
import { landingText, landingTitle, shownDetail, shownStatus, showsReady } from '@/lib/cardMotion'
import { describeTally, stepTally } from '@/lib/gateSteps'
import { activityWords, attentionHeading, ciCell, lastActivityAt, NEED_LABELS, TABLE_GROUPS, type TableGroup } from '@/lib/planTable'
import { historyWhen } from '@/lib/cardProgress'
import { stanceIcons, withBlockers } from '@/lib/stances'
import { mergeAfterLine } from '@/lib/mergeOrder'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { claimHealthTip, needTip, readyTip, stanceTip, statusTip } from '@/lib/indicatorTips'

/**
 * The plan as rows: the same facts and cues as the cards (status colour, the needs, claim health, the PR line,
 * a gate's steps, the ⚑ for a question), with what needs a person first. A toggle beside the board, not a replacement.
 */
const props = defineProps<{
  slug: string
  groups: { group: TableGroup; ids: string[] }[]
  nodeById: Map<string, NodeStatus>
  cursor: string | null
  /** The lens that mutes the rest, for the empty table's words. */
  lensLabel: string | null
  /** How many finished cards Done-off left out, for the empty table's words. */
  foldedDone?: number
}>()

const emit = defineEmits<{
  zoom: [id: string]
  focus: [id: string]
}>()

const inView = computed(() => props.groups.flatMap((g) => g.ids))

function node(id: string): NodeStatus {
  return props.nodeById.get(id)!
}

function borrowed(id: string): boolean {
  return node(id).plan !== props.slug
}

/** The moment the last-activity column counts back from: the render's own. */
const now = computed(() => {
  void props.groups
  return Date.now()
})

function activity(n: NodeStatus): { words: string; title: string | undefined } {
  const at = lastActivityAt(n)
  return { words: activityWords(at, now.value), title: at ? historyWhen(at) : undefined }
}

function stanceTitle(n: NodeStatus): string | undefined {
  return n.stanceWhy ?? undefined
}

function claimAlarm(n: NodeStatus): string | null {
  return n.claimHealth === 'stalled' || n.claimHealth === 'orphaned' ? n.claimHealth : null
}

function rowClick(event: MouseEvent, id: string): void {
  const target = event.target as HTMLElement | null
  if (target?.closest('a, button, input, label')) return
  emit('focus', id)
  emit('zoom', id)
}

</script>

<template>
  <div class="bm-plan-table" data-test="plan-table">
    <!-- Its own sideways scroller: a wide table must never slide the page. -->
    <div class="bm-table-scroll">
    <table>
      <thead>
        <tr>
          <th class="bm-col-stance" title="Its class: ✋ needs you, ⨯ broken, ⏸ held, ⟳ moving, ⧗ waiting" />
          <th>Status</th>
          <th>Node</th>
          <th>Kind</th>
          <th>Repository</th>
          <th title="What a person owes on it">Needs</th>
          <th title="Each PR with its CI, or the card's own CI">PR and CI</th>
          <th title="When the card last moved: an observation, a claim, a report, a person's word">Last activity</th>
          <th>Agent</th>
          <th title="A gate's declared steps">Steps</th>
        </tr>
      </thead>
      <template v-for="g in groups" :key="g.group">
        <tbody v-if="g.ids.length > 0" :data-group="g.group">
          <tr class="bm-table-group">
            <th colspan="10" :title="TABLE_GROUPS.find((x) => x.key === g.group)!.title">
              <template v-if="g.group === 'attention' && attentionHeading(g.ids, nodeById)">
                <span data-test="attention-heading">{{ attentionHeading(g.ids, nodeById) }}</span>
              </template>
              <template v-else>{{ TABLE_GROUPS.find((x) => x.key === g.group)!.label }} <span class="bm-table-count">{{ g.ids.length }}</span></template>
            </th>
          </tr>
          <tr
            v-for="id in g.ids"
            :key="id"
            class="bm-table-row"
            :data-node-id="id"
            :data-status="shownStatus(node(id))"
            :data-stance="node(id).stance ?? undefined"
            :data-cursor="cursor === id || undefined"
            :data-borrowed="borrowed(id) || undefined"
            :style="{ '--plan-color': node(id).color }"
            @click="rowClick($event, id)"
          >
            <td class="bm-col-stance">
              <IndicatorTip v-if="node(id).stance && node(id).stance !== 'waiting'" :tip="stanceTip(node(id).stance!, stanceTitle(node(id)))">
                <span class="bm-table-stance">{{ stanceIcons[node(id).stance!] }}</span>
              </IndicatorTip>
            </td>
            <td class="bm-col-status">
              <IndicatorTip :tip="statusTip(shownStatus(node(id)), node(id).stanceWhy ?? shownDetail(node(id)))">
                <span class="bm-table-status">{{ shownStatus(node(id)) }}</span>
              </IndicatorTip>
              <IndicatorTip v-if="landingText(node(id))" :tip="landingTitle(node(id)) ?? ''">
                <span class="bm-table-landing" data-test="row-landing">· {{ landingText(node(id)) }}</span>
              </IndicatorTip>
              <IndicatorTip v-if="showsReady(node(id))" :tip="readyTip(node(id).launch?.detail)">
                <span class="bm-table-ready">ready</span>
              </IndicatorTip>
            </td>
            <td class="bm-col-node">
              <div class="bm-table-id">
                <NodeKindIcon :kind="node(id).kind" />
                <span v-if="borrowed(id)" class="bm-table-owner">{{ node(id).plan }} /</span>
                {{ node(id).id }}
              </div>
              <div class="bm-table-title" :title="withBlockers(node(id), shownDetail(node(id)))">{{ shownTitle(node(id)) }}</div>
              <div v-if="node(id).stance === 'waiting' && node(id).blockedBy?.length" class="bm-table-detail">{{ withBlockers(node(id), '') }}</div>
            </td>
            <td class="bm-col-kind" data-test="row-kind"><NodeKindIcon :kind="node(id).kind" /> {{ node(id).kind }}</td>
            <td class="bm-col-repo"><RepoIcon :repository="node(id).repository" :size="12" />{{ node(id).repository ?? '—' }}</td>
            <td class="bm-col-needs">
              <IndicatorTip v-for="need in node(id).needs ?? []" :key="need" :tip="needTip(need)">
                <span class="bm-table-need" :class="`is-${need}`">{{ NEED_LABELS[need] ?? need }}</span>
              </IndicatorTip>
              <!-- A merge that should follow an upstream PR still open, in the server's words. -->
              <div v-if="mergeAfterLine(node(id))" class="bm-table-after" data-test="row-merge-after">{{ mergeAfterLine(node(id)) }}</div>
            </td>
            <td class="bm-col-pr" data-test="row-pr">
              <PrLines v-if="node(id).prs?.length" :prs="node(id).prs!" :merge="node(id).merge" :gates="node(id).localGates" :ci-off="node(id).ciOff" brief />
              <span v-else-if="ciCell(node(id))" class="bm-table-ci" :class="`is-${ciCell(node(id))!.tone}`" data-test="row-ci" :title="ciCell(node(id))!.title">{{ ciCell(node(id))!.text }}</span>
            </td>
            <td class="bm-col-activity" data-test="row-activity" :title="activity(node(id)).title">{{ activity(node(id)).words }}</td>
            <td class="bm-col-agent">
              <template v-if="node(id).claimedBy">
                <router-link
                  v-if="node(id).claimSession"
                  :to="{ name: 'agent', params: { sessionId: node(id).claimSession } }"
                  :title="`open the agent page for ${node(id).claimedBy}`"
                >⚑ {{ node(id).claimedBy }}</router-link>
                <span v-else>⚑ {{ node(id).claimedBy }}</span>
                <IndicatorTip v-if="claimAlarm(node(id))" :tip="claimHealthTip(claimAlarm(node(id))!, node(id).claimHealthReason)">
                  <span class="bm-table-health" :class="`is-${claimAlarm(node(id))}`">{{ claimAlarm(node(id)) }}</span>
                </IndicatorTip>
              </template>
              <span v-if="node(id).question" class="bm-table-question" :title="node(id).question!.text">? {{ node(id).questionRoute === 'lead' ? 'with lead' : 'asks' }}</span>
            </td>
            <td class="bm-col-steps">{{ node(id).kind === 'test-run-gate' && stepTally(node(id).steps) ? describeTally(stepTally(node(id).steps)!) : '' }}</td>
          </tr>
        </tbody>
      </template>
    </table>
    </div>
    <p v-if="inView.length === 0" class="bm-table-empty">{{ lensLabel ? `No card is in the ${lensLabel} lens.` : foldedDone ? 'Every card is done and folded away.' : 'This plan has no cards.' }}</p>
    <p v-else-if="foldedDone" class="bm-table-folded" data-test="table-folded">{{ foldedDone }} done card{{ foldedDone === 1 ? '' : 's' }} folded away: Done is off.</p>
  </div>
</template>

<style scoped>
.bm-plan-table {
  font-size: 12px;
}




.bm-table-scroll {
  overflow-x: auto;
}

table {
  width: 100%;
  border-collapse: collapse;
}

th {
  text-align: left;
  font-weight: 600;
  color: var(--cs-neutral-400);
  padding: 4px 6px;
  white-space: nowrap;
}

td {
  padding: 4px 6px;
  vertical-align: top;
  border-top: 1px solid var(--bm-divider);
}

.bm-table-group th {
  padding-top: 14px;
  font-size: 12px;
  color: var(--cs-coat, inherit);
}

.bm-table-count {
  font-weight: 400;
  color: var(--cs-neutral-500);
}

.bm-table-row {
  cursor: pointer;
  box-shadow: inset 3px 0 0 var(--plan-color, transparent);
}

.bm-table-row:hover {
  background: rgba(127, 127, 127, 0.08);
}

.bm-table-row[data-cursor] {
  background: rgba(127, 127, 127, 0.14);
  outline: 2px solid var(--cs-accent);
  outline-offset: -2px;
}


.bm-table-row[data-borrowed] {
  opacity: 0.75;
}

.bm-col-stance {
  width: 18px;
}

.bm-table-id {
  display: flex;
  align-items: center;
  gap: 4px;
  font-family: var(--cs-font-mono, ui-monospace, monospace);
  font-weight: 600;
  white-space: nowrap;
}

.bm-table-owner {
  color: var(--cs-neutral-500);
  font-weight: 400;
}

.bm-table-title {
  max-width: 340px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: var(--cs-neutral-300, inherit);
}

.bm-table-detail {
  font-size: 11px;
  color: var(--cs-neutral-500);
}

.bm-col-kind,
.bm-col-activity,
.bm-col-status {
  white-space: nowrap;
}

.bm-col-kind,
.bm-col-activity {
  color: var(--cs-neutral-400);
}

.bm-table-ci.is-passed { color: var(--bm-state-passed); }
.bm-table-ci.is-failed { color: var(--bm-state-failed); }
.bm-table-ci.is-running { color: var(--bm-state-running); }

.bm-table-folded {
  color: var(--cs-neutral-500);
}

.bm-col-repo {
  white-space: nowrap;
  color: var(--cs-neutral-400);
}

.bm-table-status {
  display: inline-block;
  padding: 0 6px;
  border-radius: 999px;
  border: 1px solid var(--cs-neutral-700);
  white-space: nowrap;
}

.bm-table-row[data-status='done'] .bm-table-status { border-color: var(--bm-state-passed); color: var(--bm-state-passed); }
.bm-table-row[data-status='failed'] .bm-table-status,
.bm-table-row[data-status='failing'] .bm-table-status,
.bm-table-row[data-status='missing'] .bm-table-status,
.bm-table-row[data-status='mismatch'] .bm-table-status { border-color: var(--bm-state-failed); color: var(--bm-state-failed); }
.bm-table-row[data-status='running'] .bm-table-status,
.bm-table-row[data-status='claimed'] .bm-table-status { border-color: var(--bm-state-running); color: var(--bm-state-running); }
.bm-table-row[data-status='partial'] .bm-table-status { border-color: var(--bm-state-retrying); color: var(--bm-state-retrying); }

.bm-table-ready {
  margin-left: 4px;
  color: var(--bm-state-passed);
}

.bm-table-after {
  color: var(--el-color-warning);
  font-size: 11px;
}

.bm-table-landing {
  margin-left: 4px;
  color: var(--bm-state-retrying);
}

.bm-table-need {
  display: inline-block;
  margin: 0 3px 2px 0;
  padding: 0 5px;
  border-radius: 4px;
  background: var(--bm-state-retrying-bg, rgba(234, 179, 8, 0.15));
  color: var(--bm-state-retrying);
  white-space: nowrap;
}

.bm-col-agent {
  white-space: nowrap;
}

.bm-table-health {
  margin-left: 4px;
  color: var(--bm-state-failed);
}

.bm-table-question {
  margin-left: 4px;
  color: var(--bm-state-retrying);
}

.bm-col-pr {
  min-width: 180px;
  max-width: 280px;
}



.bm-table-empty {
  color: var(--cs-neutral-500);
}

kbd {
  padding: 0 4px;
  border: 1px solid var(--cs-neutral-700);
  border-radius: 3px;
  font-size: 11px;
}
</style>
