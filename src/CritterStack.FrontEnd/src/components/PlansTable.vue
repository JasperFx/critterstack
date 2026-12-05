<script setup lang="ts">
import ArchivePlanDialog from '@/components/ArchivePlanDialog.vue'
import IndicatorTip from '@/components/IndicatorTip.vue'
import PlanNeedCounts from '@/components/PlanNeedCounts.vue'
import { computed, nextTick, ref } from 'vue'
import { ElMessage, ElMessageBox, type TableInstance } from 'element-plus'
import { usePlansStore } from '@/stores/plans-store'
import {
  BULK_ACTIONS,
  applicable,
  filterRows,
  planRows,
  plural,
  runBulk,
  summarize,
  type BulkAction,
  type BulkOutcome,
  type PlanRow,
} from '@/lib/planGrid'
import { formatAbsolute, formatRelative, useNow } from '@/composables/time'

/**
 * The plans page's table mode: every plan as a row, to review many at once and act on a
 * selection — archive today, and whatever bulk action is added to BULK_ACTIONS next.
 */
const plans = usePlansStore()
const now = useNow()

const filter = ref('')
const table = ref<TableInstance>()
const selected = ref<PlanRow[]>([])
const busy = ref(false)

/** Why the last action failed on a plan, by slug — cleared by the next action. */
const failures = ref<Record<string, string>>({})

const rows = computed(() => planRows(plans.allPlans, plans.statusOf))
const visible = computed(() => filterRows(rows.value, filter.value))

function onSelection(rows: PlanRow[]): void {
  selected.value = rows
}

function activeAgo(row: PlanRow): string {
  return formatRelative(row.lastActivityAt, now.value) ?? '—'
}

function byTime(a: PlanRow, b: PlanRow): number {
  return (Date.parse(a.lastActivityAt ?? '') || 0) - (Date.parse(b.lastActivityAt ?? '') || 0)
}

function byProgress(a: PlanRow, b: PlanRow): number {
  return (a.progress ?? -1) - (b.progress ?? -1)
}

/** The plans a confirm names: all of them when few, the first several and a count when many. */
function named(targets: PlanRow[]): string {
  const shown = targets.slice(0, 8).map((r) => `• ${r.title}`)
  if (targets.length > shown.length) shown.push(`…and ${targets.length - shown.length} more`)
  return shown.join('\n')
}

async function apply(action: BulkAction, targets: PlanRow[]): Promise<void> {
  busy.value = true
  let outcomes: BulkOutcome[] = []
  try {
    outcomes = await runBulk(action, targets.map((r) => r.slug))
  } finally {
    busy.value = false
  }

  failures.value = Object.fromEntries(outcomes.filter((o) => !o.ok).map((o) => [o.slug, o.reason ?? 'failed']))
  if (action.removes) outcomes.filter((o) => o.ok).forEach((o) => plans.dropPlan(o.slug))

  const failed = outcomes.filter((o) => !o.ok).length
  ElMessage({ type: failed === 0 ? 'success' : 'warning', message: summarize(action, outcomes) })

  await plans.fetchPlans()

  // What failed stays selected, so trying again is one click; what succeeded is gone.
  await nextTick()
  table.value?.clearSelection()
  for (const row of visible.value) {
    if (row.slug in failures.value) table.value?.toggleRowSelection(row, true)
  }
}

async function runOnSelection(action: BulkAction): Promise<void> {
  const targets = applicable(action, selected.value)
  if (targets.length === 0) return
  try {
    await ElMessageBox.confirm(
      `${action.label} ${plural(targets.length)}? ${action.consequence}\n\n${named(targets)}`,
      `${action.label} ${plural(targets.length)}`,
      {
        confirmButtonText: action.label,
        cancelButtonText: 'Cancel',
        type: action.danger ? 'warning' : 'info',
        customStyle: { whiteSpace: 'pre-line' },
      },
    )
  } catch {
    return
  }
  await apply(action, targets)
}

const archive = BULK_ACTIONS.find((a) => a.id === 'archive')!

/**
 * Every active plan at once, whatever the filter shows — a clean slate. Asks for the count to be
 * typed back, because one click emptying every board is the one action here worth friction.
 */
async function archiveAll(): Promise<void> {
  const targets = rows.value
  if (targets.length === 0) return
  try {
    await ElMessageBox.prompt(
      `This archives every active plan — all ${targets.length} of them, not only those the filter shows. ${archive.consequence}\n\nType ${targets.length} to confirm.`,
      'Archive all active plans',
      {
        confirmButtonText: `Archive ${plural(targets.length)}`,
        cancelButtonText: 'Cancel',
        type: 'warning',
        inputPlaceholder: String(targets.length),
        inputValidator: (value: string) => value.trim() === String(targets.length) || `Type ${targets.length} to confirm`,
        customStyle: { whiteSpace: 'pre-line' },
      },
    )
  } catch {
    return
  }
  await apply(archive, targets)
}

/** The plan the archive confirmation is open on (critterstack#76); null when it is closed. */
const archiving = ref<{ slug: string; title: string } | null>(null)
</script>

