<script setup lang="ts">
import { ref } from 'vue'
import type { PlanNeeds } from '@/stores/plans-store'
import PlanNeedLine from '@/components/PlanNeedLine.vue'

/**
 * The needs panel's one-line stand-in once the panel has scrolled away (stoat#206): the headline and each action with its count. An
 * action opens its items. The panel itself never sticks: `release-wave-1-1` has 12 items, which would take the board's room.
 */
defineProps<{ needs: PlanNeeds }>()
const emit = defineEmits<{ jump: [node: string] }>()

const open = ref<string | null>(null)

function jump(node: string): void {
  open.value = null
  emit('jump', node)
}
</script>

<template>
  <div class="bm-needs-bar" :class="{ 'is-stalled': needs.stalled }" data-test="plan-needs-bar" aria-label="What this plan needs from you">
    <span class="bm-needs-bar-headline">{{ needs.headline }}</span>
    <el-popover
      v-for="action in needs.actions"
      :key="action.kind"
      trigger="click"
      placement="bottom-start"
      :width="520"
      :visible="open === action.kind"
      @update:visible="(shown: boolean) => (open = shown ? action.kind : open === action.kind ? null : open)"
    >
      <template #reference>
        <button type="button" class="bm-needs-bar-action" data-test="needs-bar-action">
          {{ action.title }} <span class="bm-needs-bar-count">{{ action.count }}</span>
        </button>
      </template>
      <ul class="bm-needs-bar-items">
        <PlanNeedLine v-for="item in action.items" :key="item.label" :item="item" @jump="jump" />
      </ul>
      <span v-if="action.count > action.items.length" class="bm-needs-bar-more">and {{ action.count - action.items.length }} more</span>
    </el-popover>
  </div>
</template>

<style scoped>
/* Bleeds over .bm-main's padding, like the views switcher it stacks on. */
.bm-needs-bar {
  align-items: center;
  background: var(--stoat-ground);
  border-bottom: 1px solid var(--stoat-neutral-700);
  box-sizing: border-box;
  display: flex;
  font-size: 12px;
  gap: 12px;
  height: var(--bm-plan-bar-h);
  margin: 0 -20px;
  overflow-x: auto;
  padding: 0 20px;
  white-space: nowrap;
}

.bm-needs-bar.is-stalled {
  border-bottom-color: var(--el-color-warning);
}

.bm-needs-bar-headline {
  font-weight: 500;
}

.bm-needs-bar-action {
  background: var(--stoat-surface);
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  color: var(--stoat-neutral-200);
  cursor: pointer;
  flex: none;
  font: inherit;
  line-height: 20px;
  padding: 0 8px;
}

.bm-needs-bar-action:hover {
  border-color: var(--stoat-accent-500);
}

.bm-needs-bar-count {
  opacity: 0.7;
}

.bm-needs-bar-items {
  font-size: 12px;
  list-style: none;
  margin: 0;
  max-height: 320px;
  overflow-y: auto;
  padding: 0;
}

.bm-needs-bar-more {
  font-size: 12px;
  opacity: 0.7;
}
</style>
