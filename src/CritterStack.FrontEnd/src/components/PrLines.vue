<script setup lang="ts">
import { computed } from 'vue'
import type { LocalGate, PullRequest } from '@/stores/plans-store'
import type { CiOff } from '@/lib/ciMode'
import { movePart, prLine, prLineText } from '@/lib/prLine'
import IndicatorTip from '@/components/IndicatorTip.vue'

/**
 * A node's pull requests, one line each: `⇄ #587  open · CI ✓ 6/6 · review: approved · your merge`. Each PR is said ONCE (critterstack#64:
 * a card said #6160 in an action badge, the merge order and this line): the open PR's line carries whose move it is, and the merge order
 * stands beneath it only when there is one. The number links to the PR in a new tab.
 *
 * `brief` is the plan's Table: the failing checks by name only, with the tests and the rest in the part's tip.
 */
const props = defineProps<{
  prs: PullRequest[]
  merge?: string | null
  gates?: LocalGate[] | null
  ciOff?: CiOff | null
  /** The server's merge order words, beneath the open PR's line (`after #790 (weasel-tfm): this depends on it`). */
  after?: string | null
  brief?: boolean
}>()

/** The card's height is arithmetic (PlanView's cardHeight), so it shows at most this many lines. */
const MAX_LINES = 3

const firstOpen = computed(() => props.prs.find((x) => x.state === 'open' || x.state === 'draft') ?? null)

const shown = computed(() =>
  props.prs.slice(0, MAX_LINES).map((pr) => {
    const parts = prLine(pr, new Date(), props.ciOff ?? null, props.brief)
    const move = pr === firstOpen.value ? movePart(pr, props.merge, props.gates) : null
    return { pr, parts: move ? [...parts, move] : parts, title: prLineText(pr, new Date(), props.ciOff ?? null) }
  }),
)
</script>

<template>
  <div v-for="line in shown" :key="line.pr.number" class="bm-pr-line" :title="brief ? undefined : line.title" data-test="pr-line">
    <a :href="line.pr.url" target="_blank" rel="noopener" class="bm-pr-number">⇄ #{{ line.pr.number }}</a>
    <template v-for="(part, index) in line.parts" :key="index">
      <span v-if="index > 0" class="bm-pr-dot">·</span>
      <IndicatorTip v-if="brief && part.title" :tip="part.title">
        <span class="bm-pr-part" :class="part.tone ? `is-${part.tone}` : undefined" data-test="pr-part">{{ part.text }}</span>
      </IndicatorTip>
      <span v-else class="bm-pr-part" :class="part.tone ? `is-${part.tone}` : undefined" :title="part.title" data-test="pr-part">{{ part.text }}</span>
    </template>
  </div>
  <div v-if="after && firstOpen" class="bm-pr-after" data-test="pr-after" :title="after">{{ after }}</div>
</template>

<style scoped>
.bm-pr-line {
  display: flex;
  align-items: baseline;
  gap: 4px;
  min-width: 0;
  overflow: hidden;
  white-space: nowrap;
  font-size: 11px;
  line-height: 11px;
}

.bm-pr-number {
  flex-shrink: 0;
  font-weight: 600;
}

.bm-pr-part {
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-pr-dot {
  opacity: 0.5;
}

/* What the merge should follow, beneath the PR it is about: amber, like the needs panel's line. */
.bm-pr-after {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: 11px;
  line-height: 11px;
  color: var(--bm-state-retrying);
}

.bm-pr-part.is-passed { color: var(--bm-state-passed); }
.bm-pr-part.is-failed { color: var(--bm-state-failed); }
.bm-pr-part.is-running { color: var(--bm-state-running); }
.bm-pr-part.is-muted { opacity: 0.7; }
</style>
