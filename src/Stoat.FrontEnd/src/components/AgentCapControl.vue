<script setup lang="ts">
import { computed, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { currentActor } from '@/lib/actor'
import { capLabel } from '@/lib/agentCap'

// How many agents may hold claims on this plan at once (stoat#181). A person's control: there is no MCP twin.
const props = defineProps<{
  slug: string
  cap: { cap: number; inUse: number; holders: { node: string; agent: string }[]; full: boolean } | null
}>()
const emit = defineEmits<{ changed: [] }>()

const editing = ref(false)
const value = ref<number | null>(null)
const label = computed(() => capLabel(props.cap))
const title = computed(() =>
  props.cap?.holders.length ? props.cap.holders.map((x) => `${x.agent} on ${x.node}`).join(', ') : 'Cap how many agents may work this plan at once, across every runner',
)

function edit(): void {
  value.value = props.cap?.cap ?? 1
  editing.value = true
}

async function save(cap: number | null): Promise<void> {
  const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/agent-cap`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ cap, by: currentActor() }),
  })
  if (!response.ok) {
    const refusal = (await response.json().catch(() => null)) as { errors?: string[] } | null
    ElMessage.error(refusal?.errors?.join(' ') ?? `failed (${response.status})`)
    return
  }
  editing.value = false
  emit('changed')
}
</script>

<template>
  <span class="bm-agent-cap" data-test="agent-cap">
    <template v-if="editing">
      <input v-model.number="value" type="number" min="1" data-test="agent-cap-input" aria-label="Agent cap" />
      <button type="button" data-test="agent-cap-save" @click="save(value)">set</button>
      <button v-if="cap" type="button" data-test="agent-cap-clear" @click="save(null)">clear</button>
      <button type="button" @click="editing = false">cancel</button>
    </template>
    <button
      v-else
      type="button"
      class="bm-agent-cap-pill"
      :class="{ 'is-full': cap?.full, 'is-on': !!cap }"
      :aria-pressed="!!cap"
      :title="title"
      data-test="agent-cap-pill"
      @click="edit"
    ><span aria-hidden="true">👥</span> {{ label }}</button>
  </span>
</template>

<style scoped>
.bm-agent-cap {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 12px;
}

.bm-agent-cap input {
  width: 48px;
}

.bm-agent-cap-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 10px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-400);
  font-size: 12px;
  cursor: pointer;
}

.bm-agent-cap-pill.is-on {
  border-color: var(--el-color-primary);
  color: var(--el-color-primary);
}

.bm-agent-cap-pill.is-full {
  border-color: var(--el-color-warning);
  color: var(--el-color-warning);
}
</style>
