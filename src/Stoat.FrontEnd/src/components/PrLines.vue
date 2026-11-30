<script setup lang="ts">
import { computed } from 'vue'
import type { FixBudget, LocalGate, PullRequest } from '@/stores/plans-store'
import type { CiOff } from '@/lib/planRunners'
import { prLine, prLineText } from '@/lib/prLine'
import PrActionLink from '@/components/PrActionLink.vue'

/**
 * An issue card's pull requests, one line each (stoat#130): `⇄ #587  open · CI ✓ 6/6 · review: approved`. The number
 * links to the PR in a new tab, so a person reviewing a column goes from a card to its PR in one click and sees which
 * are ready, red (with the failing check named, stoat#129) or conflicting (stoat#132) without opening GitHub.
 */
/** `fixBudget` (stoat#262) adds `rebase 1/5` or `fix 2/2` to the line of the PR it was spent on. */
const props = defineProps<{ prs: PullRequest[]; merge?: string | null; gates?: LocalGate[] | null; ciOff?: CiOff | null; fixBudget?: FixBudget | null }>()

/** The card's height is arithmetic (PlanView's cardHeight), so it shows at most this many lines. */
const MAX_LINES = 3

const shown = computed(() => props.prs.slice(0, MAX_LINES).map((pr) => ({ pr, parts: prLine(pr, new Date(), props.ciOff ?? null, props.fixBudget ?? null), title: prLineText(pr, new Date(), props.ciOff ?? null, props.fixBudget ?? null) })))
</script>

<template>
  <PrActionLink :prs="prs" :merge="merge" :gates="gates" />
  <div v-for="line in shown" :key="line.pr.number" class="bm-pr-line" :title="line.title" data-test="pr-line">
    <a :href="line.pr.url" target="_blank" rel="noopener" class="bm-pr-number">⇄ #{{ line.pr.number }}</a>
    <template v-for="(part, index) in line.parts" :key="index">
      <span v-if="index > 0" class="bm-pr-dot">·</span>
      <span class="bm-pr-part" :class="part.tone ? `is-${part.tone}` : undefined" :title="part.title">{{ part.text }}</span>
    </template>
  </div>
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

.bm-pr-part.is-passed { color: var(--bm-state-passed); }
.bm-pr-part.is-failed { color: var(--bm-state-failed); }
.bm-pr-part.is-running { color: var(--bm-state-running); }
.bm-pr-part.is-muted { opacity: 0.7; }
</style>
