<script setup lang="ts">
import IndicatorTip from '@/components/IndicatorTip.vue'
import RepoIcon from '@/components/RepoIcon.vue'
import { bandName } from '@/lib/planBands'
import type { CiOff } from '@/lib/ciMode'

/**
 * One repository's band on the plan board: everything about that repository in one line over its cards. How much of
 * it is done and ready, and CI on or off (#224).
 */
defineProps<{
  plan: string
  repository: string | null
  done: number
  total: number
  ready: number
  /** Whether CI means anything here: the band has an issue or pr card. Without one there is no toggle. */
  ciApplies: boolean
  /** Set while the repository's CI is off on purpose, as the band's own cards carry it. */
  ciOff: CiOff | null
  /** Every card in the band belongs to another plan. */
  borrowedOnly: boolean
  /** How many of the repository's finished cards Done-off folded out of the graph (critterstack#13). */
  folded?: number
}>()
const emit = defineEmits<{
  ci: [repository: string, off: boolean]
}>()
</script>

<template>
  <div class="bm-band-head" data-test="band-head" :data-repository="repository ?? ''">
    <RepoIcon :repository="repository" :size="16" />
    <strong class="bm-band-name" :title="repository ?? 'Cards that name no repository: gates, slices, publishes no repository claims'">{{ bandName(repository) }}</strong>
    <IndicatorTip :tip="`${done} of this repository's ${total} cards are done`">
      <span class="bm-band-count" data-test="band-done">{{ done }}/{{ total }} done</span>
    </IndicatorTip>
    <IndicatorTip v-if="folded" tip="Done cards that feed no unfinished work, folded away while Done is off">
      <span class="bm-band-count" data-test="band-folded-done">· {{ folded }} folded</span>
    </IndicatorTip>

    <span v-if="borrowedOnly" class="bm-muted">other plans' cards</span>

    <!-- One toggle that says CI's state and switches it: "CI on" beside "turn off" said it twice. -->
    <IndicatorTip
      v-if="repository && ciApplies && !borrowedOnly"
      :tip="ciOff
        ? `${ciOff.sentence} Click to turn CI back on: merge-on-green waits for green again.`
        : 'CI is on: merge-on-green waits for green. Click to turn it off on purpose: nothing waits for checks, changes are proved locally, and only merge-on-green cards merge without them.'"
    >
      <button
        type="button"
        class="bm-press bm-ci-toggle"
        :class="{ 'is-off': !!ciOff }"
        :aria-pressed="!ciOff"
        data-test="row-ci"
        @click="emit('ci', repository, !ciOff)"
      >{{ ciOff ? '◯ CI off' : '● CI on' }}</button>
    </IndicatorTip>

    <IndicatorTip v-if="!borrowedOnly" :tip="`${ready} of its cards are ready: every dependency done, nothing holding them`">
      <span class="bm-band-ready" data-test="band-ready">{{ ready }} ready</span>
    </IndicatorTip>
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

.bm-band-ready {
  color: var(--stoat-neutral-300);
}

.bm-band-head button.bm-ci-toggle.is-off {
  border-color: var(--bm-state-running);
  color: var(--bm-state-running);
}
</style>
