<script setup lang="ts">
/**
 * What a page shows until its first answer arrives (critterstack#74): never its empty state, which says the answer was empty. A page
 * shows its empty state only after an answer that really is.
 */
withDefaults(defineProps<{ what?: string }>(), { what: 'Loading…' })
</script>

<template>
  <div class="bm-page-loading" data-testid="page-loading" aria-busy="true" role="status">
    <span class="bm-page-loading-spinner" aria-hidden="true" />{{ what }}
  </div>
</template>

<style scoped>
.bm-page-loading {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 24px 0;
  font-size: 13px;
  color: var(--stoat-neutral-500);
}

.bm-page-loading-spinner {
  width: 12px;
  height: 12px;
  border: 2px solid var(--stoat-neutral-700);
  border-top-color: var(--stoat-accent, var(--el-color-primary));
  border-radius: 50%;
  animation: bm-page-loading-spin 0.8s linear infinite;
}

@keyframes bm-page-loading-spin {
  to {
    transform: rotate(360deg);
  }
}
</style>
