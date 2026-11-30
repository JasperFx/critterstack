<script setup lang="ts">
import RepoIcon from '@/components/RepoIcon.vue'
import { computed, onScopeDispose, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import {
  fetchRunnerStart,
  fetchRunnerStartLog,
  holdLine,
  rowCommand,
  rowStateWord,
  startLine,
  startRunner,
  startStillComingUp,
  type PlanRunner,
  type PlanRunnerCommandKind,
  type PlanRunnerRow,
  type RunnerStartPreview,
  type RunnerStartView,
} from '@/lib/planRunners'
import { bandApproveLabel, bandName } from '@/lib/planBands'
import type { CardApprovals } from '@/lib/columnApproval'
import type { SessionLimit } from '@/stores/plans-store'
import { currentActor } from '@/lib/actor'
import { setSessionLimit } from '@/lib/sessionLimits'
import { formatRelative, useNow } from '@/composables/time'

/**
 * One repository's band on the plan board (stoat#235): everything about that repository in one line over its cards. Its runner
 * and what state it is in (saying "no runner" plainly, with the command that starts one, and a Start that launches it on the
 * server's machine, stoat#245), CI on or off (#224), Pause / Start and Hold / Release, its session limit (#197), how much is
 * ready, and "approve all N in {repo}", which replaced the per-column approve all because a column mixes repositories. A
 * runner's callouts are never here: they stand above the board, never folded.
 */
const props = defineProps<{
  plan: string
  repository: string | null
  /** The plan's runner row for this repository (stoat#198); null for a band of other plans' cards, or a server without rows. */
  row: PlanRunnerRow | null
  /** That row's runner as the runners poll last saw it, which is newer than the pushed row (paused by whom, a command in flight). */
  runner: PlanRunner | null
  done: number
  total: number
  ready: number
  approvals: CardApprovals
  limit: SessionLimit | null
  /** Every card in the band belongs to another plan. */
  borrowedOnly: boolean
}>()
const emit = defineEmits<{
  command: [kind: PlanRunnerCommandKind, runnerId: string]
  hold: [repository: string]
  ci: [repository: string, off: boolean]
  approve: [ids: string[]]
  withdraw: [ids: string[]]
}>()
const now = useNow()

const live = computed(() => props.row?.runner?.connected === true)
const runnerState = computed(() => props.runner?.state ?? props.row?.runner?.state ?? null)
const noRunner = computed(() => props.row?.state === 'no-runner' || props.row?.state === 'runner-gone')
const pending = computed(() => props.runner?.commands.find((c) => c.state === 'queued' || c.state === 'sent') ?? null)
const callouts = computed(() => props.runner?.callouts.length ?? 0)

const copied = ref(false)

// Typed through globalThis rather than the DOM lib, so the vitest config (`lib: []`) can check what imports this.
type Clipboard = { writeText(text: string): Promise<void> }

async function copyCommand(): Promise<void> {
  const clipboard = (globalThis as { navigator?: { clipboard?: Clipboard } }).navigator?.clipboard
  if (!clipboard || !props.row) return
  await clipboard.writeText(rowCommand(props.plan, props.row))
  copied.value = true
  setTimeout(() => (copied.value = false), 2000)
}

// Release a hold from the band that shows it (stoat#245): the hold is the repository's session limit at zero (stoat#197), and a
// release restores the limit it replaced. The pushed status carries the change back.
const held = computed(() => props.limit?.limit === 0)
const heldText = computed(() => (props.limit && held.value ? holdLine(props.limit, new Date(now.value)) : null))

async function release(): Promise<void> {
  if (!props.repository) return
  const sent = await setSessionLimit({ repository: props.repository, release: true, by: currentActor() })
  if (!sent.ok) ElMessage.error(`The release did not land: ${sent.reason}`)
}

// Start (stoat#245): the server launches `stoat run-plan` for this repository on its own machine. The dialog shows exactly the
// command it will run, from the repository's settings (or the last runner registered for it here), and lets the person change
// the checkout, the launcher, the slots and the agent args before confirming. The runner's start-up lines show until it registers.
const startOpen = ref(false)
const preview = ref<RunnerStartPreview | null>(null)
const previewError = ref<string | null>(null)
const draft = ref({ checkout: '', launcher: 'claude', parallel: 2, agentArgs: '' })
const starting = ref(false)
const startRefusals = ref<string[]>([])
const started = ref<RunnerStartView | null>(null)
let previewTimer: ReturnType<typeof setTimeout> | null = null
let pollTimer: ReturnType<typeof setTimeout> | null = null

const startText = computed(() => startLine(started.value))
const canStart = computed(() => !!preview.value && preview.value.refusals.length === 0 && !starting.value && !startStillComingUp(started.value))

async function openStart(): Promise<void> {
  if (!props.repository) return
  startOpen.value = true
  startRefusals.value = []
  const answer = await fetchRunnerStart(props.plan, props.repository)
  if (!answer.ok) {
    preview.value = null
    previewError.value = answer.reason
    return
  }
  previewError.value = null
  preview.value = answer.preview
  const settings = answer.preview.settings
  draft.value = { checkout: settings.checkout ?? '', launcher: settings.launcher, parallel: settings.parallel, agentArgs: settings.agentArgs ?? '' }
  if (answer.preview.latest) follow(answer.preview.latest)
}

async function refreshPreview(): Promise<void> {
  if (!props.repository || !startOpen.value) return
  const answer = await fetchRunnerStart(props.plan, props.repository, { ...draft.value })
  if (answer.ok) {
    preview.value = answer.preview
    previewError.value = null
  } else {
    previewError.value = answer.reason
  }
}

watch(draft, () => {
  if (!startOpen.value || !preview.value) return
  if (previewTimer) clearTimeout(previewTimer)
  previewTimer = setTimeout(() => void refreshPreview(), 300)
}, { deep: true })

async function confirmStart(): Promise<void> {
  if (!props.repository || !canStart.value) return
  starting.value = true
  const answer = await startRunner(props.plan, props.repository, { ...draft.value, parallel: Number(draft.value.parallel) }, currentActor())
  starting.value = false
  if (!answer.ok) {
    startRefusals.value = answer.reasons
    return
  }
  startRefusals.value = []
  if (answer.started) follow(answer.started)
}

/** Show a started runner's log, polled until it registers (the row then turns live) or its process exits. */
function follow(view: RunnerStartView): void {
  started.value = view
  if (pollTimer) clearTimeout(pollTimer)
  if (!startStillComingUp(view) || !props.repository) return
  const repository = props.repository
  pollTimer = setTimeout(async () => {
    const next = await fetchRunnerStartLog(props.plan, repository)
    if (next) follow(next)
  }, 1500)
}

onScopeDispose(() => {
  if (previewTimer) clearTimeout(previewTimer)
  if (pollTimer) clearTimeout(pollTimer)
})
</script>

<template>
  <div class="bm-band-head" data-test="band-head" :data-repository="repository ?? ''">
    <RepoIcon :repository="repository" :size="16" />
    <strong class="bm-band-name" :title="repository ?? 'Cards that name no repository: gates, slices, publishes no repository claims'">{{ bandName(repository) }}</strong>
    <span class="bm-band-count" data-test="band-done">{{ done }}/{{ total }} done</span>

    <span v-if="borrowedOnly" class="bm-muted">other plans' cards</span>
    <template v-else-if="row">
      <span
        class="bm-band-state"
        :class="`is-${row.state}`"
        data-test="band-state"
        :title="row.detail"
      >{{ rowStateWord(row.state) }}</span>
      <template v-if="live">
        <span class="bm-muted" :title="row.runner!.projectDir">
          on {{ row.runner!.host }}<template v-if="row.runner!.parallel">, parallel {{ row.runner!.parallel }}</template>
        </span>
        <span v-if="runnerState === 'paused' && runner?.paused" class="bm-muted" data-test="band-paused-by">
          paused by {{ runner.paused.by }} {{ formatRelative(runner.paused.at, now) }}
        </span>
        <span v-if="pending" class="bm-muted">{{ pending.kind }} sent…</span>
        <button v-if="runnerState === 'paused'" type="button" data-test="row-start" :disabled="pending !== null" @click="emit('command', 'start', row.runner!.runnerId)">Start</button>
        <button
          v-else-if="runnerState !== 'stopping' && runnerState !== 'stopped'"
          type="button"
          data-test="row-pause"
          :disabled="pending !== null"
          title="No new claims; agents already out there finish"
          @click="emit('command', 'pause', row.runner!.runnerId)"
        >Pause</button>
      </template>
      <template v-else-if="noRunner">
        <button
          v-if="repository"
          type="button"
          class="bm-band-start"
          data-test="row-launch"
          :title="`Start a runner for ${repository} on the Stoat server's machine: you see the command and its settings first`"
          @click="openStart"
        >Start…</button>
        <button type="button" data-test="row-command" :title="rowCommand(plan, row)" @click="copyCommand">
          {{ copied ? 'copied' : 'copy start command' }}
        </button>
        <span v-if="startText" class="bm-muted bm-band-starting" data-test="band-starting" :title="started?.log">{{ startText }}</span>
      </template>
      <span v-if="row.duplicates?.length" class="bm-band-duplicate" data-test="runner-duplicate">two runners on one checkout: {{ row.duplicates.join(', ') }}</span>
      <span v-if="callouts" class="bm-band-callouts" data-test="band-callouts" title="What the runner waits on a person for, above the board">⚠ {{ callouts }}</span>
    </template>

    <!-- One toggle that says CI's state and switches it (stoat#238): "CI on" beside "turn off" said it twice. -->
    <button
      v-if="repository && row"
      type="button"
      class="bm-ci-toggle"
      :class="{ 'is-off': !!row.ciOff }"
      :aria-pressed="!row.ciOff"
      data-test="row-ci"
      :title="row.ciOff
        ? `${row.ciOff.sentence} Click to turn CI back on: agents watch it and merge-on-green waits for green again.`
        : 'CI is on: agents watch it and merge-on-green waits for green. Click to turn it off on purpose: nothing waits for checks, agents prove changes locally, and only merge-on-green cards merge without them.'"
      @click="emit('ci', repository, !row.ciOff)"
    >{{ row.ciOff ? '◯ CI off' : '● CI on' }}</button>

    <template v-if="repository && !borrowedOnly">
      <span v-if="limit && held" class="bm-band-held" data-test="band-held" :title="limit.sentence">{{ heldText }}</span>
      <span v-else-if="limit" class="bm-muted" data-test="band-limit" :title="limit.sentence">limit {{ limit.limit }} · {{ limit.inUse }} in use</span>
      <button
        v-if="held"
        type="button"
        data-test="row-release"
        :title="`Release ${repository}: new work may start again${limit?.previous ? `, up to its limit of ${limit.previous}` : ''}`"
        @click="release"
      >Release</button>
      <button
        v-else
        type="button"
        data-test="row-hold"
        :title="`Stop new work in ${repository}, on every plan, until someone releases it. Work already running carries on.`"
        @click="emit('hold', repository)"
      >Hold</button>
    </template>

    <el-dialog
      v-if="repository"
      v-model="startOpen"
      :title="`Start a runner for ${repository}`"
      width="640px"
      append-to-body
      data-test="start-dialog"
    >
      <p v-if="previewError" class="bm-start-error" data-test="start-error">{{ previewError }}</p>
      <template v-if="preview">
        <p class="bm-start-note">
          Stoat runs this on its own machine, detached, with the permission posture below: the agents it launches act without asking.
          <template v-if="preview.settings.source === 'repository'">These are {{ repository }}'s settings on this machine.</template>
          <template v-else-if="preview.settings.source === 'last-runner'">These are from the last runner registered for {{ repository }} here.</template>
          <template v-else-if="preview.settings.source === 'none'">Nothing is known yet: name a checkout.</template>
        </p>
        <label class="bm-start-field">
          <span>Checkout</span>
          <input v-model="draft.checkout" type="text" data-test="start-checkout" :placeholder="`/path/to/a/checkout/of/${repository}`" />
        </label>
        <label class="bm-start-field">
          <span>Launcher</span>
          <select v-model="draft.launcher" data-test="start-launcher">
            <option v-for="name in preview.launchers" :key="name" :value="name">{{ name }}</option>
          </select>
        </label>
        <label class="bm-start-field">
          <span>Parallel</span>
          <input v-model.number="draft.parallel" type="number" min="1" data-test="start-parallel" />
        </label>
        <label class="bm-start-field">
          <span>Agent args</span>
          <input v-model="draft.agentArgs" type="text" data-test="start-agent-args" placeholder="--dangerously-skip-permissions" />
        </label>
        <p class="bm-start-label">The command it will run</p>
        <pre class="bm-start-command" data-test="start-command">{{ preview.command }}</pre>
        <ul v-if="preview.refusals.length || startRefusals.length" class="bm-start-refusals" data-test="start-refusals">
          <li v-for="reason in [...preview.refusals, ...startRefusals.filter((r) => !preview!.refusals.includes(r))]" :key="reason">{{ reason }}</li>
        </ul>
      </template>
      <template v-if="started">
        <p class="bm-start-label">
          <template v-if="started.registered">Registered: the runner's band takes it from here.</template>
          <template v-else-if="started.exited">The runner exited before it registered.</template>
          <template v-else>Starting (pid {{ started.pid }})…</template>
          <span class="bm-muted"> {{ started.log }}</span>
        </p>
        <pre class="bm-start-log" data-test="start-log">{{ started.lines.join('\n') || '(nothing written yet)' }}</pre>
      </template>
      <template #footer>
        <button type="button" data-test="start-cancel" @click="startOpen = false">{{ started ? 'Close' : 'Cancel' }}</button>
        <button type="button" class="bm-start-confirm" data-test="start-confirm" :disabled="!canStart" @click="confirmStart">
          {{ starting ? 'Starting…' : 'Start the runner' }}
        </button>
      </template>
    </el-dialog>

    <span v-if="!borrowedOnly" class="bm-band-ready" data-test="band-ready">
      {{ ready }} ready<template v-if="approvals.approvable.length"> · {{ approvals.approvable.length }} need a go-ahead</template>
    </span>
    <button
      v-if="approvals.approvable.length > 0"
      type="button"
      class="bm-band-approve"
      data-test="band-approve"
      :title="`Give the agent loop the go-ahead on ${approvals.approvable.join(', ')}`"
      @click="emit('approve', approvals.approvable)"
    >{{ bandApproveLabel(approvals.approvable.length, repository) }}</button>
    <button
      v-if="approvals.approved.length > 0"
      type="button"
      class="bm-band-withdraw"
      data-test="band-withdraw"
      :title="`Take the go-ahead back from ${approvals.approved.join(', ')}`"
      @click="emit('withdraw', approvals.approved)"
    >withdraw all {{ approvals.approved.length }}</button>
  </div>
</template>

<style scoped>
.bm-band-head {
  display: flex;
  align-items: center;
  gap: 8px;
  width: max-content;
  max-width: calc(100vw - 72px);
  overflow-x: auto;
  white-space: nowrap;
  font-size: 12px;
}

.bm-band-name {
  font-size: 13px;
}

.bm-band-count,
.bm-muted {
  color: var(--stoat-neutral-500);
}

.bm-band-state {
  font-weight: 600;
}

.bm-band-state.is-running { color: var(--bm-state-running); }
.bm-band-state.is-no-runner,
.bm-band-state.is-runner-gone { color: var(--bm-state-failed); }

.bm-band-duplicate,
.bm-band-held {
  color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-band-callouts {
  color: var(--bm-state-retrying);
  font-weight: 600;
}

.bm-band-ready {
  color: var(--stoat-neutral-300);
}

.bm-band-head button {
  padding: 1px 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-300);
  font: inherit;
  cursor: pointer;
}

.bm-band-head button:hover:not(:disabled) {
  border-color: var(--stoat-accent-300);
  color: var(--stoat-accent-300);
}

.bm-band-head button.bm-band-start {
  border-color: var(--bm-state-running);
  color: var(--bm-state-running);
}

.bm-band-starting {
  max-width: 420px;
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-start-note,
.bm-start-label {
  margin: 0 0 8px;
  font-size: 13px;
}

.bm-start-field {
  display: grid;
  grid-template-columns: 90px 1fr;
  align-items: center;
  gap: 8px;
  margin-bottom: 6px;
  font-size: 13px;
}

.bm-start-field input,
.bm-start-field select {
  padding: 3px 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  color: inherit;
  font: inherit;
}

.bm-start-command,
.bm-start-log {
  margin: 0 0 8px;
  padding: 6px 8px;
  border-radius: 4px;
  background: var(--stoat-neutral-900, rgba(0, 0, 0, 0.3));
  font-size: 12px;
  white-space: pre-wrap;
  word-break: break-all;
}

.bm-start-log {
  max-height: 220px;
  overflow-y: auto;
}

.bm-start-refusals,
.bm-start-error {
  margin: 0 0 8px;
  color: var(--bm-state-failed);
  font-size: 13px;
}

.bm-start-confirm:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.bm-band-head button.bm-ci-toggle.is-off {
  border-color: var(--bm-state-running);
  color: var(--bm-state-running);
}
</style>
