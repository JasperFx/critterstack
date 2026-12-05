<script setup lang="ts">
import IndicatorTip from '@/components/IndicatorTip.vue'
import { actorName, currentActor } from '@/lib/actor'
import { computed, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import MarkdownView from '@/components/MarkdownView.vue'
import { useMemoriesStore } from '@/stores/memories-store'
import { formatAbsolute, formatRelative, useNow } from '@/composables/time'
import {
  findMemories,
  KINDS,
  loadFacets,
  loadMemory,
  writeMemory,
  type MemoryDetail,
  type MemoryFacets,
  type MemoryFilters,
  type MemoryHit,
} from '@/lib/memoriesApi'

/**
 * What agents have learned: search it, filter it, read it, correct it. Every filter and
 * the open memory live in the URL, so a memory or a search can be linked. Memory pushes refetch
 * what is on screen, so a memory an agent records over MCP appears without a reload.
 */
const route = useRoute()
const router = useRouter()
const memories = useMemoriesStore()
const now = useNow()

const selectedId = computed(() => (typeof route.params.id === 'string' && route.params.id) || null)

function single(value: LocationQuery[string] | undefined): string | null {
  const first = Array.isArray(value) ? value[0] : value
  return first || null
}

const filters = computed<MemoryFilters>(() => ({
  q: single(route.query.q) ?? '',
  scope: single(route.query.scope),
  kind: single(route.query.kind),
  tags: ([] as (string | null)[]).concat(route.query.tag ?? []).filter((t): t is string => !!t),
  archived: route.query.archived === 'true',
}))

function setFilter(patch: Partial<MemoryFilters>): void {
  const next = { ...filters.value, ...patch }
  void router.replace({
    params: route.params,
    query: {
      q: next.q || undefined,
      scope: next.scope || undefined,
      kind: next.kind || undefined,
      tag: next.tags.length ? next.tags : undefined,
      archived: next.archived ? 'true' : undefined,
    },
  })
}

// The search box types into a local value and settles into the URL, so each keystroke is not a request.
const searchText = ref(filters.value.q)
let searchTimer: ReturnType<typeof setTimeout> | null = null
watch(searchText, (text) => {
  if (searchTimer !== null) clearTimeout(searchTimer)
  searchTimer = setTimeout(() => setFilter({ q: text }), 250)
})
onUnmounted(() => {
  if (searchTimer !== null) clearTimeout(searchTimer)
})

const hits = ref<MemoryHit[]>([])
const facets = ref<MemoryFacets | null>(null)
const detail = ref<MemoryDetail | null>(null)
// Loading from the start (critterstack#74): the list's empty state waits for an answer that really is empty.
const loading = ref(true)

async function refreshList(): Promise<void> {
  loading.value = true
  try {
    hits.value = await findMemories(filters.value)
    facets.value = (await loadFacets(filters.value.archived)) ?? facets.value
  } catch {
    // A dead backend keeps the last results rather than blanking the page.
  } finally {
    loading.value = false
  }
}

async function refreshDetail(): Promise<void> {
  if (!selectedId.value) {
    detail.value = null
    return
  }
  try {
    detail.value = await loadMemory(selectedId.value)
  } catch {
    // As above.
  }
}

watch(filters, () => void refreshList(), { immediate: true, deep: true })
// Whether there is any memory at all, archived included: an empty store says what a memory is (critterstack#57).
if (memories.any === null) void memories.checkAny()
watch(selectedId, () => void refreshDetail(), { immediate: true })
watch(() => memories.changes, () => {
  void refreshList()
  if (memories.last?.memoryId === selectedId.value) void refreshDetail()
})

function open(id: string): void {
  void router.push({ name: 'memories', params: { id }, query: route.query })
}

const searching = computed(() => filters.value.q.trim().length > 0)

function ago(iso: string | null | undefined): string {
  return formatRelative(iso, now.value) ?? ''
}

function historyLabel(type: string): string {
  return type.replace(/^memory_/, '').replace(/_/g, ' ')
}

function historyNote(data: Record<string, unknown>): string | null {
  const reason = data.reason ?? data.Reason
  return typeof reason === 'string' && reason ? reason : null
}

// ------------------------------------------------------------------- writes

// Who a change is recorded as: the topbar's "You" name (lib/actor), read when the change is written.
const author = computed(() => {
  void actorName.value // recompute when the topbar's name changes
  return currentActor()
})

const editing = ref(false)
const saving = ref(false)
const draft = ref({ title: '', body: '', tags: [] as string[], kind: 'reference', confidence: 1, reason: '' })

function startEdit(): void {
  if (!detail.value) return
  const s = detail.value.summary
  draft.value = { title: s.title, body: detail.value.body, tags: [...s.tags], kind: s.kind, confidence: s.confidence, reason: '' }
  editing.value = true
}

async function saveEdit(): Promise<void> {
  if (!detail.value) return
  const s = detail.value.summary
  const d = draft.value
  // Only what changed is sent: a revision says what it revised.
  const body: Record<string, unknown> = { by: author.value, reason: d.reason || undefined }
  if (d.title !== s.title) body.title = d.title
  if (d.body !== detail.value.body) body.body = d.body
  if (d.kind !== s.kind) body.kind = d.kind
  if (d.confidence !== s.confidence) body.confidence = d.confidence
  if (d.tags.join('\u0000') !== s.tags.join('\u0000')) body.tags = d.tags

  saving.value = true
  try {
    const errors = await writeMemory(s.id, 'revise', body)
    if (errors) {
      ElMessage.error(errors.join(' '))
      return
    }
    editing.value = false
    await Promise.all([refreshDetail(), refreshList()])
  } finally {
    saving.value = false
  }
}

async function archive(): Promise<void> {
  if (!detail.value) return
  let reason: string
  try {
    const answer = await ElMessageBox.prompt(
      'It leaves recall and every listing; its history stays, and Restore brings it back.',
      `Archive "${detail.value.summary.title}"?`,
      { confirmButtonText: 'Archive', cancelButtonText: 'Cancel', inputPlaceholder: 'Why — stale, superseded by …, wrong' },
    )
    reason = answer.value
  } catch {
    return // dismissed
  }
  const errors = await writeMemory(detail.value.summary.id, 'archive', { by: author.value, reason: reason || undefined })
  if (errors) ElMessage.error(errors.join(' '))
  await Promise.all([refreshDetail(), refreshList()])
}

async function restore(): Promise<void> {
  if (!detail.value) return
  const errors = await writeMemory(detail.value.summary.id, 'restore', { by: author.value })
  if (errors) ElMessage.error(errors.join(' '))
  await Promise.all([refreshDetail(), refreshList()])
}
</script>

<template>
  <div class="bm-memories">
    <div class="bm-memories-header">
      <h2>Memories</h2>
    </div>

    <div class="bm-memories-toolbar">
      <el-input v-model="searchText" clearable placeholder="Search what agents have learned…" class="bm-memories-search" />
      <el-select
        :model-value="filters.scope"
        clearable
        filterable
        placeholder="Any scope"
        class="bm-memories-filter"
        @update:model-value="(scope: string | null) => setFilter({ scope: scope || null })"
      >
        <el-option v-for="f in facets?.scopes ?? []" :key="f.value" :label="`${f.value} (${f.count})`" :value="f.value" />
      </el-select>
      <el-select
        :model-value="filters.kind"
        clearable
        placeholder="Any kind"
        class="bm-memories-filter bm-memories-kind"
        @update:model-value="(kind: string | null) => setFilter({ kind: kind || null })"
      >
        <el-option v-for="kind in KINDS" :key="kind" :label="kind" :value="kind" />
      </el-select>
      <el-select
        :model-value="filters.tags"
        multiple
        filterable
        collapse-tags
        placeholder="Any tags"
        class="bm-memories-filter"
        @update:model-value="(tags: string[]) => setFilter({ tags })"
      >
        <el-option v-for="f in facets?.tags ?? []" :key="f.value" :label="`${f.value} (${f.count})`" :value="f.value" />
      </el-select>
      <el-checkbox :model-value="filters.archived" @update:model-value="(on: boolean | string | number) => setFilter({ archived: on === true })">
        archived too
      </el-checkbox>
    </div>

    <div class="bm-memories-body">
      <section class="bm-memories-list" :class="{ 'is-loading': loading }">
        <p class="bm-memories-count">
          {{ hits.length }} {{ searching ? 'match' : 'memor' }}{{ searching ? (hits.length === 1 ? '' : 'es') : hits.length === 1 ? 'y' : 'ies' }}
        </p>
        <div v-if="hits.length === 0 && !loading && memories.any === false" class="bm-memories-none" data-testid="memories-none">
          <p><strong>No memories yet.</strong> A memory is something an agent learned and wants the next one to know: a decision, a
            gotcha, a convention, how to do something. Agents record them with the <code>record_memory</code> tool and find them again
            with <code>recall</code>; they show here as they are recorded.</p>
          <p>Coming from critterstack? The memories in a critterstack data folder come over with it when it moves to critterstack's (critterstack#10).</p>
        </div>
        <el-empty v-else-if="hits.length === 0 && !loading" :description="searching ? 'Nothing matches' : 'No memories recorded yet'" />
        <button
          v-for="hit in hits"
          :key="hit.memory.id"
          type="button"
          class="bm-memory-row"
          :class="{ 'is-selected': hit.memory.id === selectedId, 'is-archived': hit.memory.archived }"
          @click="open(hit.memory.id)"
        >
          <span class="bm-memory-row-head">
            <span class="bm-memory-row-title">{{ hit.memory.title }}</span>
            <span class="bm-memory-kind" :data-kind="hit.memory.kind">{{ hit.memory.kind }}</span>
          </span>
          <span class="bm-memory-row-excerpt">{{ hit.memory.excerpt }}</span>
          <span class="bm-memory-row-meta">
            {{ hit.memory.scope }} · {{ ago(hit.memory.updatedAt) }}
            <IndicatorTip v-if="hit.memory.archived" tip="Archived: kept with its history, out of recall until restored"><span class="bm-memory-archived"> · archived</span></IndicatorTip>
            <IndicatorTip v-if="searching && hit.matchedBy.length" :tip="`Found by ${hit.matchedBy.join(' and ')}: lexical is a word match, semantic is meaning`">
              <span class="bm-memory-matched">· {{ hit.matchedBy.join('+') }}</span>
            </IndicatorTip>
          </span>
        </button>
      </section>

      <section class="bm-memory-detail">
        <el-empty v-if="!detail" :description="selectedId ? `No memory '${selectedId}'` : 'Pick a memory to read it'" />
        <template v-else>
          <div class="bm-memory-detail-head">
            <h3>{{ detail.summary.title }}</h3>
            <div class="bm-memory-actions">
              <el-button
                size="small"
                :disabled="detail.summary.immutable"
                :title="detail.summary.immutable ? 'A record of something that happened — archive it and record a new one instead' : ''"
                @click="startEdit"
              >
                Edit
              </el-button>
              <el-button v-if="!detail.summary.archived" size="small" @click="archive">Archive</el-button>
              <el-button v-else size="small" @click="restore">Restore</el-button>
            </div>
          </div>
          <div class="bm-memory-chips">
            <span class="bm-memory-kind" :data-kind="detail.summary.kind">{{ detail.summary.kind }}</span>
            <span class="bm-memory-chip">{{ detail.summary.scope }}</span>
            <span v-for="tag in detail.summary.tags" :key="tag" class="bm-memory-chip is-tag">#{{ tag }}</span>
            <span v-if="detail.summary.confidence < 1" class="bm-memory-chip">confidence {{ detail.summary.confidence }}</span>
            <span v-if="detail.summary.immutable" class="bm-memory-chip">record — never revised</span>
            <span v-if="detail.summary.archived" class="bm-memory-chip is-archived">archived</span>
          </div>
          <p class="bm-memory-meta" :title="`created ${formatAbsolute(detail.createdAt)}`">
            {{ detail.summary.id }} · v{{ detail.version }} · changed {{ ago(detail.summary.updatedAt) }} by {{ detail.summary.lastChangedBy }}
          </p>

          <MarkdownView :source="detail.body" class="bm-memory-body" />

          <div v-if="detail.links.length || detail.linkedFrom.length" class="bm-memory-links">
            <h4>Links</h4>
            <div v-for="link in detail.links" :key="`to-${link.id}-${link.relationship}`" class="bm-memory-link">
              <span class="bm-memory-rel">{{ link.relationship }} →</span>
              <a v-if="link.exists" href="#" @click.prevent="open(link.id)">{{ link.title }}</a>
              <span v-else class="bm-memory-missing">{{ link.id }} (no such memory)</span>
              <span v-if="link.archived" class="bm-memory-missing"> · archived</span>
            </div>
            <div v-for="link in detail.linkedFrom" :key="`from-${link.id}-${link.relationship}`" class="bm-memory-link">
              <span class="bm-memory-rel">← {{ link.relationship }}</span>
              <a href="#" @click.prevent="open(link.id)">{{ link.title }}</a>
            </div>
          </div>

          <div class="bm-memory-history">
            <h4>History <span class="bm-memory-history-count">{{ detail.history.length }} events</span></h4>
            <div v-for="entry in [...detail.history].reverse()" :key="entry.version" class="bm-memory-history-row">
              <span class="bm-memory-history-when" :title="formatAbsolute(entry.at) ?? ''">{{ ago(entry.at) }}</span>
              <span class="bm-memory-history-type">{{ historyLabel(entry.type) }}</span>
              <span class="bm-memory-history-by">{{ entry.by }}</span>
              <span v-if="historyNote(entry.data)" class="bm-memory-history-note">— {{ historyNote(entry.data) }}</span>
            </div>
          </div>
        </template>
      </section>
    </div>

    <el-dialog v-model="editing" title="Revise memory" width="720px" :close-on-click-modal="false">
      <el-form label-position="top" class="bm-memory-form">
        <el-form-item label="Title">
          <el-input v-model="draft.title" />
        </el-form-item>
        <el-form-item label="Body (markdown)">
          <el-input v-model="draft.body" type="textarea" :rows="14" class="bm-memory-body-input" />
        </el-form-item>
        <div class="bm-memory-form-row">
          <el-form-item label="Kind">
            <el-select v-model="draft.kind" class="bm-memory-form-kind">
              <el-option v-for="kind in KINDS" :key="kind" :label="kind" :value="kind" />
            </el-select>
          </el-form-item>
          <el-form-item label="Confidence">
            <el-input-number v-model="draft.confidence" :min="0" :max="1" :step="0.1" :precision="2" />
          </el-form-item>
        </div>
        <el-form-item label="Tags">
          <el-select v-model="draft.tags" multiple filterable allow-create default-first-option placeholder="Add tags">
            <el-option v-for="f in facets?.tags ?? []" :key="f.value" :label="f.value" :value="f.value" />
          </el-select>
        </el-form-item>
        <el-form-item label="Why (recorded on the revision)">
          <el-input v-model="draft.reason" placeholder="e.g. the default is configurable now" />
        </el-form-item>
      </el-form>
      <template #footer>
        <span class="bm-memory-form-as">Recorded as <strong>{{ author }}</strong></span>
        <el-button @click="editing = false">Cancel</el-button>
        <el-button type="primary" :loading="saving" @click="saveEdit">Save revision</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.bm-memories-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
}

