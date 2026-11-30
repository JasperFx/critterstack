<script setup lang="ts">
import { computed } from 'vue'
import { agentsOn } from '@/lib/planActivity'
import type { PlanStatus } from '@/stores/plans-store'

/**
 * Who is working a plan (stoat#72): each agent holding one of its nodes, by the name it claimed under, and the nodes it
 * holds. A claim is held while its holder renews the lease.
 */
const props = defineProps<{ status: Pick<PlanStatus, 'nodes'> }>()

const agents = computed(() => agentsOn(props.status))
</script>

<template>
  <div v-if="agents.length > 0" class="bm-plan-agents">
    <span
      v-for="agent in agents"
      :key="agent.agent"
      class="bm-plan-agent"
      :title="`${agent.agent} holds ${agent.nodes.join(', ')}`"
    >
      ⚑ {{ agent.agent }}
      <span class="bm-plan-agent-nodes">on {{ agent.nodes.join(', ') }}</span>
    </span>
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
}

.bm-plan-agent-nodes {
  color: var(--stoat-neutral-500);
}
</style>
