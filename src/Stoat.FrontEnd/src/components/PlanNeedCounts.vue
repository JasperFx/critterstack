<script setup lang="ts">
import { computed } from 'vue'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { planNeedLine } from '@/lib/planNeedCounts'
import type { PlanStatus } from '@/stores/plans-store'

/**
 * What a plan needs from a person and whether it is stalled, on a Plans card or row (critterstack#49): `✋ merge 4 · ready for you 1 ·
 * ⨯ broken 2`, each opening the plan in the lens that shows those cards, and the stalled headline in the plan page's amber. Read only
 * from the plan's own status, so it cannot disagree with the plan page.
 */
const props = defineProps<{ slug: string; status: Pick<PlanStatus, 'needs' | 'nodes'>; compact?: boolean }>()

const line = computed(() => planNeedLine(props.status))
</script>

<template>
  <div v-if="line.counts.length > 0 || line.stalled" class="bm-plan-needs" :class="{ 'is-compact': compact }" data-testid="plan-needs">
    <IndicatorTip
      v-if="line.stalled"
      tip="Work is ready and nothing is running: the plan is stalled until someone acts on what follows"
    >
      <span class="bm-plan-stalled" data-testid="plan-stalled">{{ line.stalled }}</span>
    </IndicatorTip>
    <IndicatorTip v-for="count in line.counts" :key="count.label" :tip="count.tip">
      <router-link
        class="bm-plan-need-count"
        :class="`is-${count.lens}`"
        data-testid="plan-need-count"
        :to="{ name: 'plan', params: { slug }, query: { lens: count.lens } }"
      >{{ count.lens === 'you' ? '✋' : '⨯' }} {{ count.label }}</router-link>
    </IndicatorTip>
  </div>
</template>

<style scoped>
.bm-plan-needs {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px 10px;
  margin: 6px 0;
  font-size: 12px;
}

.bm-plan-needs.is-compact {
  margin: 0;
}

.bm-plan-stalled {
  color: var(--el-color-warning-dark-2, var(--el-color-warning));
  font-weight: 500;
}

.bm-plan-need-count {
  color: var(--stoat-neutral-300);
  text-decoration: none;
  white-space: nowrap;
}

.bm-plan-need-count.is-stuck {
  color: var(--bm-state-failed);
}

.bm-plan-need-count:hover {
  text-decoration: underline;
}
</style>
