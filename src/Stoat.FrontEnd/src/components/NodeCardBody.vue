<script setup lang="ts">
import { progressLine, segments, type Progress } from '@/lib/progress'
import { computed } from 'vue'
import { shownTitle, titleIsObserved, titleTooltip } from '@/lib/nodeTitle'
import type { NodeStatus } from '@/stores/plans-store'
import RepoIcon from '@/components/RepoIcon.vue'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import PrLines from '@/components/PrLines.vue'
import { externalLink } from '@/lib/nodeLinks'
import { noteTitle } from '@/lib/planNotes'
import { assertedLabel, assertedTitle } from '@/lib/asserted'
import { questionTitle } from '@/lib/planQuestions'
import { NO_WARNINGS, sliceBadge, type ModelWarnings } from '@/lib/modelWarnings'
import { describeProgress, type GateProgress } from '@/lib/gateProgress'
import { describeTally, failureChip, failureTitle, gateLiveText, isGateLive, stepStateWord, tallyWords } from '@/lib/gateSteps'
import { isWorked, landingText, landingTitle, shownDetail, showsReady, shownStatus } from '@/lib/cardMotion'
import { PersonIcon } from '@/lib/cardIcons'
import { stanceIcons } from '@/lib/stances'
import { claimAlarm, detailText, detailTitle, detailWarns, gateRow, gateTally, historyWhen, progressWidth } from '@/lib/cardProgress'
import { mergeAfterLine } from '@/lib/mergeOrder'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { claimHealthTip, readyTip, stanceTip, statusTip } from '@/lib/indicatorTips'

/**
 * A card's progress parts (#246's "one card, two pages"): the head line, the title, the claim line, the detail
 * line, the gate row and the PR lines, drawn from the server's `NodeStatus` and nothing else, so the plan board and the
 * Agents page can never disagree about a node. Several roots, no wrapper: the page's card element (its position, the
 * `data-*` the lens and the flash read, its click) stays the page's, and these are its children.
 *
 * Slots: `head` ends the head line (the plan board's ☁ ⛰ 🔒 marks), `controls` ends the card (the plan board's control
 * row; the Agents page's worker strip). The body adds no line of its own: the plan board's `cardHeight` counts these.
 */
const props = withDefaults(defineProps<{
  node: NodeStatus
  /** Owned by another plan and drawn on this one: the head names its plan. */
  borrowed?: boolean
  /** A running gate's live count (`cardProgress.liveProgress` over the run store), or null. */
  progress?: GateProgress | null
  /** Why a ready node is held back by the machine (`launchHold`); null shows plain `ready`. */
  hold?: { kind: string; label: string; title: string } | null
  /** The Event Model tools' warnings, for a slice card's badge. */
  warnings?: ModelWarnings
  /** The running progress tied to this node (critterstack#51, `progressByNode`), or null: one line, which `cardHeight` counts. */
  work?: Progress | null
}>(), { borrowed: false, progress: null, hold: null, warnings: () => NO_WARNINGS, work: null })

const emit = defineEmits<{ answer: [node: NodeStatus] }>()

const answerTitle = computed(() => {
  const question = props.node.question
  return question ? questionTitle(question, props.node.questionRoute) : undefined
})
</script>

