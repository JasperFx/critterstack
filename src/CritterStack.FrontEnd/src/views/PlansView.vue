<script setup lang="ts">
import { bandLink, bandLinkTip } from '@/lib/planBandLink'
import ArchivePlanDialog from '@/components/ArchivePlanDialog.vue'
import PageLoading from '@/components/PageLoading.vue'
import { noPlansYet, startAPlanGuide } from '@/lib/emptyPlans'
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { usePlansStore, type RepositoryPill } from '@/stores/plans-store'
import RepoIcon from '@/components/RepoIcon.vue'
import PlanAgents from '@/components/PlanAgents.vue'
import IndicatorTip from '@/components/IndicatorTip.vue'
import PlanNeedCounts from '@/components/PlanNeedCounts.vue'
import PlansTable from '@/components/PlansTable.vue'
import ArchivedPlans from '@/components/ArchivedPlans.vue'
import { byRecentActivity } from '@/lib/planActivity'
import { formatAbsolute, formatRelative, useNow } from '@/composables/time'

const plans = usePlansStore()
const now = useNow()
const route = useRoute()
const router = useRouter()

/** Cards to read a plan, the table to review many and act on a selection. In the URL, so it is shareable. */
const mode = computed<'cards' | 'table'>({
  get: () => (route.query.view === 'table' ? 'table' : 'cards'),
  set: (value) => void router.replace({ query: { ...route.query, view: value === 'table' ? 'table' : undefined } }),
})

// Statuses carry the activity signals and the claims. They are pushed live
// after this first load, so the list reorders and the spinners move without a poll.
onMounted(() => {
  void plans.fetchPlans().then(() =>
    Promise.all(plans.summaries.filter((p) => p.valid).map((p) => plans.fetchStatus(p.slug))),
  )
})

/** Most recently active first. */
const ordered = computed(() => byRecentActivity(plans.allPlans, plans.statusOf))

/** The repository's name alone — the owner is almost always JasperFx, and the full slug is the tooltip. */
function pillName(pill: RepositoryPill): string {
  if (pill.repository === null) return 'plan'
  return pill.repository.split('/').pop() ?? pill.repository
}

/** What a pill says, in words: its repository (shown by its icon and name), done of total, and the spinner. */
function pillTitle(pill: RepositoryPill): string {
  const what = pill.repository ?? 'plan-level: slices, gates, and publishes no one repository claims'
  return `${what}: ${pill.done} of ${pill.total} done${pill.live ? '; the spinner: an agent is working one of them now' : ''}`
}

function activeAgo(slug: string): string | null {
  const relative = formatRelative(plans.statusOf(slug)?.lastActivityAt, now.value)
  return relative === null ? null : `active ${relative}`
}

/**
 * The first write affordance in the viewer, guarded by a confirm: archiving removes the plan
 * from the active set (its stream stays), and every board stops showing it immediately.
 */
/** The plan the archive confirmation is open on (critterstack#76); null when it is closed. */
const archiving = ref<{ slug: string; title: string } | null>(null)

async function archived(): Promise<void> {
  archives.value++
  await plans.fetchPlans()
}

/** Bumped on every archive, so an open archived list picks the plan up. */
const archives = ref(0)
</script>

