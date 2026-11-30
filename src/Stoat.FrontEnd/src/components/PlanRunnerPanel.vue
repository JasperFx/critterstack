<script setup lang="ts">
import { computed } from 'vue'
import { behindLine, startCommand, type PlanRunner, type PlanRunnerCommandKind } from '@/lib/planRunners'
import { formatRelative, useNow } from '@/composables/time'
import ResumeCommand from '@/components/ResumeCommand.vue'

/**
 * A plan's resident runner, and a person's controls for it (stoat#102): Start / Pause / Resume,
 * what it is running, and what it is waiting on a person for. A plan with none — or with one that has
 * gone — says how to start one; the launch itself is a repository band's Start (stoat#245), which knows
 * the checkout.
 */
const props = withDefaults(defineProps<{ plan: string; runner: PlanRunner | null; collapsed?: boolean }>(), { collapsed: undefined })
/** `answer`: a person wants to answer a node's question in the chat (stoat#141). `toggle`: fold or open it (stoat#207). */
const emit = defineEmits<{ command: [kind: PlanRunnerCommandKind, node?: string]; answer: [node: string]; toggle: [] }>()
const now = useNow()

const live = computed(() => props.runner !== null && props.runner.connected)

/** Only a panel told whether it is collapsed can fold; a calling runner's stands open. What the run waits on a person for is never folded. */
const collapsible = computed(() => props.collapsed !== undefined)

/**
 * A runner whose stream is closed, in the registry's words (stoat#112): gone (its process exited on
 * Stoat's box), disconnected (quiet past the reconnect grace), or still inside the grace and maybe
 * reconnecting, which is no reason to tell anyone to start another.
 */
const offlineLabel = computed(() => {
  if (!props.runner) return 'no runner'
  if (props.runner.state === 'gone') return 'runner gone'
  if (props.runner.state === 'disconnected') return 'runner disconnected'
  return 'reconnecting…'
})

const reconnecting = computed(() => offlineLabel.value === 'reconnecting…')

const stateLabel = computed(() => {
  if (!props.runner) return ''
  if (!props.runner.connected) return 'not connected'
  return props.runner.state
})

/** The newest command not yet acknowledged, so a press is seen to have been heard. */
const pending = computed(() => props.runner?.commands.find((c) => c.state === 'queued' || c.state === 'sent') ?? null)
</script>

