<script setup lang="ts">
import IndicatorTip from '@/components/IndicatorTip.vue'
import { currentShare, progressLine, segments, type Progress } from '@/lib/progress'

/**
 * A progress under its session (critterstack#51): a bar of done, running, failed and queued steps, the line naming the running step
 * and its count, and that step's own bar. What the reporter said, never a verdict.
 */
defineProps<{ progress: Progress[] }>()

function tip(item: Progress): string {
  const c = item.counts
  const parts = [`${c.done} done`, c.running ? `${c.running} running` : '', c.failed ? `${c.failed} failed` : '', c.skipped ? `${c.skipped} skipped` : '', c.queued ? `${c.queued} queued` : '']
  return `${item.name}${item.by ? ` (${item.by})` : ''}: ${parts.filter(Boolean).join(', ')} of ${c.total} steps${item.stalled ? '. Nothing reported for 30 minutes.' : ''}${item.message ? ` · ${item.message}` : ''}`
}
</script>

<template>
  <div class="bm-progress-list">
    <div v-for="item in progress" :key="item.id" class="bm-progress" :data-state="item.state" data-testid="session-progress">
      <IndicatorTip :tip="tip(item)">
        <span class="bm-progress-line" data-testid="progress-line">{{ progressLine(item) }}</span>
      </IndicatorTip>
      <span v-if="item.stalled" class="bm-progress-stalled" data-testid="progress-stalled">quiet</span>
      <div class="bm-progress-bar" role="img" :aria-label="tip(item)">
        <span
          v-for="segment in segments(item.counts)"
          :key="segment.state"
          class="bm-progress-segment"
          :data-segment="segment.state"
          :style="{ flexGrow: segment.share }"
        />
      </div>
      <div v-if="currentShare(item) !== null" class="bm-progress-inner" data-testid="progress-inner">
        <span :style="{ width: `${(currentShare(item) ?? 0) * 100}%` }" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.bm-progress-list {
  display: flex;
  flex-direction: column;
  gap: 6px;
  margin-top: 6px;
}

.bm-progress {
  display: grid;
  grid-template-columns: 1fr auto;
  gap: 3px 8px;
  font-size: 12px;
}

.bm-progress-line {
  color: var(--stoat-neutral-300);
}

.bm-progress-stalled {
  font-size: 11px;
  color: var(--bm-state-running);
}

.bm-progress-bar,
.bm-progress-inner {
  grid-column: 1 / -1;
  display: flex;
  height: 6px;
  border-radius: 3px;
  overflow: hidden;
  background: var(--stoat-surface-soft);
}

.bm-progress-inner {
  height: 3px;
}

.bm-progress-inner span {
  background: var(--bm-state-running);
}

.bm-progress-segment[data-segment='done'] {
  background: var(--bm-state-passed);
}

.bm-progress-segment[data-segment='running'] {
  background: var(--bm-state-running);
}

.bm-progress-segment[data-segment='failed'] {
  background: var(--bm-state-failed);
}

.bm-progress-segment[data-segment='queued'] {
  background: var(--stoat-neutral-700);
}
</style>