<template>
  <div>
    <div class="bm-plans-header">
      <h2>Plans</h2>
      <div class="bm-plans-actions">
        <el-radio-group v-model="mode" size="small">
          <el-radio-button value="cards">Cards</el-radio-button>
          <el-radio-button value="table">Table</el-radio-button>
        </el-radio-group>
      </div>
    </div>

    <PageLoading v-if="!plans.listed" />
    <el-empty v-else-if="plans.allPlans.length === 0" :description="noPlansYet">
      <a :href="startAPlanGuide" target="_blank" rel="noopener">Start a plan</a>
    </el-empty>

    <PlansTable v-else-if="mode === 'table'" />

    <el-card v-for="plan in mode === 'cards' ? ordered : []" :key="plan.slug" class="bm-plan-card">
      <div class="bm-plan-heading">
        <router-link
          v-if="plan.valid"
          :to="{ name: 'plan', params: { slug: plan.slug } }"
          class="bm-plan-title"
        >
          {{ plan.title }}
        </router-link>
        <IndicatorTip v-else tip="This plan's document has errors, listed below: nothing about it can be derived until they are fixed">
          <span class="bm-plan-title bm-plan-broken" data-testid="plan-errors">{{ plan.title }}</span>
        </IndicatorTip>
        <IndicatorTip
          v-if="activeAgo(plan.slug)"
          :tip="`Its last change: ${formatAbsolute(plans.statusOf(plan.slug)?.lastActivityAt) ?? 'unknown'}, an edit, an observation or a claim`"
        >
          <span class="bm-plan-active" data-testid="plan-active">{{ activeAgo(plan.slug) }}</span>
        </IndicatorTip>
      </div>

      <div class="bm-plan-meta">
        {{ plan.slug }}<span v-if="plan.valid"> · {{ plan.nodes }} nodes</span>
        <button type="button" class="bm-press bm-plan-archive" data-testid="plan-archive" @click="archiving = { slug: plan.slug, title: plan.title }">Archive</button>
      </div>

      <!-- Which repositories the plan touches, done/total each. A pill spins while an agent is
           working one of its nodes — never merely because a claim exists: a stalled or orphaned
           claim shows as its health dot below instead. -->
      <div v-if="plans.statusOf(plan.slug)?.repositories?.length" class="bm-plan-pills">
        <!-- A pill opens the plan at its repository's band (critterstack#76). -->
        <IndicatorTip v-for="pill in plans.statusOf(plan.slug)!.repositories" :key="pill.repository ?? '(plan)'" :tip="`${pillTitle(pill)}. ${bandLinkTip(pill.repository)}`">
          <router-link
            :to="bandLink(plan.slug, pill.repository)"
            class="bm-plan-pill"
            data-testid="plan-pill"
            :class="{ 'is-done': pill.done === pill.total, 'is-plan-level': pill.repository === null }"
          >
            <span v-if="pill.live" class="bm-plan-live" data-testid="plan-live" />
            {{ pill.done }}/{{ pill.total }} <RepoIcon :repository="pill.repository" :size="12" /><span class="bm-plan-pill-name">{{ pillName(pill) }}</span>
          </router-link>
        </IndicatorTip>
      </div>

      <PlanNeedCounts v-if="plans.statusOf(plan.slug)" :slug="plan.slug" :status="plans.statusOf(plan.slug)!" />

      <PlanAgents v-if="plans.statusOf(plan.slug)" :status="plans.statusOf(plan.slug)!" />

      <!-- A broken plan file renders WITH its errors — it must not vanish from the board. -->
      <el-alert
        v-if="!plan.valid"
        type="error"
        :closable="false"
        title="This plan document has errors"
      >
        <ul class="bm-plan-errors">
          <li v-for="error in plan.errors" :key="error">{{ error }}</li>
        </ul>
      </el-alert>
    </el-card>

    <ArchivedPlans :version="archives" />
    <ArchivePlanDialog :plan="archiving" @close="archiving = null" @archived="archived" />
  </div>
</template>

<style scoped>
.bm-plans-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.bm-plans-actions {
  display: flex;
  align-items: center;
  gap: 10px;
}

.bm-plan-card {
  margin-bottom: 12px;
}

.bm-plan-heading {
  display: flex;
  align-items: center;
  gap: 10px;
}

.bm-plan-active {
  margin-left: auto;
  font-size: 12px;
  color: var(--bm-menu-text);
  white-space: nowrap;
}

.bm-plan-pills {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-bottom: 6px;
}

.bm-plan-pill {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 1px 8px;
  border-radius: 999px;
  font-size: 12px;
  font-variant-numeric: tabular-nums;
  color: var(--cs-neutral-200);
  background: var(--cs-surface-soft);
  border: 1px solid var(--cs-neutral-800);
  /* A link now (critterstack#76): it opens the plan at its band. */
  text-decoration: none;
}

.bm-plan-pill:hover {
  border-color: var(--el-color-primary);
}

.bm-plan-pill.is-done {
  color: var(--bm-state-passed);
}

.bm-plan-pill.is-plan-level .bm-plan-pill-name {
  font-style: italic;
}

.bm-plan-pill-name {
  color: var(--cs-neutral-400);
}

.bm-plan-live {
  width: 9px;
  height: 9px;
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

.bm-plan-title {
  font-weight: 600;
  color: var(--bm-link);
  text-decoration: none;
}

.bm-plan-broken {
  color: var(--bm-state-failed);
}

.bm-plan-meta {
  font-size: 12px;
  color: var(--bm-menu-text);
  margin: 4px 0 8px;
}

.bm-plan-archive {
  /* A visible control (critterstack#76): the global .bm-press, a little apart from the slug. */
  margin-left: 10px;
  font-size: 12px;
}

.bm-plan-errors {
  margin: 0;
  padding-left: 18px;
}
</style>
