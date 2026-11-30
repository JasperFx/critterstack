<script setup lang="ts">
import { ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { fetchArchived, purgePlan, type ArchivedPlan } from '@/lib/planPurge'
import { formatAbsolute, formatRelative, useNow } from '@/composables/time'

/**
 * The archived plans, and the one thing to do with one: purge it (stoat#96). Collapsed by default
 * and fetched only when opened — this is housekeeping, not a board. `version` changes when the page
 * archives a plan, so an open list picks it up.
 */
const props = defineProps<{ version?: number }>()

const open = ref(false)
const plans = ref<ArchivedPlan[] | null>(null)
const error = ref<string | null>(null)
const now = useNow()

async function load(): Promise<void> {
  try {
    plans.value = await fetchArchived()
    error.value = null
  } catch (e) {
    error.value = e instanceof Error ? e.message : 'could not load'
  }
}

async function toggle(): Promise<void> {
  open.value = !open.value
  if (open.value) await load()
}

watch(
  () => props.version,
  () => {
    if (open.value) void load()
  },
)

/** The slug typed back, because nothing else on this page deletes anything for good. */
async function purge(plan: ArchivedPlan): Promise<void> {
  let typed: string
  try {
    const answer = await ElMessageBox.prompt(
      `This deletes "${plan.title}" for good: its history, its claims and its baselines. ` +
        `Its YAML is written to the purged folder first, and importing that file is the only way back.\n\nType ${plan.slug} to confirm.`,
      'Purge an archived plan',
      {
        confirmButtonText: 'Purge',
        cancelButtonText: 'Cancel',
        type: 'warning',
        inputPlaceholder: plan.slug,
        inputValidator: (value: string) => value.trim() === plan.slug || `Type ${plan.slug} to confirm`,
        customStyle: { whiteSpace: 'pre-line' },
      },
    )
    typed = answer.value.trim()
  } catch {
    return
  }

  const outcome = await purgePlan(plan.slug, typed)
  if (outcome.ok) {
    ElMessage.success(`Purged ${plan.slug}. Its YAML is at ${outcome.exportPath}`)
  } else {
    ElMessage.error(`Did not purge ${plan.slug}: ${outcome.reason}`)
  }
  await load()
}
</script>

<template>
  <div class="bm-archived">
    <button class="bm-archived-toggle" type="button" @click="toggle">
      {{ open ? '▾' : '▸' }} Archived plans<span v-if="plans"> ({{ plans.length }})</span>
    </button>

    <div v-if="open" class="bm-archived-body">
      <el-alert v-if="error" type="error" :closable="false" :title="`Could not load archived plans: ${error}`" />
      <p v-else-if="plans && plans.length === 0" class="bm-archived-empty">No archived plans.</p>
      <table v-else-if="plans" class="bm-archived-table">
        <tbody>
          <tr v-for="plan in plans" :key="plan.slug" class="bm-archived-row">
            <td>
              <span class="bm-archived-swatch" :style="{ background: plan.color ?? 'transparent' }" />
              <span class="bm-archived-title">{{ plan.title }}</span>
              <span class="bm-archived-slug">{{ plan.slug }}</span>
            </td>
            <td class="bm-archived-meta">{{ plan.nodes }} nodes</td>
            <td class="bm-archived-meta" :title="formatAbsolute(plan.archivedAt) ?? ''">
              archived {{ formatRelative(plan.archivedAt, now) }} by {{ plan.archivedBy }}
            </td>
            <td>
              <button class="bm-archived-purge" type="button" @click="purge(plan)">purge…</button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<style scoped>
.bm-archived {
  margin-top: 24px;
}

.bm-archived-toggle {
  padding: 0;
  border: none;
  background: none;
  font-size: 13px;
  color: var(--bm-menu-text);
  cursor: pointer;
}

.bm-archived-body {
  margin-top: 8px;
}

.bm-archived-empty {
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-archived-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 12px;
}

.bm-archived-row td {
  padding: 4px 8px 4px 0;
  border-bottom: 1px solid var(--stoat-neutral-800);
}

.bm-archived-swatch {
  display: inline-block;
  width: 8px;
  height: 8px;
  margin-right: 6px;
  border-radius: 2px;
}

.bm-archived-title {
  color: var(--stoat-neutral-200);
}

.bm-archived-slug,
.bm-archived-meta {
  margin-left: 8px;
  color: var(--stoat-neutral-600);
  white-space: nowrap;
}

.bm-archived-purge {
  padding: 0;
  border: none;
  background: none;
  font-size: 12px;
  color: var(--stoat-neutral-600);
  cursor: pointer;
  text-decoration: underline;
  text-underline-offset: 2px;
}

.bm-archived-purge:hover {
  color: var(--bm-state-failed);
}
</style>
