<script setup lang="ts">
import { computed } from 'vue'
import { agentsOn } from '@/lib/planActivity'
import type { PlanStatus } from '@/stores/plans-store'
import IndicatorTip from '@/components/IndicatorTip.vue'

/**
 * Who is working a plan: each agent holding one of its nodes, its health dot, and the
 * nodes it holds — linked to its agent page when the roster correlated a session. Unlinked claims
 * still show, by the name the agent gave, because "someone claimed this and we cannot see them"
 * is exactly the thing worth seeing.
 */
const props = defineProps<{ status: Pick<PlanStatus, 'nodes'> }>()

const agents = computed(() => agentsOn(props.status))

const HEALTH_WORDS: Record<string, string> = {
  held: 'working — its session is running',
  stalled: 'stalled — its session is alive but idle',
  orphaned: 'orphaned — its session is gone',
  unknown: 'unknown — its session cannot be seen',
  unlinked: 'unlinked — no session correlated to this claim',
}
</script>

<template>
  <div v-if="agents.length > 0" class="bm-plan-agents">
    <IndicatorTip
      v-for="agent in agents"
      :key="agent.sessionId ?? agent.agent"
      :tip="`${agent.agent}: ${HEALTH_WORDS[agent.health] ?? agent.health}, holding ${agent.nodes.join(', ')}`"
    >
      <component
        :is="agent.sessionId ? 'router-link' : 'span'"
        :to="agent.sessionId ? { name: 'agent', params: { sessionId: agent.sessionId } } : undefined"
        class="bm-plan-agent"
        :data-health="agent.health"
      >
        <span class="bm-health-dot" />
        {{ agent.agent }}
        <span class="bm-plan-agent-nodes">on {{ agent.nodes.join(', ') }}</span>
      </component>
    </IndicatorTip>
  </div>
</template>

<style scoped>
.bm-plan-agents {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.bm-plan-agent {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 2px 8px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 999px;
  font-size: 12px;
  color: var(--stoat-neutral-300);
  text-decoration: none;
}

a.bm-plan-agent:hover {
  border-color: var(--stoat-accent-600);
}

.bm-plan-agent-nodes {
  color: var(--stoat-neutral-500);
}

.bm-health-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: var(--stoat-neutral-600);
}

.bm-plan-agent[data-health='held'] .bm-health-dot {
  background: var(--bm-state-passed);
}

.bm-plan-agent[data-health='stalled'] .bm-health-dot {
  background: var(--bm-state-retrying);
}

.bm-plan-agent[data-health='orphaned'] .bm-health-dot {
  background: var(--bm-state-failed);
}
</style>
