<script setup lang="ts">
import { shownTitle } from '@/lib/nodeTitle'
import { computed, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import GateProgressBar from '@/components/GateProgressBar.vue'
import MarkdownView from '@/components/MarkdownView.vue'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import PrLines from '@/components/PrLines.vue'
import StartNodeCommand from '@/components/StartNodeCommand.vue'
import { currentActor } from '@/lib/actor'
import { mergePolicyIcon } from '@/lib/cardIcons'
import { answerQuestion, questionPrompt } from '@/lib/planQuestions'
import { postNote } from '@/lib/planNotes'
import { reviewLabel } from '@/lib/reviews'
import { proofLine, proofWarns } from '@/lib/gateProof'
import { formatAbsolute, formatRelative, useNow } from '@/composables/time'
import { addBaseFix, baseFixLabel, baseFixTitle, brokeBaseLine, offersBaseFix } from '@/lib/brokeBase'
import { gateProgress, type GateProgress } from '@/lib/gateProgress'
import { runCard, stepDuration, stepLimit, stepStateClass, stepStateWord, stepTally, tallyWords, unitCard, zoomFailing, type RunCard } from '@/lib/gateSteps'
import FailingTests from '@/components/FailingTests.vue'
import { usePlansStore, type FailingTest, type GateStepView, type GateUnitView } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'
import {
  diffStat, fetchNodeDetail, fetchNodeGitHub, leaseWords, liveNode, neighbourName, nodeControl, nodeRunLabel, pullRequestFacts,
  visibleComments, type NodeDetail, type NodeGitHub, type NodeNeighbour, type NodeRunDetail,
} from '@/lib/nodeDetail'

/**
 * One node, zoomed in: everything Stoat knows about it and the GitHub text it is about, in one place, so
 * "what is going on with this one?" is answered without leaving Stoat. Opened by clicking a card on the plan page or a
 * row on the ready board, and deep-linkable as /plans/{slug}/nodes/{id}.
 *
 * Two reads: the detail (from the store, at once) and the GitHub prose (fetched on demand, cached a minute by the
 * server), so the modal opens fast and the prose fills in. Live: the card's view comes from the plans store, which the
 * status pushes keep current, and the detail is fetched again whenever that view changes.
 */
const props = defineProps<{ slug: string; nodeId: string; open: boolean }>()
const emit = defineEmits<{ close: []; zoom: [plan: string, id: string]; changed: [] }>()

const plans = usePlansStore()
/** The run board's store: every run event over SignalR lands here, so a gate's bar moves without a reload. */
const runs = useRunsStore()
/** A second's tick for the elapsed count between heartbeats. */
const now = useNow(1000)

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })

const detail = ref<NodeDetail | null>(null)
const detailError = ref<string | null>(null)
const gitHub = ref<NodeGitHub | null>(null)
const gitHubLoading = ref(false)
const gitHubError = ref<string | null>(null)
const expandedComments = ref<Record<string, boolean>>({})
const busy = ref(false)

/** The pushed card when the store has it (newer than any fetch), else the one the detail carried. */
const live = computed(() => liveNode(plans.statuses, props.slug, props.nodeId))
const node = computed(() => live.value ?? detail.value?.node ?? null)

async function loadDetail(): Promise<void> {
  const answer = await fetchNodeDetail(props.slug, props.nodeId)
  if (answer.ok) {
    detail.value = answer.value
    detailError.value = null
  } else {
    detailError.value = answer.reason
  }
}

async function loadGitHub(refresh = false): Promise<void> {
  gitHubLoading.value = true
  try {
    const answer = await fetchNodeGitHub(props.slug, props.nodeId, refresh)
    if (answer.ok) {
      gitHub.value = answer.value
      gitHubError.value = null
    } else {
      gitHubError.value = answer.reason
    }
  } finally {
    gitHubLoading.value = false
  }
}

// A new node (a zoom to a neighbour, or the route changing) starts clean, then reads both halves.
watch(() => [props.slug, props.nodeId, props.open] as const, ([, , open]) => {
  detail.value = null
  gitHub.value = null
  detailError.value = null
  gitHubError.value = null
  expandedComments.value = {}
  if (!open) return
  void loadDetail()
  void loadGitHub()
}, { immediate: true })

// Live: a push that changed this node's card means its claim, notes or timeline may have moved too.
watch(() => JSON.stringify(live.value), (next, previous) => {
  if (props.open && previous !== undefined && next !== previous) void loadDetail()
})

// A run tagged for this node started or finished (critterstack#16): its list and its timeline lines moved. Progress needs no
// fetch: the runs store carries it.
watch(() => plans.runActivity, (activity) => {
  if (props.open && activity && activity.plan === props.slug && activity.node === props.nodeId && activity.kind !== 'run-progressed') void loadDetail()
})

const where = computed(() => (node.value && node.value.plan !== props.slug ? `${node.value.plan} / ` : ''))

function neighbourLabel(neighbour: NodeNeighbour): string {
  return neighbourName(neighbour, props.slug)
}

function when(at: string | null | undefined): string {
  return formatRelative(at) ?? ''
}

function exactly(at: string | null | undefined): string | undefined {
  return formatAbsolute(at) ?? undefined
}

function toggleComments(key: string): void {
  expandedComments.value = { ...expandedComments.value, [key]: !expandedComments.value[key] }
}

