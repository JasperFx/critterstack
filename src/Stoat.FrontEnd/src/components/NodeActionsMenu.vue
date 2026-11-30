<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { createKeyReader, keysOf } from '@/lib/keyboard'
import type { NodeAction, NodeActionId } from '@/lib/nodeActions'

/**
 * `⌥↵` on a card (stoat#252): everything a person can do to it, JetBrains' "Show Context Actions". Each row names its key, so
 * the menu is also how the keys are learned; one that does not apply is greyed out with the reason. `↑` `↓` and `↵`, or the
 * action's own key, run it.
 */
const props = defineProps<{ open: boolean; nodeId: string; actions: NodeAction[] }>()
const emit = defineEmits<{ close: []; run: [id: NodeActionId] }>()

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })
const index = ref(0)
const list = ref<HTMLElement | null>(null)
const reader = createKeyReader()

const enabled = computed(() => props.actions.map((a, i) => (a.enabled ? i : -1)).filter((i) => i >= 0))

watch(() => props.open, async (open) => {
  if (!open) return
  index.value = enabled.value[0] ?? 0
  await nextTick()
  list.value?.focus()
}, { immediate: true })

function move(by: 1 | -1): void {
  const at = enabled.value.indexOf(index.value)
  const next = enabled.value[(at + by + enabled.value.length) % enabled.value.length]
  if (next !== undefined) index.value = next
}

function run(action: NodeAction | undefined): void {
  if (action?.enabled) emit('run', action.id)
}

function onKey(event: KeyboardEvent): void {
  // Its own Esc: the dialog's focus trap missed the first one while focus was on this list, and an Esc let through
  // would close the page's next layer (the peek) as well.
  if (event.key === 'Escape') {
    event.preventDefault()
    event.stopPropagation()
    emit('close')
    return
  }
  if (event.key === 'ArrowDown') {
    event.preventDefault()
    move(1)
    return
  }
  if (event.key === 'ArrowUp') {
    event.preventDefault()
    move(-1)
    return
  }
  if (event.key === 'Enter' && !event.altKey) {
    event.preventDefault()
    run(props.actions[index.value])
    return
  }
  const id = reader.down({ target: null, key: event.key, shiftKey: event.shiftKey, altKey: event.altKey, ctrlKey: event.ctrlKey, metaKey: event.metaKey }, Date.now())
  const action = id ? props.actions.find((a) => a.key === id) : undefined
  if (action) {
    event.preventDefault()
    run(action)
  }
}
</script>

<template>
  <el-dialog v-model="visible" width="420px" top="14vh" class="bm-node-actions" :title="`Actions on '${nodeId}'`" append-to-body data-test="node-actions">
    <ul ref="list" class="bm-actions-list" tabindex="0" role="menu" @keydown="onKey">
      <li
        v-for="(action, i) in actions"
        :key="action.id"
        role="menuitem"
        class="bm-actions-item"
        :class="{ 'is-current': i === index, 'is-off': !action.enabled }"
        :aria-disabled="!action.enabled"
        :data-action="action.id"
        :title="action.why ?? undefined"
        @mouseenter="action.enabled && (index = i)"
        @click="run(action)"
      >
        <span class="bm-actions-label">{{ action.label }}</span>
        <span v-if="action.why" class="bm-actions-why">{{ action.why }}</span>
        <kbd v-if="action.key">{{ keysOf(action.key) }}</kbd>
      </li>
    </ul>
  </el-dialog>
</template>

<style scoped>
.bm-actions-list {
  list-style: none;
  margin: 0;
  padding: 0;
  outline: none;
}

.bm-actions-item {
  display: grid;
  grid-template-columns: 1fr auto;
  align-items: center;
  column-gap: 8px;
  padding: 4px 8px;
  border-radius: 4px;
  font-size: 13px;
  cursor: pointer;
}

.bm-actions-item.is-current {
  background: var(--stoat-neutral-800, rgba(127, 127, 127, 0.18));
  box-shadow: inset 2px 0 0 var(--stoat-accent);
}

.bm-actions-item.is-off {
  cursor: default;
  color: var(--stoat-neutral-500);
}

.bm-actions-why {
  grid-column: 1;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

kbd {
  grid-column: 2;
  grid-row: 1;
  padding: 0 5px;
  border: 1px solid var(--stoat-neutral-700);
  border-bottom-width: 2px;
  border-radius: 4px;
  font-family: var(--stoat-font-mono, ui-monospace, monospace);
  font-size: 11px;
}
</style>