<template>
  <div class="bm-runner" :class="{ 'is-live': live }">
    <template v-if="live && runner">
      <button v-if="collapsible" type="button" class="bm-runner-toggle" data-test="runners-toggle" :aria-expanded="!collapsed" :title="collapsed ? 'Show this runner' : 'Fold this runner to one line'" @click="emit('toggle')">
        <span aria-hidden="true">{{ collapsed ? '▸' : '▾' }}</span>
      </button>
      <span class="bm-runner-state" :class="`is-${runner.state}`">{{ stateLabel }}</span>
      <template v-if="!collapsed">
        <span class="bm-runner-where" :title="`${runner.host} · pid ${runner.pid}`">
          {{ runner.projectDir }}<span v-if="runner.running.length"> · running {{ runner.running.join(', ') }}</span>
        </span>
        <!-- stoat#176: who is holding the plan's ready nodes back, and how full the runner is. -->
        <span v-if="runner.state === 'paused' && runner.paused" class="bm-runner-paused-by" data-testid="runner-paused-by">
          paused by {{ runner.paused.by }} {{ formatRelative(runner.paused.at, now) }}
        </span>
        <span v-if="runner.parallel" class="bm-runner-slots" data-testid="runner-slots" title="Agents running, of its --parallel">
          {{ runner.running.length }}/{{ runner.parallel }} slots
        </span>
      </template>
      <span v-if="pending" class="bm-runner-pending">{{ pending.kind }} sent…</span>
      <!-- stoat#144: paused by the account's usage limit, not by a person; it resumes itself. -->
      <span v-if="runner.state === 'limited' && runner.detail" class="bm-runner-limited" data-testid="runner-limited">{{ runner.detail }}</span>
      <span v-if="behindLine(runner)" class="bm-runner-behind" title="The plan's base has moved; merging it in would not conflict. Catching up is a person's call.">
        {{ behindLine(runner) }}
      </span>
      <button
        v-if="runner.state === 'paused'"
        type="button"
        class="bm-runner-button is-start"
        :disabled="pending !== null"
        @click="emit('command', 'start')"
      >
        Start
      </button>
      <button
        v-else-if="runner.state !== 'stopping' && runner.state !== 'stopped'"
        type="button"
        class="bm-runner-button"
        :disabled="pending !== null"
        title="No new claims; agents already out there finish"
        @click="emit('command', 'pause')"
      >
        Pause
      </button>
      <!-- What the run waits on a person for, each with the way back into its agent (stoat#113). -->
      <ul v-if="runner.callouts.length" class="bm-runner-callouts">
        <li
          v-for="callout in runner.callouts"
          :key="`${callout.kind}/${callout.node ?? ''}`"
          class="bm-runner-callout"
          :class="{ 'is-question': callout.kind === 'question' }"
        >
          <span class="bm-runner-callout-kind">{{ callout.kind === 'question' && callout.asked ? 'asked' : callout.kind }}</span>
          <span v-if="callout.node" class="bm-runner-callout-node">{{ callout.node }}</span>
          <!-- A question is the agent's own words (stoat#115): kept whole and readable, never cut to one line. -->
          <span v-if="callout.kind !== 'question'" class="bm-runner-callout-detail" :title="callout.detail">{{ callout.detail }}</span>
          <ResumeCommand v-if="callout.resume" :resume="callout.resume" />
          <!-- stoat#141: answer in Stoat; the runner resumes the agent's session with it. -->
          <button
            v-if="callout.kind === 'question' && callout.node"
            type="button"
            class="bm-runner-answer"
            data-testid="runner-answer"
            title="Answer the agent: the runner resumes its session with your answer"
            @click="emit('answer', callout.node)"
          >
            answer…
          </button>
          <button
            v-if="callout.kind === 'question' && callout.node"
            type="button"
            class="bm-runner-dismiss"
            :disabled="pending !== null"
            :title="callout.asked
              ? 'Answered, or needs no answer: the runner may launch this node again'
              : 'Clear these closing words from the list'"
            @click="emit('command', 'dismiss-question', callout.node)"
          >
            dismiss
          </button>
          <blockquote v-if="callout.kind === 'question'" class="bm-runner-question">{{ callout.detail }}</blockquote>
        </li>
      </ul>
    </template>
    <template v-else>
      <span class="bm-runner-state is-none">{{ offlineLabel }}</span>
      <span class="bm-runner-hint">
        <template v-if="runner">last seen {{ formatRelative(runner.lastSeenAt, now) }} at {{ runner.projectDir }}. </template>
        <template v-if="!reconnecting">Start one in the plan's checkout: <code>{{ startCommand(plan) }}</code></template>
      </span>
    </template>
  </div>
</template>

<style scoped>
.bm-runner {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0 0 10px;
  padding: 6px 10px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 6px;
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-runner-toggle {
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  color: inherit;
  cursor: pointer;
}

.bm-runner-toggle:hover {
  color: var(--stoat-accent-300);
}

.bm-runner-state {
  padding: 0 6px;
  border-radius: 4px;
  font-weight: 600;
  color: var(--stoat-neutral-300);
  background: var(--stoat-surface-soft);
}

.bm-runner-state.is-running {
  color: var(--bm-state-running);
}

.bm-runner-state.is-limited,
.bm-runner-state.is-paused,
.bm-runner-state.is-stopping {
  color: var(--bm-state-retrying);
}

.bm-runner-state.is-none {
  color: var(--stoat-neutral-500);
}

.bm-runner-where {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-runner-behind {
  color: var(--stoat-neutral-500);
}

.bm-runner-pending {
  color: var(--stoat-neutral-500);
  font-style: italic;
}

.bm-runner-limited {
  color: var(--bm-state-running);
}

.bm-runner-button {
  margin-left: auto;
  padding: 0 10px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 12px;
  line-height: 20px;
  color: var(--stoat-neutral-300);
  cursor: pointer;
}

.bm-runner-button.is-start {
  border-color: var(--bm-state-passed);
  color: var(--bm-state-passed);
}

.bm-runner-button:disabled {
  opacity: 0.5;
  cursor: default;
}

.bm-runner-callouts {
  flex-basis: 100%;
  /* A flex item's min-width is its content: without this a long resume command widens the panel. */
  min-width: 0;
  margin: 2px 0 0;
  padding: 0;
  list-style: none;
}

.bm-runner-callout {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
  padding: 2px 0;
}

.bm-runner-callout.is-question {
  flex-wrap: wrap;
}

.bm-runner-question {
  flex-basis: 100%;
  margin: 2px 0 4px;
  padding: 4px 8px;
  border-left: 2px solid var(--bm-state-retrying);
  max-height: 12em;
  overflow: auto;
  white-space: pre-wrap;
  color: var(--stoat-neutral-300);
}

.bm-runner-answer,
.bm-runner-dismiss {
  flex: none;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 18px;
  color: var(--stoat-neutral-400);
  cursor: pointer;
}

.bm-runner-dismiss:disabled {
  opacity: 0.5;
  cursor: default;
}

.bm-runner-callout-kind {
  flex: none;
  font-weight: 600;
  color: var(--bm-state-retrying);
}

.bm-runner-callout-node {
  flex: none;
  color: var(--stoat-neutral-300);
}

.bm-runner-callout-detail {
  flex: 1 1 8em;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-runner-callout :deep(.bm-resume) {
  flex: 0 1 auto;
  max-width: 60%;
}

.bm-runner-hint code {
  font-size: 11px;
  color: var(--stoat-neutral-300);
}
</style>
