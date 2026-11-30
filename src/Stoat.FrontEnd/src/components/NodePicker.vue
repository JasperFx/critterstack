<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { searchNodes, type PickerCandidate } from '@/lib/nodeSearch'
import { stanceIcons } from '@/lib/stances'
import { keysOf } from '@/lib/keyboard'

/**
 * Finding a card (stoat#253) and choosing among a card's dependents (`⇧B`): one dialog over the board. As a search it shows
 * nothing until a person types; as a list it starts with every candidate and the box narrows them. `↑` `↓` pick, `↵` focuses the
 * card and opens its detail, `⇧↵` focuses it without opening. A card a lens mutes is still found, and the row says which lens.
 */

const props = defineProps<{ open: boolean; title: string; candidates: PickerCandidate[]; mode: 'search' | 'list' }>()
const emit = defineEmits<{ close: []; pick: [pageId: string, open: boolean] }>()

const query = ref('')
const index = ref(0)
const input = ref<{ focus: () => void } | null>(null)

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })

const byId = computed(() => new Map(props.candidates.map((c) => [c.pageId, c])))

const results = computed<PickerCandidate[]>(() => {
  if (!query.value.trim()) return props.mode === 'list' ? props.candidates : []
  return searchNodes(props.candidates, query.value).map((hit) => byId.value.get(hit.pageId)!)
})

watch(() => props.open, async (open) => {
  if (!open) return
  query.value = ''
  index.value = 0
  await nextTick()
  input.value?.focus()
}, { immediate: true })

// The dialog takes focus for itself once its opening transition ends, so `/` then typing went nowhere: focus the box again then.
function focusInput(): void {
  input.value?.focus()
}

watch(results, () => {
  index.value = 0
})

function move(by: 1 | -1): void {
  if (results.value.length === 0) return
  index.value = (index.value + by + results.value.length) % results.value.length
}

function choose(at: number, open: boolean): void {
  const chosen = results.value[at]
  if (chosen) emit('pick', chosen.pageId, open)
}

function onKey(raw: Event | KeyboardEvent): void {
  const event = raw as KeyboardEvent
  if (event.key === 'Escape') {
    event.preventDefault()
    event.stopPropagation()
    emit('close')
    return
  }
  if (event.key === 'ArrowDown') {
    event.preventDefault()
    move(1)
  } else if (event.key === 'ArrowUp') {
    event.preventDefault()
    move(-1)
  } else if (event.key === 'Enter') {
    event.preventDefault()
    choose(index.value, !event.shiftKey)
  }
}

const hint = `↑ ↓ to pick · ↵ open · ⇧↵ focus only · Esc close · ${keysOf('search')} opens this`
</script>

<template>
  <el-dialog v-model="visible" width="640px" top="10vh" class="bm-node-picker" :title="title" append-to-body data-test="node-picker" @opened="focusInput">
    <el-input
      ref="input"
      v-model="query"
      :placeholder="mode === 'search' ? 'id, title, #5139 or wolverine#5139' : 'narrow the list'"
      clearable
      data-test="node-picker-input"
      @keydown="onKey"
    />
    <p v-if="mode === 'search' && !query.trim()" class="bm-picker-empty">Type an id, words from a title, or an issue or PR number.</p>
    <p v-else-if="results.length === 0" class="bm-picker-empty" data-test="node-picker-none">Nothing on this plan matches.</p>
    <ul v-else class="bm-picker-results" role="listbox">
      <li
        v-for="(r, i) in results"
        :key="r.pageId"
        role="option"
        class="bm-picker-result"
        :class="{ 'is-current': i === index }"
        :aria-selected="i === index"
        :data-node-id="r.pageId"
        data-test="node-picker-result"
        @mouseenter="index = i"
        @click="choose(i, !$event.shiftKey)"
      >
        <span class="bm-picker-stance" :title="r.node.stanceWhy ?? undefined">{{ r.node.stance ? stanceIcons[r.node.stance] : '' }}</span>
        <span class="bm-picker-id">{{ r.pageId }}</span>
        <span class="bm-picker-title">{{ r.node.title }}</span>
        <span class="bm-picker-meta">
          <span v-if="r.node.ref">{{ r.node.ref }}</span>
          <span v-else-if="r.node.repository">{{ r.node.repository }}</span>
          <span class="bm-picker-status" :data-status="r.node.status">{{ r.node.status }}</span>
          <span v-if="r.mutedBy" class="bm-picker-muted" title="Muted by the lens; it is focused anyway">muted by {{ r.mutedBy }}</span>
        </span>
      </li>
    </ul>
    <p class="bm-picker-hint">{{ hint }}</p>
  </el-dialog>
</template>

<style scoped>
.bm-picker-empty,
.bm-picker-hint {
  margin: 10px 0 0;
  font-size: 12px;
  color: var(--stoat-neutral-500);
}

.bm-picker-results {
  list-style: none;
  margin: 10px 0 0;
  padding: 0;
  max-height: 55vh;
  overflow-y: auto;
}

.bm-picker-result {
  display: grid;
  grid-template-columns: 18px minmax(120px, auto) 1fr;
  grid-template-rows: auto auto;
  column-gap: 8px;
  padding: 5px 8px;
  border-radius: 4px;
  cursor: pointer;
  font-size: 13px;
}

.bm-picker-result.is-current {
  background: var(--stoat-neutral-800, rgba(127, 127, 127, 0.18));
  box-shadow: inset 2px 0 0 var(--stoat-accent);
}

.bm-picker-stance {
  grid-row: span 2;
}

.bm-picker-id {
  font-family: var(--stoat-font-mono, ui-monospace, monospace);
  font-weight: 600;
  white-space: nowrap;
}

.bm-picker-title {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-picker-meta {
  grid-column: 2 / span 2;
  display: flex;
  gap: 8px;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-picker-status[data-status='done'] { color: var(--bm-state-passed); }
.bm-picker-status[data-status='failed'] { color: var(--bm-state-failed); }
.bm-picker-status[data-status='running'] { color: var(--bm-state-running); }

.bm-picker-muted {
  font-style: italic;
}
</style>
