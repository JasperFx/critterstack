<script setup lang="ts">
import { ElTooltip } from 'element-plus'

/**
 * What an indicator means, shown on hover and on keyboard focus (critterstack#48). A native `title` shows late, only on a steady
 * hover, and never on touch, so nobody saw it. One component for every indicator, so each page reads alike: wrap the indicator,
 * pass `tip`. The text also rides `data-tip`, which tests read without opening the popper.
 */
withDefaults(defineProps<{ tip: string; placement?: 'top' | 'bottom' | 'left' | 'right' }>(), { placement: 'top' })
</script>

<template>
  <ElTooltip :content="tip" :placement="placement" :show-after="120" :disabled="!tip" :persistent="false">
    <span class="bm-tip" tabindex="0" :data-tip="tip" :aria-label="tip"><slot /></span>
  </ElTooltip>
</template>

<style scoped>
.bm-tip {
  display: inline-flex;
  align-items: center;
  gap: inherit;
  outline: none;
}

.bm-tip:focus-visible {
  outline: 2px solid var(--stoat-accent);
  outline-offset: 2px;
  border-radius: 3px;
}
</style>