const openQuestion = computed(() => detail.value?.questions.filter((q) => !q.answer).slice(-1)[0] ?? null)
const answeredQuestions = computed(() => detail.value?.questions.filter((q) => !!q.answer) ?? [])

const isIssue = computed(() => node.value?.kind === 'issue')
const isGate = computed(() => node.value?.kind === 'test-run-gate')

// A test-run gate's runs: the whole gate's own Bobcat run when it declares no steps, else each
// step's. The run store's copy is the live one; the server's snapshot on the status is the fallback for a
// page opened mid-run. A finished run keeps its card; only an in-flight one has a bar.
const stepsDeclared = computed(() => !!node.value?.steps?.length)
const tally = computed(() => stepTally(node.value?.steps))
const gateRun = computed<RunCard | null>(() => {
  const run = node.value?.runId ? runs.runById(node.value.runId) : undefined
  return run ? runCard(run) : null
})
const gateBar = computed<GateProgress | null>(() =>
  isGate.value && !stepsDeclared.value && node.value?.status === 'running' && node.value.runId
    ? gateProgress(runs.runById(node.value.runId), node.value.progress)
    : null)
// A step that ran a Bobcat Gate lists one card per unit instead, each with its own bar.
function stepRun(step: GateStepView): RunCard | null {
  const run = step.runId && !step.units?.length ? runs.runById(step.runId) : undefined
  return run ? runCard(run) : null
}
function stepBar(step: GateStepView): GateProgress | null {
  return step.state === 'running' && step.runId && !step.units?.length ? gateProgress(runs.runById(step.runId), step.progress) : null
}
function unitRun(unit: GateUnitView): RunCard {
  return unitCard(unit, runs.runById(unit.runId))
}
function unitBar(unit: GateUnitView): GateProgress | null {
  return unit.state === 'running' ? gateProgress(runs.runById(unit.runId), unit.progress) : null
}
// Every run tagged for the node (critterstack#16): the runs store's copy when the page has it, the detail's otherwise.
const nodeRuns = computed<NodeRunDetail[]>(() => detail.value?.runs ?? [])
function nodeRun(run: NodeRunDetail): RunCard {
  return unitCard(
    { name: nodeRunLabel(run), runId: run.runId, suite: run.suite, state: run.state === 'orphaned' ? 'failed' : run.state, exitCode: run.exitCode, at: run.startedAt, progress: run.progress },
    runs.runById(run.runId))
}
function nodeRunBar(run: NodeRunDetail): GateProgress | null {
  return run.state === 'running' ? gateProgress(runs.runById(run.runId), run.progress) : null
}
/** A running run's line in the timeline carries its live count, from the runs store. */
function timelineCount(runId: string | null | undefined): string | null {
  if (!runId) return null
  const bar = gateProgress(runs.runById(runId), detail.value?.runs?.find((r) => r.runId === runId)?.progress)
  return bar ? `${bar.done}${bar.total !== null ? `/${bar.total}` : ''} finished${bar.failed ? `, ${bar.failed} failed` : ''}` : null
}
// Every failing test of a red step: the detail's read lists them all where the pushed card carries five.
function stepFailing(step: GateStepView): FailingTest[] {
  return zoomFailing(step, detail.value?.node.steps?.find((s) => s.id === step.id))
}
const gateFailing = computed<FailingTest[]>(() => (node.value ? zoomFailing(node.value, detail.value?.node) : []))
function evidenceWord(step: GateStepView): string | null {
  return step.evidence === 'run' ? 'Bobcat run' : step.evidence === 'exec' ? 'gate exec' : null
}
const notDone = computed(() => !!node.value && node.value.status !== 'done')
const hasMergePolicy = computed(() => !!node.value && (node.value.kind === 'issue' || node.value.kind === 'pr') && notDone.value)

async function refreshAfter(work: () => Promise<{ ok: true } | { ok: false; reason: string }>): Promise<void> {
  busy.value = true
  try {
    const done = await work()
    if (!done.ok) ElMessage.error(done.reason)
    await plans.fetchStatus(props.slug)
    await loadDetail()
    emit('changed')
  } finally {
    busy.value = false
  }
}

function control(route: 'approve' | 'merge' | 'allow-asserted' | 'reverify', method: 'POST' | 'DELETE', body?: object) {
  return refreshAfter(() => nodeControl(props.slug, props.nodeId, route, method, currentActor(), body))
}

async function confirmed(message: string, title: string, confirmButtonText: string): Promise<boolean> {
  try {
    await ElMessageBox.confirm(message, title, { confirmButtonText, cancelButtonText: 'Cancel', type: 'warning', autofocus: false })
    return true
  } catch {
    return false
  }
}

function approve(): Promise<void> {
  return control('approve', 'POST', { by: currentActor() })
}

async function withdraw(): Promise<void> {
  if (!(await confirmed(`The agent loop stops offering '${props.nodeId}'. An agent already on it is not stopped.`, 'Withdraw the go-ahead?', 'Withdraw'))) return
  await control('approve', 'DELETE')
}

async function toggleMerge(): Promise<void> {
  const next = node.value?.merge === 'merge-on-green' ? 'manual-review' : 'merge-on-green'
  if (next === 'merge-on-green' && !(await confirmed(
    'The PR may be merged as soon as its CI is green, with no review by a person.', 'Merge on green?', 'Auto-merge'))) return
  await control('merge', 'POST', { merge: next, by: currentActor() })
}

