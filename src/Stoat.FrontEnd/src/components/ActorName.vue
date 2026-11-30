<script setup lang="ts">
/**
 * "You": the name every control records, in the topbar so it is set once for the whole app (moved from the memories
 * screen in the docs walkthrough, 2026-10-27). critterstack has no sign-in; the name is what this browser says.
 */
import { onMounted } from 'vue'
import { actorName, currentActor, isAnonymous, setActorName } from '@/lib/actor'

onMounted(() => {
  const name = currentActor()
  actorName.value = isAnonymous(name) ? '' : name
})
</script>

<template>
  <label class="bm-actor" title="Who your go-aheads, answers, notes and edits are recorded as. critterstack has no sign-in: this is kept in this browser.">
    You
    <el-input
      :model-value="actorName"
      size="small"
      placeholder="your name"
      class="bm-actor-input"
      data-testid="actor-name"
      @update:model-value="(value: string) => setActorName(value)"
    />
  </label>
</template>

<style scoped>
.bm-actor {
  display: flex;
  align-items: center;
  gap: 6px;
  align-self: center;
  font-size: 12px;
  white-space: nowrap;
  color: var(--bm-menu-text);
}

.bm-actor-input {
  width: 96px;
}
</style>
