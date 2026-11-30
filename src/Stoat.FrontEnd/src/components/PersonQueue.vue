<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { PersonIcon } from '@/lib/machineControls'
import { useRouter } from 'vue-router'
import { ElMessage } from 'element-plus'
import AgentConversation from '@/components/AgentConversation.vue'
import MarkdownView from '@/components/MarkdownView.vue'
import { currentActor } from '@/lib/actor'
import type { NeedsHumanItem } from '@/lib/needsHuman'
import { fetchNodeDetail, nodeControl } from '@/lib/nodeDetail'
import { actionOf, follow, headline, position, queueItems, step } from '@/lib/personQueue'

/**
 * What waits on you, one at a time (stoat#223): the ⚑'s own list, walked with Previous and Next (or ← → / j k), and each item ready
 * to act on in place. A question shows its agent's conversation and reply box, a go-ahead has Approve, a node of yours has Mark done
 * with its brief. Anything else says what it is and links to where it is handled. When the item in front clears, for whatever
 * reason, the queue moves to the next one by itself.
 */
const props = defineProps<{ open: boolean; items: NeedsHumanItem[]; start: string | null }>()
const emit = defineEmits<{ close: [] }>()

const router = useRouter()
const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })

const queue = computed(() => queueItems(props.items))
const cursor = ref<string | null>(null)
const cleared = ref(0)
const working = ref(false)

const here = computed(() => position(queue.value, cursor.value))
const action = computed(() => (here.value ? actionOf(here.value.item) : null))

watch(
  () => [props.open, props.start] as const,
  ([open, start]) => {
    if (!open) return
    cleared.value = 0
    cursor.value = start !== null && queue.value.some((x) => x.key === start) ? start : queue.value[0]?.key ?? null
  },
  { immediate: true },
)

// The list is live: the cursor stays on its item while it waits, and moves on once it clears.
watch(queue, (after, before) => {
  if (!props.open) return
  const moved = follow(before ?? [], after, cursor.value)
  if (moved.cleared) cleared.value += 1
  cursor.value = moved.key
})

function previous(): void {
  cursor.value = step(queue.value, cursor.value, -1)
}

function next(): void {
  cursor.value = step(queue.value, cursor.value, 1)
}

// A person node's brief says what to do (a repository's CI-on commands, say), so it is read when one comes up.
const brief = ref<string | null>(null)
watch(
  () => (here.value && action.value === 'mark-done' ? `${here.value.item.plan}/${here.value.item.node}` : null),
  async (target) => {
    brief.value = null
    if (!target || !here.value) return
    const answer = await fetchNodeDetail(here.value.item.plan!, here.value.item.node!)
    if (answer.ok && `${here.value?.item.plan}/${here.value?.item.node}` === target) brief.value = answer.value.brief
  },
  { immediate: true },
)

async function control(route: 'approve' | 'done'): Promise<void> {
  const item = here.value?.item
  if (!item?.plan || !item.node || working.value) return
  working.value = true
  try {
    const sent = await nodeControl(item.plan, item.node, route, 'POST', currentActor(), { by: currentActor() })
    if (!sent.ok) ElMessage.error(`${route === 'approve' ? 'The go-ahead' : 'Mark done'} did not land: ${sent.reason}`)
  } finally {
    working.value = false
  }
}

function openItem(): void {
  const item = here.value?.item
  if (!item) return
  if (item.href) {
    // Through globalThis, so the vitest config (`lib: []`) can check what imports this, as ResumeCommand does.
    ;(globalThis as { open?: (url: string, target: string, features: string) => unknown }).open?.(item.href, '_blank', 'noopener')
  } else if (item.to) {
    emit('close')
    void router.push(item.to)
  }
}

// The keyboard, while the queue is open and the reply box does not have it. A structural type: the vitest config has `lib: []`.
type Key = { key: string; target: unknown; preventDefault: () => void }
function onKey(event: Key): void {
  if (!props.open) return
  const target = event.target as { tagName?: string } | null
  if (target?.tagName === 'TEXTAREA' || target?.tagName === 'INPUT') return
  if (event.key === 'ArrowRight' || event.key === 'j') next()
  else if (event.key === 'ArrowLeft' || event.key === 'k') previous()
  else return
  event.preventDefault()
}
const listener = (event: Key) => onKey(event)
const host = globalThis as { addEventListener?: (type: string, fn: (event: Key) => void) => void; removeEventListener?: (type: string, fn: (event: Key) => void) => void }
watch(
  () => props.open,
  (open) => (open ? host.addEventListener?.('keydown', listener) : host.removeEventListener?.('keydown', listener)),
  { immediate: true },
)
onUnmounted(() => host.removeEventListener?.('keydown', listener))
</script>