<template>
  <div class="bm-node-head">
    <RepoIcon v-if="node.repository" :repository="node.repository" :size="13" :title="node.repository" />
    <span v-if="borrowed" class="bm-node-owner" :title="`owned by plan ${node.plan}`">
      {{ node.plan }} /
    </span>
    <a
      v-if="externalLink(node)"
      class="bm-node-kind"
      :href="externalLink(node)!"
      target="_blank"
      rel="noopener"
      :title="`open ${node.ref}`"
    >
      <NodeKindIcon :kind="node.kind" /><span class="bm-node-kind-text">{{ node.kind }}</span>
    </a>
    <span v-else class="bm-node-kind">
      <NodeKindIcon :kind="node.kind" /><span class="bm-node-kind-text">{{ node.kind }}</span>
    </span>
    <span
      v-if="node.forPerson"
      class="bm-node-person"
      data-testid="person-step"
      title="A step a person does: no agent is offered it"
    >{{ PersonIcon }}</span>
    <!-- What keeps it from moving, in one glyph: a person, something broken, a control. -->
    <IndicatorTip v-if="['you', 'broken', 'held'].includes(node.stance ?? '')" :tip="stanceTip(node.stance!, node.stanceWhy)">
      <span
        class="bm-node-stance"
        :class="`is-${node.stance}`"
        data-test="node-stance"
      >{{ stanceIcons[node.stance!] }}</span>
    </IndicatorTip>
    <!-- A gate with a step running: the in-progress widget stands where the state pill
         would, and says how far through its steps it is. The pill is back once nothing runs. -->
    <span
      v-if="isGateLive(node)"
      class="bm-node-gate-live"
      data-testid="gate-live"
      :title="`${tallyWords(gateTally(node)!)} — ${shownDetail(node)}`"
    ><span class="bm-spinner" />{{ gateLiveText(gateTally(node)!) }}</span>
    <template v-else>
      <IndicatorTip :tip="statusTip(shownStatus(node))">
        <span class="bm-node-status">{{ shownStatus(node) }}</span>
      </IndicatorTip>
      <!-- done, and its PR still open, so what depends on it waits: "done · landing #790". -->
      <IndicatorTip v-if="landingText(node)" :tip="landingTitle(node) ?? ''">
        <span class="bm-node-landing" data-testid="node-landing">· {{ landingText(node) }}</span>
      </IndicatorTip>
      <span
        v-if="isWorked(node)"
        class="bm-spinner"
        :title="node.status === 'running' ? 'running now' : 'an agent is actively on this'"
      />
      <span
        v-if="gateTally(node)"
        class="bm-node-gate-tally"
        data-testid="gate-tally"
        :title="tallyWords(gateTally(node)!)"
      >{{ describeTally(gateTally(node)!) }}</span>
    </template>
    <IndicatorTip v-if="hold" :tip="hold!.title">
      <span
        class="bm-node-ready"
        :class="`is-held-${hold!.kind}`"
        data-testid="launch-hold"
      >{{ hold!.label }}</span>
    </IndicatorTip>
    <IndicatorTip v-else-if="showsReady(node)" :tip="readyTip(node.launch?.detail)">
      <span class="bm-node-ready">ready</span>
    </IndicatorTip>
    <router-link
      v-if="sliceBadge(warnings, node.slice)"
      class="bm-node-model-warnings"
      data-testid="slice-warnings-badge"
      :to="{ name: 'event-model', query: { slice: node.slice } }"
      :title="sliceBadge(warnings, node.slice)!.title"
    >⚠ {{ sliceBadge(warnings, node.slice)!.count }}</router-link>
    <span
      v-if="node.personNote"
      class="bm-node-person-note"
      :title="noteTitle(node.personNote!, historyWhen)"
    >✍</span>
    <!-- A supervisor's word the monitor has not confirmed (critterstack#8): it counts while pending, and a sweep's contradiction is said. -->
    <span
      v-for="assertion in node.asserted ?? []"
      :key="`${assertion.kind}/${assertion.subject}`"
      class="bm-node-asserted"
      :class="`is-${assertion.state}`"
      data-testid="asserted"
      :title="assertedTitle(assertion, historyWhen)"
    >{{ assertedLabel(assertion) }}</span>
    <!-- The page's own controls on this line (the plan board: ☁ ⛰ 🔒). -->
    <slot name="head" />
  </div>
  <div class="bm-node-title" :title="titleTooltip(node)">
    {{ shownTitle(node) }}
  </div>
  <!-- The issue's observed title stands in for a title the plan left out: the id stays on the card (critterstack#34). -->
  <div v-if="titleIsObserved(node)" class="bm-node-title-id" data-testid="node-id">{{ node.id }}</div>
  <div v-if="node.claimedBy" class="bm-node-claim">
    <!-- A claim whose session is known goes straight to that agent's page; one with no
         correlated session (unlinked) has nowhere to go and stays text. -->
    <component
      :is="node.claimSession ? 'router-link' : 'span'"
      class="bm-node-agent"
      :to="node.claimSession ? { name: 'agent', params: { sessionId: node.claimSession } } : undefined"
      :title="node.claimSession ? `open the agent page for ${node.claimedBy}` : undefined"
    >⚑ {{ node.claimedBy }}</component>
    <!-- A cloud agent: nothing here can see it, so the card says where it is and links its session. -->
    <component
      :is="node.claimLink ? 'a' : 'span'"
      v-if="node.claimWhere === 'cloud'"
      class="bm-node-cloud-claim"
      data-testid="cloud-claim"
      :href="node.claimLink ?? undefined"
      target="_blank"
      rel="noopener"
      :title="node.claimLink
        ? `running in the cloud — open its session (${node.claimLink})`
        : 'running in the cloud — its lease, renewed through report, is its only sign of life'"
    >☁ cloud</component>
    <button
      v-if="node.question"
      type="button"
      class="bm-node-question"
      :class="{ 'is-lead': node.questionRoute === 'lead' }"
      :title="answerTitle"
      @click="emit('answer', node)"
    >{{ node.questionRoute === 'lead' ? '? with lead' : '? answer' }}</button>
    <IndicatorTip v-if="claimAlarm(node)" :tip="claimHealthTip(claimAlarm(node)!, node.claimHealthReason)">
      <span class="bm-claim-health" :class="`is-${claimAlarm(node)}`">{{ claimAlarm(node) }}</span>
    </IndicatorTip>
  </div>
  <!-- A merge that should follow an upstream PR still open leads the line in amber, like a diamond: no new row. -->
  <div
    class="bm-node-detail"
    :class="{ 'is-short': gateRow(node, progress), 'is-proof-warn': detailWarns(node) }"
    :title="detailTitle(node)"
  >
    {{ detailText(node) }}
  </div>
  <!-- A gate's declared steps and its live count: one row, because the card's
       height is arithmetic the edge layer depends on (cardHeight). -->
  <div v-if="gateRow(node, progress)" class="bm-node-gate">
    <template v-if="progress">
      <span class="bm-node-progress-bar">
        <span :style="{ width: progressWidth(progress!) }" />
      </span>
      <span
        class="bm-node-progress"
        :class="{ 'is-stalled': progress!.stalled > 0 }"
      >{{ describeProgress(progress!) }}</span>
    </template>
    <IndicatorTip
      v-for="step in node.steps ?? []"
      :key="step.id"
      :tip="`${step.title ?? step.id}: ${stepStateWord(step)}${step.evidence === 'run' ? ' (Bobcat run)' : step.evidence === 'exec' ? ' (gate exec)' : ''}${failureTitle(step) ? `\n${failureTitle(step)}` : ''}${step.reason ? `\n${step.reason}` : step.exitCode !== null && step.exitCode !== 0 ? ` (exit ${step.exitCode})` : ''}${step.run ? `\n${step.run}` : ''}`"
    >
      <span
        class="bm-node-step"
        :class="[`is-${step.state}`, step.failure ? `is-failure-${step.failure}` : '']"
        :data-failure="step.failure ?? undefined"
      >{{ failureChip(step) ? `${step.id} ${failureChip(step)}` : step.id }}</span>
    </IndicatorTip>
    <!-- A gate with no steps says the same on the gate. -->
    <IndicatorTip v-if="!node.steps?.length && failureChip(node)" :tip="failureTitle(node) ?? failureChip(node)!">
      <span
        class="bm-node-step is-failed"
        :class="`is-failure-${node.failure}`"
        :data-failure="node.failure"
      >{{ failureChip(node) }}</span>
    </IndicatorTip>
  </div>
  <!-- What its worker reports doing (critterstack#51): one row, its steps' bar and the running step. Described, never decided. -->
  <div
    v-if="work"
    class="bm-node-work"
    :class="{ 'is-stalled': work.stalled }"
    data-testid="node-progress"
    :title="`${work.name}${work.by ? ` (${work.by})` : ''}${work.stalled ? ': nothing reported for 30 minutes' : ''}${work.message ? ` · ${work.message}` : ''}`"
  >
    <span class="bm-node-work-bar">
      <span v-for="segment in segments(work.counts)" :key="segment.state" :data-segment="segment.state" :style="{ flexGrow: segment.share }" />
    </span>
    <span class="bm-node-work-line">{{ progressLine(work) }}</span>
  </div>
  <PrLines v-if="node.prs?.length" :prs="node.prs!" :merge="node.merge" :gates="node.localGates" :ci-off="node.ciOff" :after="mergeAfterLine(node)" />
  <slot name="controls" />
</template>

<style scoped>
/* Ready, and held back for a shared resource. */
.bm-node-ready.is-waiting-on {
  color: var(--bm-state-retrying);
  border-color: var(--bm-state-retrying);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 110px;
}

/* Ready, and held back: the machine is reserved, or a resource the machine shares is full. */
.bm-node-ready.is-held-paused,
.bm-node-ready.is-held-slot {
  color: var(--bm-state-retrying);
  border-color: var(--bm-state-retrying);
  white-space: nowrap;
}

.bm-node-ready.is-held-paused::before {
  content: '⏸ ';
}

/* The agent on this card is parked on a person's answer. */
.bm-node-question {
  flex: none;
  padding: 0 6px;
  border: 1px solid var(--bm-state-retrying);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 16px;
  color: var(--bm-state-retrying);
  cursor: pointer;
}

/* A question the plan's lead agent has; a person can still answer it, so it stays a button, quieter. */
.bm-node-question.is-lead {
  border-style: dashed;
  border-color: var(--stoat-neutral-500);
  color: var(--stoat-neutral-500);
}

/* What the Event Model tools could not decide about this slice. */
.bm-node-model-warnings {
  flex: none;
  font-size: 12px;
  color: var(--bm-state-retrying);
  text-decoration: none;
}

/* A person's note on a node — their word, so drawn apart from the evidence. */
.bm-node-asserted {
  flex: none;
  font-size: 11px;
  padding: 0 4px;
  border-radius: 3px;
  color: var(--bm-state-retrying);
  background: var(--bm-state-retrying-bg);
  cursor: help;
  white-space: nowrap;
}

.bm-node-asserted.is-contradicted {
  color: var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
}

.bm-node-person-note {
  flex: none;
  font-size: 12px;
  color: var(--bm-state-retrying);
  cursor: help;
}

.bm-node-person {
  font-size: 11px;
  line-height: 1;
}

.bm-node-cloud-claim {
  margin-left: 6px;
  font-size: 11px;
  color: var(--el-color-primary);
  text-decoration: none;
}

/* A row never shrinks below its line: content taller than the arithmetic height (cardHeight) is cut
   at the card's bottom edge, where it shows, instead of squeezing every row's text to ~10px. */
.bm-node > * {
  flex-shrink: 0;
}

.bm-node-owner {
  font-size: 11px;
  color: var(--plan-color);
  font-weight: 600;
}

.bm-node-head {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 11px;
  /* One line: on a failed, ready gate the kind label wrapped to "TEST-RUN-" / "GATE" and doubled the
     header. The kind label is what gives way, behind an ellipsis; its icon still says the kind. */
  white-space: nowrap;
  min-width: 0;
}

.bm-node-head > * {
  flex: none;
}

.bm-node-head > .bm-node-kind,
.bm-node-head > .bm-node-owner {
  flex: 0 1 auto;
  min-width: 0;
}

.bm-node-kind-text,
.bm-node-owner {
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-node-kind {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  color: var(--stoat-neutral-500);
  text-transform: uppercase;
  letter-spacing: 0.04em;
  text-decoration: none;
}

a.bm-node-kind:hover {
  color: var(--bm-link);
}

.bm-node-status {
  font-weight: 600;
}

/* A done card whose PR is still open; amber like a wait, since what depends on it waits. */
.bm-node-landing {
  font-weight: 600;
  color: var(--bm-state-retrying);
}

/* A gate's in-progress widget, in the pill's place: the turning ring and "3 of 12 steps, 1 failed". */
.bm-node-gate-live {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  min-width: 0;
  font-weight: 600;
  color: var(--bm-state-running);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

/* The compact step tally beside the pill once nothing runs: "4✓ 1✗ 7○". */
.bm-node-gate-tally {
  font-size: 11px;
  color: var(--stoat-neutral-400);
  white-space: nowrap;
  letter-spacing: 0.02em;
}

.bm-node-ready {
  margin-left: auto;
  color: var(--bm-link);
  font-weight: 600;
}

/* Two lines, then an ellipsis: one line cut "Install .NET 11 RC2 SDK; global.j…" before it said what the card was. */
.bm-node-title {
  font-weight: 600;
  font-size: 13px;
  line-height: 17px;
  display: -webkit-box;
  -webkit-line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
  overflow-wrap: anywhere;
}

/* The id under a title GitHub supplied: one muted line, so the card still names the node a link or a plan refers to. */
.bm-node-title-id {
  font-size: 11px;
  line-height: 14px;
  color: var(--stoat-neutral-500);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-node-claim {
  font-size: 11px;
  font-weight: 600;
  color: var(--bm-link);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-node-agent {
  color: inherit;
  text-decoration: none;
}

a.bm-node-agent:hover {
  text-decoration: underline;
}

.bm-claim-health {
  margin-left: 4px;
  padding: 0 4px;
  border-radius: 3px;
  font-size: 10px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.02em;
}

/* The existing state grammar, not a second one: a stalled claim reads like a retry and an
   orphaned one like a failure. */
.bm-claim-health.is-stalled {
  color: var(--bm-state-retrying);
  background: var(--bm-state-retrying-bg);
}

.bm-claim-health.is-orphaned {
  color: var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
}

.bm-node-detail {
  font-size: 12px;
  color: var(--bm-menu-text);
  display: -webkit-box;
  -webkit-line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
}

.bm-node-detail.is-short {
  -webkit-line-clamp: 1;
}

/* A done gate whose proof is dirty: not a bare ✓. */
.bm-node-detail.is-proof-warn {
  color: var(--bm-state-retrying);
}

.bm-node-gate {
  display: flex;
  align-items: center;
  gap: 4px;
  min-width: 0;
  overflow: hidden;
  font-size: 11px;
}

.bm-node-progress-bar {
  flex: 0 0 48px;
  height: 4px;
  border-radius: 2px;
  background: var(--stoat-neutral-800);
  overflow: hidden;
}

.bm-node-progress-bar > span {
  display: block;
  height: 100%;
  background: var(--bm-state-running);
}

.bm-node-progress {
  color: var(--stoat-neutral-300);
  white-space: nowrap;
}

.bm-node-progress.is-stalled {
  color: var(--bm-state-retrying);
}

.bm-node-step {
  padding: 0 4px;
  border-radius: 3px;
  white-space: nowrap;
  color: var(--stoat-neutral-400);
  border: 1px solid var(--stoat-neutral-700);
}

.bm-node-step.is-passed {
  color: var(--bm-state-passed);
  border-color: var(--bm-state-passed);
}

.bm-node-step.is-mismatch,
.bm-node-step.is-failed {
  color: var(--bm-state-failed);
  border-color: var(--bm-state-failed);
}

/* A build that died before any test ran is hatched, so it never reads as the solid red of failing tests. */
.bm-node-step.is-failure-build {
  background: repeating-linear-gradient(
    135deg,
    transparent 0 3px,
    color-mix(in srgb, var(--bm-state-failed) 28%, transparent) 3px 5px
  );
}

/* It passed, but under another command than the step declares — never counted. */
.bm-node-step.is-mismatch {
  border-style: dashed;
}

/* Its run ran no tests (critterstack#59): amber, and it does not pass the step. */
.bm-node-step.is-empty {
  color: var(--bm-state-retrying);
  border-color: var(--bm-state-retrying);
  border-style: dashed;
}

/* A progress tied to the node (critterstack#51): a short bar of its steps and the running step, on one row. */
.bm-node-work {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
  font-size: 11px;
  line-height: 13px;
  color: var(--stoat-neutral-300);
}

.bm-node-work.is-stalled .bm-node-work-line {
  color: var(--bm-state-retrying);
}

.bm-node-work-bar {
  flex: none;
  display: flex;
  width: 48px;
  height: 5px;
  border-radius: 3px;
  overflow: hidden;
  background: var(--stoat-surface-soft);
}

.bm-node-work-bar [data-segment='done'] { background: var(--bm-state-passed); }
.bm-node-work-bar [data-segment='running'] { background: var(--bm-state-running); }
.bm-node-work-bar [data-segment='failed'] { background: var(--bm-state-failed); }
.bm-node-work-bar [data-segment='queued'] { background: var(--stoat-neutral-700); }

.bm-node-work-line {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* It passed on a dirty tree, so it proves nothing until it runs again or a person accepts it. */
.bm-node-step.is-stale {
  color: var(--bm-state-running);
  border-color: var(--bm-state-running);
  border-style: dashed;
}

.bm-node-step.is-running {
  color: var(--bm-state-running);
  border-color: var(--bm-state-running);
}

/* "An agent is on this right now": a turning ring in the accent, per the brand, in the card's head
   and on the go-to-running button. */
.bm-spinner {
  display: inline-block;
  width: 9px;
  height: 9px;
  box-sizing: border-box;
  border-radius: 50%;
  border: 2px solid rgba(218, 97, 9, 0.25);
  border-top-color: var(--stoat-accent);
  animation: bm-spin 0.8s linear infinite;
  flex: none;
}

@keyframes bm-spin {
  to { transform: rotate(360deg); }
}

.bm-node[data-status='done'] .bm-node-status {
  color: var(--bm-state-passed);
}

.bm-node[data-status='failed'] .bm-node-status,
.bm-node[data-status='failing'] .bm-node-status,
.bm-node[data-status='missing'] .bm-node-status,
.bm-node[data-status='mismatch'] .bm-node-status {
  color: var(--bm-state-failed);
}

.bm-node[data-status='running'] .bm-node-status {
  color: var(--bm-state-running);
}

.bm-node[data-status='claimed'] .bm-node-status,
.bm-node[data-status='pr-open'] .bm-node-status,
.bm-node[data-status='abandoned'] .bm-node-status,
.bm-node[data-status='stale'] .bm-node-status,
.bm-node[data-status='findings'] .bm-node-status,
.bm-node[data-status='partial'] .bm-node-status,
.bm-node[data-status='fixing'] .bm-node-status {
  color: var(--bm-state-retrying);
}

/* The card's class in one glyph: what a person does, what broke, what a control holds. */
.bm-node-stance {
  flex-shrink: 0;
  font-size: 12px;
  font-weight: 700;
  line-height: 1;
}

.bm-node-stance.is-you { color: var(--bm-state-retrying); }
.bm-node-stance.is-broken { color: var(--bm-state-failed); }
.bm-node-stance.is-held { color: var(--stoat-neutral-400); }

@media (prefers-reduced-motion: reduce) {
  .bm-spinner {
    animation: none;
    border-color: var(--stoat-accent);
  }
}
</style>
