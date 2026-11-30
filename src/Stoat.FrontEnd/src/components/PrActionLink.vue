<script setup lang="ts">
import { computed } from 'vue'
import type { LocalGate, PullRequest } from '@/stores/plans-store'
import { prAction } from '@/lib/prLine'

/**
 * An open pull request as the next action (stoat#195): a real link to GitHub, and whose move it is. A plain link in a new
 * tab, so it works the same from a card, a board row or a notification. Renders nothing without an open PR.
 */
const props = defineProps<{ prs?: PullRequest[] | null; merge?: string | null; compact?: boolean; gates?: LocalGate[] | null }>()

const action = computed(() => prAction(props.prs, props.merge, props.gates))
</script>

<template>
  <div v-if="action" class="bm-pr-action" :class="{ 'is-compact': compact }" data-test="pr-action">
    <a :href="action.href" target="_blank" rel="noopener" class="bm-pr-action-link" :title="`${action.label} on GitHub`">{{ action.label }} ↗</a>
    <span class="bm-pr-action-move" :class="action.tone ? `is-${action.tone}` : 'is-yours'">{{ action.move }}</span>
  </div>
</template>

<style scoped>
.bm-pr-action {
  align-items: center;
  display: flex;
  flex-shrink: 0;
  font-size: 11px;
  gap: 6px;
  height: 24px;
  min-width: 0;
  white-space: nowrap;
}

.bm-pr-action.is-compact {
  height: auto;
}

.bm-pr-action-link {
  background: var(--el-color-primary);
  border-radius: 4px;
  color: var(--el-color-white);
  flex-shrink: 0;
  font-weight: 600;
  padding: 3px 8px;
  text-decoration: none;
}

.bm-pr-action-link:hover {
  background: var(--el-color-primary-dark-2);
}

.bm-pr-action.is-compact .bm-pr-action-link {
  padding: 1px 6px;
}

.bm-pr-action-move {
  overflow: hidden;
  text-overflow: ellipsis;
}

.bm-pr-action-move.is-yours { font-weight: 600; }
.bm-pr-action-move.is-passed { color: var(--bm-state-passed); }
.bm-pr-action-move.is-failed { color: var(--bm-state-failed); }
.bm-pr-action-move.is-running { color: var(--bm-state-running); }
.bm-pr-action-move.is-muted { opacity: 0.7; }
</style>