.bm-memories-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-bottom: 14px;
}

.bm-memories-search {
  flex: 1 1 280px;
}

.bm-memories-filter {
  width: 200px;
}

.bm-memories-kind {
  width: 140px;
}

.bm-memories-body {
  display: grid;
  grid-template-columns: minmax(280px, 380px) 1fr;
  gap: 16px;
  align-items: start;
}

@media (max-width: 860px) {
  .bm-memories-body {
    grid-template-columns: 1fr;
  }
}

.bm-memories-list.is-loading {
  opacity: 0.6;
}

.bm-memories-count {
  margin: 0 0 6px;
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-memory-row {
  display: flex;
  flex-direction: column;
  gap: 3px;
  width: 100%;
  margin-bottom: 6px;
  padding: 8px 10px;
  border: 1px solid var(--cs-neutral-800);
  border-radius: 6px;
  background: var(--cs-surface);
  color: inherit;
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.bm-memory-row:hover {
  border-color: var(--cs-neutral-700);
}

.bm-memory-row.is-selected {
  border-color: var(--cs-accent);
  background: var(--cs-accent-900);
}

.bm-memory-row.is-archived {
  opacity: 0.6;
}

.bm-memory-row-head {
  display: flex;
  justify-content: space-between;
  gap: 8px;
}

.bm-memory-row-title {
  font-weight: 500;
  color: var(--cs-coat);
}

.bm-memory-row-excerpt {
  font-size: 12px;
  color: var(--cs-neutral-400);
  display: -webkit-box;
  -webkit-line-clamp: 2;
  line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
}

.bm-memory-row-meta,
.bm-memory-meta {
  font-size: 11px;
  color: var(--cs-neutral-500);
}

.bm-memory-kind {
  flex: none;
  align-self: flex-start;
  padding: 0 6px;
  border-radius: 4px;
  font-size: 11px;
  line-height: 18px;
  color: var(--cs-accent-300);
  background: var(--cs-accent-900);
}

.bm-memory-kind[data-kind='gotcha'] {
  color: var(--bm-state-retrying);
  background: var(--bm-state-retrying-bg);
}

.bm-memory-kind[data-kind='decision'] {
  color: var(--bm-state-running);
  background: var(--bm-state-running-bg);
}

.bm-memory-kind[data-kind='todo'] {
  color: var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
}

.bm-memory-detail {
  min-width: 0;
  padding: 14px 18px;
  border: 1px solid var(--cs-neutral-800);
  border-radius: 8px;
  background: var(--cs-surface);
}

.bm-memory-detail-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
}

.bm-memory-detail-head h3 {
  margin: 0;
}

.bm-memory-actions {
  display: flex;
  flex: none;
}

.bm-memory-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin: 8px 0 4px;
}