async function allowAsserted(): Promise<void> {
  if (!(await confirmed(`An agent's own word that '${props.nodeId}' passed will then be enough to mark it done.`, 'Allow asserted results?', 'Allow'))) return
  await control('allow-asserted', 'POST')
}

async function reverify(): Promise<void> {
  if (!(await confirmed(`'${props.nodeId}' goes stale and ready again: its last pass stops counting.`, 'Verify this gate again?', 'Re-verify'))) return
  await control('reverify', 'POST')
}

/** The fix-base need's button, while the red has no fix node. */
const offersFix = computed(() => !!node.value && offersBaseFix(node.value))

function proposeFix(): Promise<void> {
  return refreshAfter(async () => {
    const sent = await addBaseFix(props.slug, props.nodeId, currentActor())
    if (sent.ok) ElMessage.success(sent.added ? `Added ${sent.node}: give it the go-ahead when you want an agent on it` : `${sent.node} already fixes it`)
    return sent.ok ? { ok: true } : sent
  })
}

async function addNote(): Promise<void> {
  let text: string
  try {
    text = ((await ElMessageBox.prompt(
      'On the record as your word: it shows on the card and in the Activity, and never changes a status.',
      `A note on '${props.nodeId}'`,
      { confirmButtonText: 'Add note', cancelButtonText: 'Cancel', inputType: 'textarea' },
    )) as { value: string }).value
  } catch {
    return
  }
  if (!text.trim()) return
  await refreshAfter(() => postNote(props.slug, props.nodeId, text, currentActor()))
}

async function answer(): Promise<void> {
  const question = openQuestion.value
  if (!question) return
  let text: string
  try {
    text = ((await ElMessageBox.prompt(questionPrompt(question), `${question.agent} asks, on '${props.nodeId}'`, {
      confirmButtonText: 'Answer', cancelButtonText: 'Not now', inputType: 'textarea', inputValue: question.options[0] ?? '',
    })) as { value: string }).value
  } catch {
    return
  }
  if (!text.trim()) return
  await refreshAfter(() => answerQuestion(props.slug, props.nodeId, question.id, text, currentActor()))
}
</script>

