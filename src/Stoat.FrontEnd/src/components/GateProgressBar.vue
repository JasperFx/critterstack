<script setup lang="ts">
import { computed } from 'vue'
import { describeProgress, describeSplit, elapsedMs, progressPercent, shortDuration, type GateProgress } from '@/lib/gateProgress'

/**
 * One in-flight Bobcat run's bar (stoat#157): finished of total, coloured by the verdict split when the
 * publisher sends one (bobcat#767), the split and the busy workers in words, and how long it has been
 * going. `now` is the page's clock, so the elapsed count moves between heartbeats; the bar itself moves
 * with every run_progress the SignalR relay folds into the run store.
 */
const props = defineProps<{ progress: GateProgress; now?: number }>()

const percent = computed(() => progressPercent(props.progress))

/** Each coloured part as a share of the total: the split when known, else the whole done count in neutral. */
const segments = computed(() => {
  const { total, done, passed, failed } = props.progress
  if (!total) return []
  const share = (n: number) => `${Math.min(100, Math.round((n / total) * 100))}%`
  if (passed === null && failed === null) return [{ kind: 'done', width: share(done) }]
  const green = passed ?? 0
  const red = failed ?? 0
  const rest = Math.max(0, done - green - red)
  return [
    { kind: 'passed', width: share(green) },
    { kind: 'failed', width: share(red) },
    { kind: 'done', width: share(rest) },
  ].filter((s) => s.width !== '0%')
})

const split = computed(() => describeSplit(props.progress))
const elapsed = computed(() => {
  const ms = elapsedMs(props.progress, props.now ?? Date.now())
  return ms === null ? null : shortDuration(ms)
})
</script>

<template>
  <div class="bm-gate-bar" data-testid="gate-progress" :class="{ 'is-indeterminate': percent === null }">
    <div class="bm-gate-bar-track" role="progressbar" :aria-valuenow="percent ?? undefined" aria-valuemin="0" aria-valuemax="100">
      <span v-for="segment in segments" :key="segment.kind" :class="`is-${segment.kind}`" :style="{ width: segment.width }" />
    </div>
    <div class="bm-gate-bar-words">
      <span class="bm-gate-bar-count" :class="{ 'is-stalled': progress.stalled > 0 }">{{ describeProgress(progress) }}</span>
      <span v-if="split" class="bm-gate-bar-split" data-testid="gate-progress-split">{{ split }}</span>
      <span v-if="elapsed" class="bm-gate-bar-elapsed" data-testid="gate-progress-elapsed">{{ elapsed }} elapsed</span>
    </div>
  </div>
</template>

<style scoped>
.bm-gate-bar {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.bm-gate-bar-track {
  display: flex;
  height: 6px;
  border-radius: 3px;
  background: var(--stoat-neutral-800);
  overflow: hidden;
}

.bm-gate-bar-track > span {
  display: block;
  height: 100%;
  transition: width 300ms ease-out;
}

.bm-gate-bar-track > .is-passed {
  background: var(--bm-state-passed);
}

.bm-gate-bar-track > .is-failed {
  background: var(--bm-state-failed);
}

.bm-gate-bar-track > .is-done {
  background: var(--bm-state-running);
}

/* No total yet: a moving band says "going", without claiming a share. */
.bm-gate-bar.is-indeterminate .bm-gate-bar-track {
  background: repeating-linear-gradient(90deg, var(--stoat-neutral-800) 0 12px, var(--bm-state-running) 12px 24px);
  background-size: 48px 100%;
  animation: bm-gate-bar-slide 1.2s linear infinite;
}

@keyframes bm-gate-bar-slide {
  from { background-position: 0 0; }
  to { background-position: 48px 0; }
}

.bm-gate-bar-words {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 10px;
  font-size: 12px;
  color: var(--stoat-neutral-300);
}

.bm-gate-bar-count {
  font-weight: 600;
  color: var(--bm-state-running);
}

.bm-gate-bar-count.is-stalled {
  color: var(--bm-state-retrying);
}

.bm-gate-bar-elapsed {
  margin-left: auto;
  color: var(--stoat-neutral-500);
}
</style>