.bm-memory-chip {
  padding: 0 6px;
  border: 1px solid var(--cs-neutral-800);
  border-radius: 4px;
  font-size: 11px;
  line-height: 18px;
  color: var(--cs-neutral-300);
}

.bm-memory-chip.is-tag {
  color: var(--cs-neutral-400);
}

.bm-memory-chip.is-archived {
  color: var(--bm-state-retrying);
}

.bm-memory-body {
  margin: 14px 0;
}

.bm-memory-links,
.bm-memory-history {
  margin-top: 16px;
  padding-top: 10px;
  border-top: 1px solid var(--bm-divider);
  font-size: 13px;
}

.bm-memory-links h4,
.bm-memory-history h4 {
  margin: 0 0 6px;
  font-size: 13px;
}

.bm-memory-rel {
  margin-right: 6px;
  color: var(--cs-neutral-500);
}

.bm-memory-link a {
  color: var(--bm-link);
}

.bm-memory-missing {
  color: var(--cs-neutral-500);
}

.bm-memory-history-count {
  font-weight: 400;
  color: var(--cs-neutral-500);
}

.bm-memory-history-row {
  display: flex;
  gap: 10px;
  padding: 2px 0;
  color: var(--cs-neutral-400);
}

.bm-memory-history-when {
  width: 80px;
  flex: none;
  color: var(--cs-neutral-500);
}

.bm-memory-history-type {
  color: var(--cs-neutral-200);
}

.bm-memory-form-row {
  display: flex;
  gap: 16px;
}

.bm-memory-form-kind {
  width: 180px;
}

.bm-memory-body-input :deep(textarea) {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 13px;
}

.bm-memory-form-as {
  margin-right: 12px;
  font-size: 12px;
  color: var(--bm-menu-text);
}
</style>
