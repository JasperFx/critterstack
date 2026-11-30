<script setup lang="ts">
import { ElMessage } from 'element-plus'
import type { SessionLimit } from '@/stores/plans-store'
import { currentActor } from '@/lib/actor'
import { setSessionLimit } from '@/lib/sessionLimits'
import { formatRelative, useNow } from '@/composables/time'

/** The session limits this page sits under, with one control to lift each (stoat#197). */
defineProps<{ limits: SessionLimit[] }>()
const emit = defineEmits<{ changed: [] }>()
const now = useNow()

const repositoryOf = (limit: SessionLimit): string | null => (limit.scope === 'machine' ? null : limit.scope)

async function lift(limit: SessionLimit): Promise<void> {
  const sent = await setSessionLimit({ repository: repositoryOf(limit), release: limit.limit === 0, limit: null, by: currentActor() })
  if (!sent.ok) ElMessage.error(`That did not land: ${sent.reason}`)
  emit('changed')
}
</script>

<template>
  <section class="bm-limits" aria-label="Session limits" data-test="session-limits">
    <div v-for="limit in limits" :key="limit.scope" class="bm-limit" :class="{ 'is-hold': limit.limit === 0 }" data-test="session-limit">
      <span>{{ limit.sentence }}</span>
      <span class="bm-muted">{{ formatRelative(limit.at, now) }} · {{ limit.inUse }} in use</span>
      <button type="button" data-test="limit-lift" @click="lift(limit)">{{ limit.limit === 0 ? 'Release' : 'Clear' }}</button>
    </div>
  </section>
</template>

<style scoped>
.bm-limits {
  font-size: 12px;
  margin: 0 0 10px;
}

.bm-limit {
  align-items: center;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 6px;
  display: flex;
  gap: 10px;
  padding: 4px 10px;
}

.bm-limit + .bm-limit {
  margin-top: 4px;
}

.bm-limit.is-hold {
  border-color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-limit button {
  margin-left: auto;
}
</style>
