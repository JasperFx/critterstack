<script setup lang="ts">
import { computed } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import ClaimSteps from '@/components/ClaimSteps.vue'
import NodeCardBody from '@/components/NodeCardBody.vue'
import ResumeCommand from '@/components/ResumeCommand.vue'
import type { BoardCard } from '@/lib/agentBoard'
import { currentActor } from '@/lib/actor'
import { liveProgress } from '@/lib/cardProgress'
import { shownStatus } from '@/lib/cardMotion'
import { opensZoom } from '@/lib/nodeDetail'
import { sendPlanRunnerCommand } from '@/lib/planRunners'
import { useRunsStore } from '@/stores/runs-store'

/**
 * One node an agent holds, on the Agents page and an agent's own page (stoat#275): the plan board's card body over the plans
 * store's own `NodeStatus`, and under it the worker strip, what the runner and the session probe say about the agent on it.
 *
 * Read-mostly: `? answer` opens the chat, a resume command is copied, and a connected runner's own worker can be restarted
 * with the plan page's confirm and its `restart-node` command (decision 4). Nothing else here changes anything.
 * Until the plan's status is in the store the claim reads as the roster's one line, as it always did.
 */
const props = withDefaults(defineProps<{
  card: BoardCard
  /** Say the claiming agent's own name on the fallback line (a claim no session correlates). */
  showAgent?: boolean
  /** Link the agent page from the strip; off on that agent's own page. */
  sessionLink?: boolean
}>(), { showAgent: false, sessionLink: true })

const emit = defineEmits<{ zoom: [plan: string, node: string]; answer: [plan: string, node: string]; changed: [] }>()

const runs = useRunsStore()
const progress = computed(() => (props.card.status ? liveProgress(props.card.status, runs.runById) : null))
const strip = computed(() => props.card.strip)

function zoom(event: { target: unknown }): void {
  if (opensZoom(event.target)) emit('zoom', props.card.plan, props.card.node)
}

function shortId(id: string): string {
  return id.length > 12 ? `${id.slice(0, 8)}…` : id
}