<template>
  <el-dialog v-model="visible" width="760px" class="bm-person-queue" :show-close="true">
    <template #header>
      <div class="bm-queue-header" data-testid="queue-header">
        <button type="button" data-testid="queue-previous" :disabled="!here || here.index <= 1" @click="previous">◀ Previous</button>
        <span class="bm-queue-where">
          <template v-if="here">
            <strong><span v-if="here.item.reason === 'person'" data-testid="queue-person-icon" title="A step a person does">{{ PersonIcon }} </span>{{ headline(here.item, here.index, here.count) }}</strong>
            <span v-if="here.item.plan" class="bm-queue-node">· {{ here.item.plan }}<template v-if="here.item.node"> / {{ here.item.node }}</template></span>
          </template>
          <template v-else>Nothing else is waiting on you</template>
        </span>
        <button type="button" data-testid="queue-next" :disabled="!here || here.index >= here.count" @click="next">Next ▶</button>
      </div>
      <div v-if="cleared > 0" class="bm-queue-cleared" data-testid="queue-cleared">✓ {{ cleared }} cleared, {{ queue.length }} left</div>
    </template>

    <div v-if="!here" class="bm-queue-empty" data-testid="queue-empty">Nothing else is waiting on you.</div>
    <template v-else>
      <!-- A question's conversation says its own title and question, so they are not said twice. -->
      <div v-if="action !== 'answer'" class="bm-queue-item" :style="{ '--plan-color': here.item.color ?? 'transparent' }">
        <div class="bm-queue-title">{{ here.item.title }}</div>
        <div class="bm-queue-why">{{ here.item.why }}</div>
      </div>

      <AgentConversation
        v-if="action === 'answer'"
        :key="here.item.key"
        :plan="here.item.plan!"
        :node="here.item.node!"
        :active="open"
        data-testid="queue-conversation"
      />

      <div v-else-if="action === 'approve'" class="bm-queue-actions">
        <button type="button" class="bm-queue-primary" data-testid="queue-approve" :disabled="working" @click="control('approve')">Approve for agents</button>
        <span class="bm-muted">The runner may claim it once it is ready.</span>
      </div>

      <template v-else-if="action === 'mark-done'">
        <MarkdownView v-if="brief" :source="brief" class="bm-queue-brief" data-testid="queue-brief" />
        <div class="bm-queue-actions">
          <button type="button" class="bm-queue-primary" data-testid="queue-mark-done" :disabled="working" @click="control('done')">Mark done</button>
          <span class="bm-muted">When you have done it.</span>
        </div>
      </template>

      <div v-if="action !== 'answer' && (here.item.href || here.item.to)" class="bm-queue-actions">
        <button type="button" data-testid="queue-open" @click="openItem">{{ here.item.href ? 'Open ↗' : 'Open page →' }}</button>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-queue-header {
  align-items: center;
  display: flex;
  gap: 12px;
  padding-right: 24px;
}

.bm-queue-where {
  flex: 1;
  text-align: center;
}

.bm-queue-node {
  color: var(--stoat-neutral-500);
  margin-left: 4px;
}

.bm-queue-cleared {
  color: var(--bm-state-passed);
  font-size: 12px;
  margin-top: 4px;
  text-align: center;
}

.bm-queue-item {
  border-left: 3px solid var(--plan-color);
  margin-bottom: 12px;
  padding-left: 10px;
}

.bm-queue-title {
  font-weight: 600;
}

.bm-queue-why {
  color: var(--stoat-neutral-500);
  font-size: 13px;
  margin-top: 2px;
  white-space: pre-wrap;
}

.bm-queue-brief {
  border: 1px solid var(--bm-divider);
  border-radius: 6px;
  font-size: 13px;
  margin-bottom: 10px;
  padding: 8px 12px;
}

.bm-queue-actions {
  align-items: center;
  display: flex;
  gap: 10px;
  margin-top: 10px;
}

.bm-queue-primary {
  font-weight: 600;
}

.bm-queue-empty {
  color: var(--stoat-neutral-500);
  padding: 20px;
  text-align: center;
}

.bm-muted {
  color: var(--stoat-neutral-500);
  font-size: 12px;
}
</style>