<template>
  <div class="bm-plans-table">
    <div class="bm-plans-toolbar">
      <el-input v-model="filter" size="small" clearable placeholder="Filter by title or slug" class="bm-plans-filter" />

      <template v-if="selected.length > 0">
        <span class="bm-plans-selected">{{ plural(selected.length) }} selected</span>
        <el-button
          v-for="action in BULK_ACTIONS"
          :key="action.id"
          size="small"
          :type="action.danger ? 'danger' : 'primary'"
          :disabled="busy || applicable(action, selected).length === 0"
          :loading="busy"
          @click="runOnSelection(action)"
        >
          {{ action.label }} {{ applicable(action, selected).length }}
        </el-button>
        <el-button size="small" text :disabled="busy" @click="table?.clearSelection()">Clear</el-button>
      </template>

      <el-button
        class="bm-plans-archive-all"
        size="small"
        type="danger"
        plain
        :disabled="busy || rows.length === 0"
        @click="archiveAll"
      >
        Archive all active plans
      </el-button>
    </div>

    <el-table
      ref="table"
      :data="visible"
      row-key="slug"
      size="small"
      :default-sort="{ prop: 'lastActivityAt', order: 'descending' }"
      empty-text="No plans match"
      @selection-change="onSelection"
    >
      <el-table-column type="selection" width="36" reserve-selection />

      <el-table-column label="Plan" prop="title" sortable min-width="320">
        <template #default="{ row }">
          <div class="bm-plans-cell-plan">
            <span class="bm-plans-dot" :style="{ background: row.color }" />
            <div>
              <router-link v-if="row.valid" :to="{ name: 'plan', params: { slug: row.slug } }" class="bm-plans-title">
                {{ row.title }}
              </router-link>
              <span v-else class="bm-plans-title is-broken">{{ row.title }}</span>
              <div class="bm-plans-slug">{{ row.slug }}</div>
              <div v-if="failures[row.slug]" class="bm-plans-failure">⚠ {{ failures[row.slug] }}</div>
              <IndicatorTip v-if="!row.valid" tip="This plan's document has errors: open the card view to read them"><span class="bm-plans-failure">⚠ errors</span></IndicatorTip>
            </div>
          </div>
        </template>
      </el-table-column>

      <el-table-column label="Done" prop="progress" sortable :sort-method="byProgress" width="150">
        <template #default="{ row }">
          <IndicatorTip v-if="row.done !== null" :tip="`${row.done} of ${row.nodes} nodes done`">
            <div class="bm-plans-progress">
              <el-progress :percentage="Math.round((row.progress ?? 0) * 100)" :show-text="false" :stroke-width="6" />
              <span>{{ row.done }}/{{ row.nodes }}</span>
            </div>
          </IndicatorTip>
          <span v-else class="bm-plans-muted">{{ row.nodes }} nodes</span>
        </template>
      </el-table-column>

      <el-table-column label="Ready" prop="ready" sortable width="80" align="right">
        <template #default="{ row }">{{ row.ready ?? '—' }}</template>
      </el-table-column>

      <el-table-column label="Claimed" prop="claimed" sortable width="90" align="right">
        <template #default="{ row }">
          <IndicatorTip v-if="row.live" tip="An agent is working one of its nodes now"><span class="bm-plans-live" /></IndicatorTip>
          {{ row.claimed ?? '—' }}
        </template>
      </el-table-column>

      <el-table-column label="Needs" min-width="220">
        <template #default="{ row }">
          <PlanNeedCounts v-if="plans.statusOf(row.slug)" :slug="row.slug" :status="plans.statusOf(row.slug)!" compact />
        </template>
      </el-table-column>

      <el-table-column label="Last active" prop="lastActivityAt" sortable :sort-method="byTime" width="130">
        <template #default="{ row }">
          <IndicatorTip :tip="`Its last change: ${formatAbsolute(row.lastActivityAt) ?? 'unknown'}`"><span>{{ activeAgo(row) }}</span></IndicatorTip>
        </template>
      </el-table-column>

      <el-table-column label="" width="100" align="right">
        <template #default="{ row }">
          <button type="button" class="bm-press" data-testid="plan-archive" @click="archiving = { slug: row.slug, title: row.title }">Archive</button>
        </template>
      </el-table-column>
    </el-table>
    <ArchivePlanDialog :plan="archiving" @close="archiving = null" @archived="() => void plans.fetchPlans()" />
  </div>
</template>

<style scoped>
.bm-plans-toolbar {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 10px;
}

.bm-plans-filter {
  width: 260px;
}

.bm-plans-selected {
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-plans-archive-all {
  margin-left: auto;
}

.bm-plans-cell-plan {
  display: flex;
  align-items: flex-start;
  gap: 8px;
}

.bm-plans-dot {
  flex: none;
  width: 10px;
  height: 10px;
  margin-top: 4px;
  border-radius: 50%;
}

.bm-plans-title {
  font-weight: 600;
  color: var(--bm-link);
  text-decoration: none;
}

.bm-plans-title.is-broken {
  color: var(--bm-state-failed);
}

.bm-plans-slug,
.bm-plans-muted {
  font-size: 12px;
  color: var(--cs-neutral-400);
}

.bm-plans-failure {
  font-size: 12px;
  color: var(--bm-state-failed);
}

.bm-plans-progress {
  display: flex;
  align-items: center;
  gap: 8px;
  font-variant-numeric: tabular-nums;
}

.bm-plans-progress .el-progress {
  flex: 1;
}

.bm-plans-live {
  display: inline-block;
  width: 8px;
  height: 8px;
  margin-right: 4px;
  border: 2px solid var(--cs-accent-800);
  border-top-color: var(--cs-accent-300);
  border-radius: 50%;
  animation: bm-spin 0.9s linear infinite;
}

@keyframes bm-spin {
  to {
    transform: rotate(360deg);
  }
}
</style>