<template>
  <el-dialog v-model="visible" width="880px" class="bm-node-zoom" :data-node-id="nodeId" top="6vh" append-to-body>
    <template #header>
      <div v-if="node" class="bm-nd-header" :style="{ '--plan-color': node.color }">
        <span class="bm-nd-kind"><NodeKindIcon :kind="node.kind" />{{ node.kind }}</span>
        <span class="bm-nd-id">{{ where }}{{ node.id }}</span>
        <span class="bm-nd-status" :data-status="node.status">{{ node.status }}</span>
        <span v-if="detail" class="bm-nd-readiness" data-test="readiness" :class="{ 'is-ready': node.ready }">{{ detail.readiness }}</span>
        <a v-if="detail?.url" :href="detail.url" target="_blank" rel="noopener" class="bm-nd-ref" data-test="binding">{{ node.ref }} ↗</a>
        <span v-else-if="node.ref" class="bm-nd-ref">{{ node.ref }}</span>
      </div>
      <div v-else class="bm-nd-header"><span class="bm-nd-id">{{ nodeId }}</span></div>
    </template>

    <p v-if="detailError && !node" class="bm-nd-error" data-test="detail-error">Could not load '{{ nodeId }}': {{ detailError }}</p>

    <template v-if="node">
      <h2 class="bm-nd-title">{{ shownTitle(node) }}</h2>
      <p v-if="proofLine(node)" class="bm-nd-proof" :class="{ 'is-warn': proofWarns(node) }" data-test="proof" :title="node.detail ?? ''">
        {{ proofLine(node) }}
      </p>
      <p v-for="warning in node.versionSkew ?? []" :key="warning" class="bm-nd-proof is-warn" data-test="version-skew">⚠ {{ warning }}</p>
      <p v-if="brokeBaseLine(node)" class="bm-nd-proof is-warn" data-test="broke-base">
        <a :href="node.brokeBase!.url" target="_blank" rel="noopener">{{ brokeBaseLine(node) }}</a>
        <span>{{ node.brokeBase!.fixNode ? ` · fixed by ${node.brokeBase!.fixNode}` : ' · nothing fixes it yet' }}</span>
        <button v-if="offersFix" type="button" data-test="add-base-fix" :disabled="busy" :title="baseFixTitle(node)" @click="proposeFix">{{ baseFixLabel }}</button>
      </p>

      <!-- The card's own actions, repeated: a zoom must not send a person back to the card to act. -->
      <div class="bm-nd-actions" data-test="actions">
        <template v-if="isIssue && notDone">
          <el-button v-if="node.approvedForAgents" size="small" :disabled="busy" class="bm-nd-withdraw" title="Withdraw the go-ahead" @click="withdraw">✓ agents (withdraw)</el-button>
          <el-button v-else size="small" type="primary" :disabled="busy" class="bm-nd-approve" title="Give the go-ahead" @click="approve">approve for agents</el-button>
        </template>
        <el-button v-if="hasMergePolicy" size="small" :disabled="busy" class="bm-nd-merge" title="Merge policy" @click="toggleMerge">
          {{ mergePolicyIcon(node.merge) }} {{ node.merge === 'merge-on-green' ? 'merge on green' : 'manual review' }}
        </el-button>
        <template v-if="isGate">
          <el-button v-if="node.assertionsAllowed" size="small" :disabled="busy" @click="control('allow-asserted', 'DELETE')">✓ asserted ok (withdraw)</el-button>
          <el-button v-else-if="notDone" size="small" :disabled="busy" class="bm-nd-allow" @click="allowAsserted">allow asserted</el-button>
          <el-button v-if="!notDone" size="small" :disabled="busy" class="bm-nd-reverify" @click="reverify">⟲ re-verify</el-button>
        </template>
        <el-button size="small" :disabled="busy" class="bm-nd-note" @click="addNote">+ note</el-button>
        <a v-if="detail?.url" :href="detail.url" target="_blank" rel="noopener" class="bm-nd-open" title="Open in GitHub">open in GitHub ↗</a>
      </div>

      <section v-if="detail?.brief" class="bm-nd-section">
        <h3>Brief</h3>
        <MarkdownView :source="detail.brief" />
      </section>

      <!-- What is happening now. -->
      <section class="bm-nd-section" data-test="now">
        <h3>Now</h3>
        <StartNodeCommand v-if="node.ready && !node.claimedBy && node.status !== 'done' && ['issue', 'slice', 'test-run-gate', 'review'].includes(node.kind)" :plan="node.plan" :node="node" />
        <div v-if="openQuestion" class="bm-nd-question" data-test="open-question">
          <strong>{{ openQuestion.agent }} asks:</strong> {{ openQuestion.text }}
          <span v-if="openQuestion.options.length" class="bm-nd-muted">({{ openQuestion.options.join(' · ') }})</span>
          <el-button size="small" type="primary" :disabled="busy" class="bm-nd-answer" title="Answer" @click="answer">answer</el-button>
        </div>
        <div v-if="detail?.claim" class="bm-nd-claim" data-test="claim">
          <span>⚑ {{ detail.claim.agent }}</span>
          <span class="bm-nd-muted" :title="exactly(detail.claim.claimedAt)">
            {{ detail.claim.live ? 'holds it' : detail.claim.released ? 'released it' : 'held it (lease lapsed)' }}, claimed {{ when(detail.claim.claimedAt) }}
          </span>
          <span v-if="leaseWords(detail.claim.expiresAt, detail.claim.live, now)" class="bm-nd-muted" data-test="lease" :title="exactly(detail.claim.expiresAt)">· {{ leaseWords(detail.claim.expiresAt, detail.claim.live, now) }}</span>
          <span v-if="node.claimHealth" class="bm-nd-health" :class="`is-${node.claimHealth}`" :title="node.claimHealthReason ?? ''">{{ node.claimHealth }}</span>
          <router-link v-if="detail.claim.session" :to="{ name: 'agent', params: { sessionId: detail.claim.session } }" class="bm-nd-session">session {{ detail.claim.session }}</router-link>
          <div v-if="detail.claim.note" class="bm-nd-report" data-test="report">“{{ detail.claim.note }}”</div>
          <ul v-if="detail.claim.steps.length" class="bm-nd-list">
            <li v-for="step in detail.claim.steps" :key="step.id" :class="`is-${step.state}`" data-test="claim-step">{{ step.title }}: {{ step.state }}<span v-if="step.note"> — {{ step.note }}</span><span v-if="step.runTag" class="bm-nd-muted"> · runs tagged <code>{{ step.runTag }}</code></span></li>
          </ul>
        </div>
        <p v-if="!openQuestion && !detail?.claim" class="bm-nd-muted">No agent has claimed it.</p>
        <PrLines v-if="node.prs?.length" :prs="node.prs" :merge="node.merge" :gates="node.localGates" :ci-off="node.ciOff" />
        <ul v-if="node.localGates?.length" class="bm-nd-local-gates" data-test="local-gates">
          <li v-for="gate in node.localGates" :key="gate.name" :data-state="gate.state">
            <span>{{ gate.sentence }}</span>
            <span v-if="gate.standsIn" class="bm-nd-muted"> · stands in for CI</span>
            <span v-if="gate.primary" class="bm-nd-muted"> · primary checkout only</span>
            <code v-if="gate.state !== 'passed'">{{ gate.rerun }}</code>
          </li>
        </ul>
        <div v-if="node.review && reviewLabel(node.review)" class="bm-nd-muted">Review: {{ reviewLabel(node.review) }}</div>
      </section>

      <!-- A test-run gate's runs: each declared step, where it stands, its latest run, its bar while
           one is in flight, and the exact command that runs it again. A gate with no steps shows its one run. -->
      <section v-if="isGate" class="bm-nd-section bm-nd-gate" data-test="gate">
        <h3>
          Test runs
          <span v-if="tally" class="bm-nd-gate-tally" data-test="gate-tally">{{ tallyWords(tally) }}</span>
        </h3>
        <p v-if="node.status === 'stale'" class="bm-nd-muted bm-nd-gate-stale" data-test="gate-stale">{{ node.detail }}</p>
        <template v-if="!stepsDeclared">
          <FailingTests :failure="node.failure" :failed-tests="node.failedTests" :failing="gateFailing" />
          <GateProgressBar v-if="gateBar" :progress="gateBar" :now="now" />
          <div v-if="gateRun" class="bm-nd-run-card" :class="`is-${gateRun.outcome}`" data-test="gate-run">
            <a :href="gateRun.href" target="_blank" rel="noopener">{{ gateRun.words }}</a>
            <span v-if="gateRun.duration" class="bm-nd-muted"> · {{ gateRun.duration }}</span>
            <span v-if="gateRun.droppedEvents" class="bm-nd-incomplete" data-test="gate-incomplete">per-test detail incomplete — {{ gateRun.droppedEvents }} events dropped on the way here</span>
          </div>
          <p v-else-if="!gateBar && node.status !== 'stale'" class="bm-nd-muted">{{ node.detail }}</p>
        </template>
        <ol v-else class="bm-nd-gate-steps">
          <li v-for="step in node.steps" :key="step.id" class="bm-nd-gate-step" :class="[`is-${step.state}`, `is-${stepStateClass(step)}`]" data-test="gate-step">
            <div class="bm-nd-gate-step-head">
              <span class="bm-nd-gate-step-state" data-test="step-state">{{ stepStateWord(step) }}</span>
              <strong>{{ step.title ?? step.id }}</strong>
              <span v-if="step.title" class="bm-nd-muted">{{ step.id }}</span>
              <span v-if="evidenceWord(step)" class="bm-nd-muted">{{ evidenceWord(step) }}</span>
              <span v-if="stepDuration(step)" class="bm-nd-muted" data-test="step-duration">{{ stepDuration(step) }}</span>
              <span v-if="step.at" class="bm-nd-muted" :title="exactly(step.at)">{{ when(step.at) }}</span>
              <span v-if="step.timeout" class="bm-nd-muted" data-test="step-limit">limit {{ stepLimit(step) }}</span>
            </div>
            <FailingTests :failure="step.failure" :failed-tests="step.failedTests" :failing="stepFailing(step)" />
            <div v-if="step.reason" class="bm-nd-gate-step-reason" data-test="step-reason">{{ step.reason }}</div>
            <GateProgressBar v-if="stepBar(step)" :progress="stepBar(step)!" :now="now" />
            <div v-if="stepRun(step)" class="bm-nd-run-card" :class="`is-${stepRun(step)!.outcome}`" data-test="step-run">
              <a :href="stepRun(step)!.href" target="_blank" rel="noopener">{{ stepRun(step)!.words }}</a>
              <span v-if="stepRun(step)!.duration" class="bm-nd-muted"> · {{ stepRun(step)!.duration }}</span>
              <span v-if="stepRun(step)!.droppedEvents" class="bm-nd-incomplete" data-test="step-incomplete">per-test detail incomplete — {{ stepRun(step)!.droppedEvents }} events dropped on the way here</span>
            </div>
            <ul v-if="step.units?.length" class="bm-nd-units" data-test="step-units">
              <li v-for="unit in step.units" :key="unit.runId" data-test="step-unit">
                <div class="bm-nd-run-card" :class="`is-${unitRun(unit).outcome}`">
                  <a :href="unitRun(unit).href" target="_blank" rel="noopener">{{ unitRun(unit).words }}</a>
                  <span v-if="unitRun(unit).duration" class="bm-nd-muted"> · {{ unitRun(unit).duration }}</span>
                </div>
                <GateProgressBar v-if="unitBar(unit)" :progress="unitBar(unit)!" :now="now" />
              </li>
            </ul>
            <div v-if="step.rerun" class="bm-nd-gate-rerun"><code data-test="step-rerun">{{ step.rerun }}</code></div>
            <div v-else-if="!step.run" class="bm-nd-muted">declares no command — run it through <code>critterstack gate exec {{ node.plan }}/{{ node.id }} --step {{ step.id }} -- &lt;command&gt;</code></div>
          </li>
        </ol>
      </section>

      <!-- A gate with no steps whose suite was a Bobcat Gate. -->
      <section v-if="node.units?.length" class="bm-nd-section" data-test="gate-units">
        <h3>Units</h3>
        <ul class="bm-nd-units">
          <li v-for="unit in node.units" :key="unit.runId" data-test="gate-unit">
            <div class="bm-nd-run-card" :class="`is-${unitRun(unit).outcome}`">
              <a :href="unitRun(unit).href" target="_blank" rel="noopener">{{ unitRun(unit).words }}</a>
              <span v-if="unitRun(unit).duration" class="bm-nd-muted"> · {{ unitRun(unit).duration }}</span>
            </div>
            <GateProgressBar v-if="unitBar(unit)" :progress="unitBar(unit)!" :now="now" />
          </li>
        </ul>
      </section>

      <!-- Every Bobcat run tagged for the node, one of its gate steps or a step its holder declared (critterstack#16), newest
           first, beside the claim above: each with its live bar while in flight and a link to the run on the console. -->
      <section v-if="nodeRuns.length" class="bm-nd-section" data-test="node-runs">
        <h3>Bobcat runs</h3>
        <ul class="bm-nd-units">
          <li v-for="run in nodeRuns" :key="run.runId" data-test="node-run">
            <div class="bm-nd-run-card" :class="`is-${nodeRun(run).outcome}`">
              <a :href="nodeRun(run).href" target="_blank" rel="noopener">{{ nodeRun(run).words }}</a>
              <span v-if="run.startedAt" class="bm-nd-muted" :title="exactly(run.startedAt)"> · started {{ when(run.startedAt) }}</span>
              <span v-if="nodeRun(run).duration" class="bm-nd-muted"> · {{ nodeRun(run).duration }}</span>
              <router-link v-if="run.session" :to="{ name: 'agent', params: { sessionId: run.session } }" class="bm-nd-session" data-test="run-session">· session {{ run.session }}</router-link>
            </div>
            <GateProgressBar v-if="nodeRunBar(run)" :progress="nodeRunBar(run)!" :now="now" />
          </li>
        </ul>
      </section>

      <!-- The work, from GitHub. -->
      <section v-if="node.kind === 'issue' || node.kind === 'pr'" class="bm-nd-section" data-test="github">
        <h3>
          On GitHub
          <button type="button" class="bm-nd-refresh" :disabled="gitHubLoading" title="Ask GitHub again" @click="loadGitHub(true)">⟳</button>
        </h3>
        <p v-if="gitHubLoading && !gitHub" class="bm-nd-muted">Reading GitHub…</p>
        <p v-else-if="gitHubError" class="bm-nd-error">{{ gitHubError }}</p>
        <p v-else-if="gitHub?.unavailable" class="bm-nd-muted" data-test="github-unavailable">{{ gitHub.unavailable }}</p>
        <template v-if="gitHub && !gitHub.unavailable">
          <article v-if="gitHub.issue" class="bm-nd-issue" data-test="issue">
            <div class="bm-nd-gh-head">
              <a :href="gitHub.issue.url" target="_blank" rel="noopener">#{{ gitHub.issue.number }} {{ gitHub.issue.title }}</a>
              <span class="bm-nd-muted">{{ gitHub.issue.state }}</span>
              <span v-for="label in gitHub.issue.labels" :key="label" class="bm-nd-label">{{ label }}</span>
              <span v-if="gitHub.issue.milestone" class="bm-nd-muted">milestone {{ gitHub.issue.milestone }}</span>
            </div>
            <MarkdownView v-if="gitHub.issue.body" :source="gitHub.issue.body" />
            <template v-if="gitHub.issue.comments.length">
              <div v-for="(comment, i) in visibleComments(gitHub.issue.comments, !!expandedComments.issue)" :key="i" class="bm-nd-comment">
                <div class="bm-nd-muted">{{ comment.author ?? 'someone' }} · {{ when(comment.at) }}</div>
                <MarkdownView :source="comment.body" />
              </div>
              <button
                v-if="gitHub.issue.comments.length > 3 || gitHub.issue.commentCount > gitHub.issue.comments.length"
                type="button"
                class="bm-nd-more"
                @click="toggleComments('issue')"
              >
                {{ expandedComments.issue ? 'fewer comments' : `all ${gitHub.issue.comments.length} recent comments (${gitHub.issue.commentCount} in all)` }}
              </button>
            </template>
          </article>

          <article v-for="pr in gitHub.pullRequests" :key="pr.number" class="bm-nd-pr" data-test="pull-request">
            <div class="bm-nd-gh-head">
              <a :href="pr.url" target="_blank" rel="noopener">⇄ #{{ pr.number }} {{ pr.title }}</a>
              <span class="bm-nd-muted">{{ pullRequestFacts(pr).join(' · ') }}</span>
              <span class="bm-nd-diff">{{ diffStat(pr) }}</span>
            </div>
            <MarkdownView v-if="pr.body" :source="pr.body" />
            <ul v-if="pr.checks.length" class="bm-nd-checks">
              <li v-for="check in pr.checks" :key="check.name" class="bm-nd-check" :class="`is-${check.state}`" data-test="check">
                <a v-if="check.url" :href="check.url" target="_blank" rel="noopener">{{ check.name }}</a>
                <span v-else>{{ check.name }}</span>
                <span class="bm-nd-muted"> {{ check.state }}</span>
                <template v-if="check.state === 'failed'">
                  <div v-for="(note, i) in check.annotations" :key="i" class="bm-nd-annotation">{{ note }}</div>
                  <pre v-if="check.logTail" class="bm-nd-log" data-test="log-tail">{{ check.logTail }}</pre>
                  <div v-else-if="check.summary" class="bm-nd-muted">{{ check.summary }}</div>
                </template>
              </li>
            </ul>
            <template v-if="pr.comments.length">
              <div v-for="(comment, i) in visibleComments(pr.comments, !!expandedComments[`pr${pr.number}`])" :key="i" class="bm-nd-comment">
                <div class="bm-nd-muted">{{ comment.author ?? 'someone' }} · {{ when(comment.at) }}</div>
                <MarkdownView :source="comment.body" />
              </div>
              <button v-if="pr.comments.length > 3" type="button" class="bm-nd-more" @click="toggleComments(`pr${pr.number}`)">
                {{ expandedComments[`pr${pr.number}`] ? 'fewer comments' : `all ${pr.comments.length} recent comments` }}
              </button>
            </template>
          </article>
        </template>
      </section>

      <!-- Neighbourhood: each a zoom. -->
      <section v-if="detail && (detail.dependsOn.length || detail.unblocks.length)" class="bm-nd-section bm-nd-neighbours">
        <div v-if="detail.dependsOn.length">
          <h3>Depends on</h3>
          <button
            v-for="n in detail.dependsOn"
            :key="`${n.plan}/${n.id}`"
            type="button"
            class="bm-nd-neighbour"
            data-test="depends-on"
            :data-status="n.status"
            :title="n.title"
            @click="emit('zoom', n.plan, n.id)"
          >{{ neighbourLabel(n) }} <span class="bm-nd-muted">{{ n.status }}</span></button>
        </div>
        <div v-if="detail.unblocks.length">
          <h3>Unblocks</h3>
          <button
            v-for="n in detail.unblocks"
            :key="`${n.plan}/${n.id}`"
            type="button"
            class="bm-nd-neighbour"
            data-test="unblocks"
            :data-status="n.status"
            :title="n.title"
            @click="emit('zoom', n.plan, n.id)"
          >{{ neighbourLabel(n) }} <span class="bm-nd-muted">{{ n.status }}</span></button>
        </div>
      </section>

      <section v-if="detail && (detail.notes.length || answeredQuestions.length || detail.gateRuns.length || detail.timeline.length)" class="bm-nd-section">
        <h3>History</h3>
        <div v-for="(note, i) in detail.notes" :key="`n${i}`" class="bm-nd-note-line" data-test="note">
          ✍ <strong>{{ note.by }}</strong> <span class="bm-nd-muted">{{ when(note.at) }}</span> {{ note.text }}
        </div>
        <div v-for="q in answeredQuestions" :key="q.id" class="bm-nd-note-line">
          ? {{ q.agent }} asked “{{ q.text }}” · {{ q.answeredBy }} answered “{{ q.answer }}”
        </div>
        <div v-for="run in detail.gateRuns" :key="run.runId" class="bm-nd-run" :class="run.exitCode === 0 ? 'is-passed' : run.exitCode === null ? 'is-running' : 'is-failed'">
          <code>{{ run.step ? `${run.step}: ` : '' }}{{ run.command }}</code>
          <span class="bm-nd-muted"> {{ run.exitCode === null ? 'running' : `exited ${run.exitCode}` }} · {{ when(run.startedAt) }}</span>
          <pre v-if="run.exitCode && run.outputTail" class="bm-nd-log">{{ run.outputTail }}</pre>
        </div>
        <div class="bm-nd-timeline">
          <div v-for="(entry, i) in detail.timeline" :key="`t${i}`" class="bm-nd-timeline-row" :class="entry.tone ? `tone-${entry.tone}` : ''" data-test="timeline">
            <span class="bm-nd-muted" :title="exactly(entry.at)">{{ when(entry.at) }}</span>
            <span class="bm-nd-source">{{ entry.source }}</span>
            <a v-if="entry.link" :href="entry.link" target="_blank" rel="noopener">{{ entry.summary }}</a>
            <span v-else>{{ entry.summary }}</span>
            <span v-if="entry.source === 'run' && timelineCount(entry.run)" class="bm-nd-muted" data-test="timeline-count">{{ timelineCount(entry.run) }}</span>
            <span class="bm-nd-muted">{{ entry.by ?? '' }}</span>
          </div>
        </div>
      </section>

      <section v-if="detail && (detail.recall.repositoryNotes.length || detail.recall.memories.length)" class="bm-nd-section" data-test="recall">
        <h3>To recall</h3>
        <div v-for="(note, i) in detail.recall.repositoryNotes" :key="`r${i}`" class="bm-nd-comment">
          <div class="bm-nd-muted">{{ detail.recall.repository }} note · {{ note.by }}</div>
          <MarkdownView :source="note.markdown" />
        </div>
        <router-link
          v-for="memory in detail.recall.memories"
          :key="memory.memoryId"
          :to="{ name: 'memories', params: { id: memory.memoryId } }"
          class="bm-nd-memory"
        >{{ memory.title }} <span class="bm-nd-muted">{{ memory.scope }}</span></router-link>
      </section>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-nd-header {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 10px;
  padding-left: 10px;
  border-left: 3px solid var(--plan-color, var(--stoat-accent));
}

.bm-nd-kind {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-nd-id {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  color: var(--stoat-coat);
}

.bm-nd-status {
  font-size: 12px;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
}

.bm-nd-status[data-status='done'] {
  border-color: var(--bm-state-passed);
  color: var(--bm-state-passed);
}

.bm-nd-status[data-status='failed'] {
  border-color: var(--bm-state-failed);
  color: var(--bm-state-failed);
}

.bm-nd-readiness {
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-nd-proof {
  margin: 0 0 8px;
  font-size: 12px;
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  color: var(--bm-state-passed);
}

.bm-nd-proof.is-warn {
  color: var(--bm-state-retrying);
}

.bm-nd-readiness.is-ready {
  color: var(--bm-state-passed);
}

.bm-nd-ref,
.bm-nd-open {
  font-size: 12px;
  color: var(--bm-link);
}

.bm-nd-title {
  margin: 0 0 10px;
  font-size: 18px;
  color: var(--stoat-coat);
}

.bm-nd-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  margin-bottom: 12px;
}

.bm-nd-actions .el-button + .el-button {
  margin-left: 0;
}

.bm-nd-section {
  margin: 14px 0;
  padding-top: 10px;
  border-top: 1px solid var(--bm-divider);
}

.bm-nd-section h3 {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0 0 8px;
  font-size: 13px;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--stoat-neutral-500);
}

.bm-nd-muted {
  font-size: 12px;
  color: var(--stoat-neutral-500);
}

.bm-nd-error {
  color: var(--bm-state-failed);
}

.bm-nd-question,
.bm-nd-claim {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 8px;
  margin-bottom: 8px;
}

.bm-nd-question {
  padding: 6px 8px;
  border-left: 3px solid var(--bm-state-retrying);
  background: var(--bm-state-retrying-bg);
}

.bm-nd-report {
  flex-basis: 100%;
  color: var(--stoat-neutral-300);
}

.bm-nd-health.is-stalled,
.bm-nd-health.is-orphaned {
  color: var(--bm-state-retrying);
}

.bm-nd-session {
  font-size: 12px;
  color: var(--bm-link);
}

.bm-nd-list {
  flex-basis: 100%;
  margin: 0;
  padding-left: 1.2em;
  font-size: 13px;
}

/* The gate's steps as a list, each with its state, run, bar and re-run command. */
.bm-nd-gate-tally {
  font-weight: 400;
  text-transform: none;
  letter-spacing: 0;
  font-size: 12px;
}

.bm-nd-local-gates {
  font-size: 12px;
  list-style: none;
  margin: 4px 0 0;
  padding: 0;
}

.bm-nd-local-gates code {
  display: block;
  font-size: 11px;
}

.bm-nd-gate-steps {
  margin: 0;
  padding: 0;
  list-style: none;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.bm-nd-gate-step {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 6px 10px;
  border-left: 3px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: var(--stoat-neutral-900);
  font-size: 13px;
}

.bm-nd-gate-step.is-passed { border-left-color: var(--bm-state-passed); }
.bm-nd-gate-step.is-failed,
.bm-nd-gate-step.is-mismatch { border-left-color: var(--bm-state-failed); }
.bm-nd-gate-step.is-running { border-left-color: var(--bm-state-running); }

.bm-nd-gate-step-head {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 8px;
}

.bm-nd-gate-step-state {
  font-size: 11px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--stoat-neutral-400);
}

.is-passed > .bm-nd-gate-step-head > .bm-nd-gate-step-state { color: var(--bm-state-passed); }
.is-failed > .bm-nd-gate-step-head > .bm-nd-gate-step-state,
.is-mismatch > .bm-nd-gate-step-head > .bm-nd-gate-step-state { color: var(--bm-state-failed); }
.is-running > .bm-nd-gate-step-head > .bm-nd-gate-step-state { color: var(--bm-state-running); }

.bm-nd-gate-step-reason {
  font-size: 12px;
  color: var(--bm-state-failed);
}

.bm-nd-run-card {
  font-size: 12px;
}

.bm-nd-units {
  list-style: none;
  margin: 4px 0 0;
  padding: 0 0 0 10px;
  border-left: 2px solid var(--stoat-neutral-700);
}

.bm-nd-units li + li { margin-top: 2px; }

.bm-nd-run-card.is-passed a { color: var(--bm-state-passed); }
.bm-nd-run-card.is-failed a,
.bm-nd-run-card.is-orphaned a { color: var(--bm-state-failed); }
.bm-nd-run-card.is-running a { color: var(--bm-state-running); }

.bm-nd-incomplete {
  display: block;
  color: var(--bm-state-retrying);
}

.bm-nd-gate-rerun code {
  display: block;
  padding: 4px 8px;
  border-radius: 4px;
  background: var(--stoat-neutral-800);
  font-size: 12px;
  user-select: all;
  overflow-wrap: anywhere;
}

.bm-nd-gate-stale {
  border-left: 3px solid var(--bm-state-retrying);
  padding-left: 8px;
}

.bm-nd-refresh,
.bm-nd-more {
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  color: var(--stoat-neutral-300);
  cursor: pointer;
}

.bm-nd-gh-head {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 8px;
  margin-bottom: 6px;
}

.bm-nd-gh-head a {
  color: var(--bm-link);
  font-weight: 600;
}

.bm-nd-label {
  font-size: 11px;
  padding: 0 6px;
  border-radius: 999px;
  border: 1px solid var(--stoat-neutral-700);
}

.bm-nd-diff {
  font-size: 12px;
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  color: var(--stoat-neutral-400);
}

.bm-nd-issue,
.bm-nd-pr {
  margin-bottom: 14px;
}

.bm-nd-comment {
  margin: 8px 0 8px 12px;
  padding-left: 10px;
  border-left: 2px solid var(--stoat-neutral-800);
}

.bm-nd-checks {
  margin: 6px 0;
  padding-left: 0;
  list-style: none;
}

.bm-nd-check {
  margin: 2px 0;
  font-size: 13px;
}

.bm-nd-check.is-failed > a,
.bm-nd-check.is-failed > span:first-child {
  color: var(--bm-state-failed);
}

.bm-nd-check.is-passed > a {
  color: var(--bm-state-passed);
}

.bm-nd-annotation {
  margin-left: 12px;
  font-size: 12px;
  color: var(--stoat-neutral-300);
}

.bm-nd-log {
  max-height: 260px;
  overflow: auto;
  margin: 4px 0 4px 12px;
  padding: 8px 10px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 6px;
  background: var(--stoat-surface-soft);
  font-size: 11.5px;
  white-space: pre-wrap;
}

.bm-nd-neighbours {
  display: flex;
  gap: 32px;
}

.bm-nd-neighbour {
  display: block;
  margin: 2px 0;
  padding: 2px 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  color: var(--stoat-neutral-200);
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 12px;
  cursor: pointer;
}

.bm-nd-neighbour[data-status='done'] {
  border-color: var(--bm-state-passed);
}

.bm-nd-note-line,
.bm-nd-run,
.bm-nd-timeline-row {
  margin: 3px 0;
  font-size: 13px;
}

.bm-nd-timeline-row {
  display: grid;
  grid-template-columns: 90px 60px 1fr auto;
  gap: 8px;
}

.bm-nd-timeline-row.tone-failed {
  color: var(--bm-state-failed);
}

.bm-nd-source {
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-nd-memory {
  display: block;
  margin: 2px 0;
  color: var(--bm-link);
}
</style>