async function restart(): Promise<void> {
  const runnerId = props.card.runnerId
  if (!runnerId) return
  try {
    await ElMessageBox.confirm(
      `The agent working '${props.card.node}' is stopped, its claim released, and the node launched again from a fresh attempt. Its worktree stays.`,
      'Restart this node?',
      { confirmButtonText: 'Restart', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  const sent = await sendPlanRunnerCommand(runnerId, 'restart-node', props.card.node, currentActor())
  if (!sent.ok) ElMessage.error(`The runner did not take it: ${sent.reason}`)
  emit('changed')
}
</script>

<template>
  <div
    v-if="card.status"
    class="bm-node bm-agent-card"
    :data-status="shownStatus(card.status)"
    :data-stance="card.status.stance ?? undefined"
    :data-node-id="card.node"
    :data-plan="card.plan"
    :data-attention="card.attention || undefined"
    :style="{ '--plan-color': card.status.color }"
    @click="zoom"
  >
    <NodeCardBody :node="card.status" :progress="progress" @answer="emit('answer', card.plan, card.node)">
      <template #controls>
        <div class="bm-worker-strip" data-testid="worker-strip">
          <div class="bm-strip-plan">{{ card.plan }} / {{ card.node }}</div>
          <div v-if="strip.kind || strip.attempt || strip.olderRunner || strip.step" class="bm-strip-line">
            <span v-if="strip.kind" class="bm-strip-kind" data-testid="strip-kind">{{ strip.kind }}</span>
            <span v-if="strip.attempt" data-testid="strip-attempt">{{ strip.attempt }}</span>
            <span
              v-else-if="strip.olderRunner"
              class="bm-strip-muted"
              data-testid="strip-older-runner"
              title="This runner predates its workers report (stoat#271): its node is placed by the plan's claim, and it says no attempt"
            >an older runner: no attempt count</span>
            <span v-if="strip.step" data-testid="strip-step" title="counted from the running step's own start">{{ strip.step.text }}</span>
            <span v-if="strip.step?.detail" class="bm-strip-muted" data-testid="strip-step-detail">{{ strip.step.detail }}</span>
          </div>
          <div v-if="strip.model || strip.running || strip.active || strip.quiet || strip.lease" class="bm-strip-line">
            <span v-if="strip.model">{{ strip.model }}</span>
            <span v-if="strip.running" title="since the runner started this agent">{{ strip.running }}</span>
            <span v-if="strip.active" data-testid="strip-active">{{ strip.active }}</span>
            <span
              v-if="strip.quiet"
              class="bm-strip-quiet"
              data-testid="strip-quiet"
              title="No tool call for this long. A label only: whether the agent is there is the session probe's word, on the claim"
            >{{ strip.quiet }}</span>
            <span v-if="strip.lease" class="bm-strip-muted">{{ strip.lease }}</span>
          </div>
          <ClaimSteps v-if="card.claim?.steps?.length" :steps="card.claim.steps" compact />
          <div v-if="(strip.session && sessionLink) || strip.resume || strip.restart" class="bm-strip-line">
            <router-link
              v-if="strip.session && sessionLink"
              class="bm-strip-session"
              :to="{ name: 'agent', params: { sessionId: strip.session } }"
              :title="strip.log ? `log: ${strip.log}` : `session ${strip.session}`"
            >session {{ shortId(strip.session) }} ↗</router-link>
            <ResumeCommand v-if="strip.resume" :resume="strip.resume" compact data-testid="strip-resume" />
            <button
              v-if="strip.restart"
              type="button"
              class="bm-strip-restart"
              data-testid="strip-restart"
              title="Stop this node's agent, release its claim and launch it again"
              @click="restart"
            >↻ restart</button>
          </div>
        </div>
      </template>
    </NodeCardBody>
  </div>

  <!-- The plan's status is not in the store yet: the roster's own line, until it is. -->
  <div v-else class="bm-agent-claim" :data-node-id="card.node">
    ⚑
    <router-link :to="{ name: 'plan', params: { slug: card.plan } }" class="bm-agent-claim-node">
      {{ card.plan }}/{{ card.node }}
    </router-link>
    <span v-if="card.claim" class="bm-claim-health" :class="`is-${card.claim.health}`" :title="card.claim.reason ?? ''">{{ card.claim.health }}</span>
    <span v-if="showAgent && card.claim" class="bm-agent-note">{{ card.claim.agent }}</span>
    <span v-if="card.claim?.note" class="bm-agent-note" :title="card.claim.note">{{ card.claim.note }}</span>
    <span
      v-if="card.claim?.run"
      class="bm-agent-note"
      data-testid="claim-run"
      :title="`the latest run tagged ${card.plan}/${card.node}`"
    >run {{ card.claim.run.verdict }}</span>
    <ClaimSteps v-if="card.claim?.steps?.length" :steps="card.claim.steps" compact />
    <ResumeCommand v-if="strip.resume" :resume="strip.resume" compact data-testid="strip-resume" />
  </div>
</template>

<style scoped>
.bm-agent-card {
  position: relative;
  box-sizing: border-box;
  cursor: zoom-in;
  border: 1px solid var(--stoat-neutral-800);
  border-left: 4px solid var(--plan-color, var(--stoat-neutral-800));
  border-radius: 6px;
  background: var(--stoat-surface);
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.bm-agent-card[data-attention='true'] {
  border-color: var(--bm-state-retrying);
  border-left-color: var(--plan-color, var(--bm-state-retrying));
}

.bm-worker-strip {
  margin-top: 4px;
  padding-top: 4px;
  border-top: 1px dashed var(--stoat-neutral-800);
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-size: 11px;
  color: var(--stoat-neutral-400);
  cursor: default;
}

.bm-strip-plan {
  font-size: 10px;
  color: var(--stoat-neutral-500);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

.bm-strip-line {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.bm-strip-kind {
  color: var(--bm-state-retrying);
  font-weight: 600;
}

.bm-strip-muted {
  color: var(--stoat-neutral-500);
}

.bm-strip-quiet {
  color: var(--bm-state-retrying);
}

.bm-strip-session {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-strip-restart {
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 16px;
  color: var(--stoat-neutral-300);
  cursor: pointer;
}

.bm-strip-restart:hover {
  border-color: var(--bm-state-retrying);
  color: var(--bm-state-retrying);
}

.bm-agent-claim {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-top: 6px;
  font-size: 12px;
  color: var(--bm-link);
}

.bm-agent-claim-node {
  color: var(--bm-link);
  text-decoration: none;
  font-weight: 600;
}

.bm-agent-note {
  color: var(--stoat-neutral-400);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  max-width: 420px;
}

.bm-claim-health {
  padding: 0 4px;
  border-radius: 3px;
  font-size: 10px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.02em;
}

.bm-claim-health.is-held { color: var(--bm-state-passed); background: var(--bm-state-passed-bg); }
.bm-claim-health.is-stalled { color: var(--bm-state-retrying); background: var(--bm-state-retrying-bg); }
.bm-claim-health.is-orphaned { color: var(--bm-state-failed); background: var(--bm-state-failed-bg); }
.bm-claim-health.is-unknown,
.bm-claim-health.is-unlinked { color: var(--stoat-neutral-500); background: rgba(147, 151, 171, 0.12); }
</style>
