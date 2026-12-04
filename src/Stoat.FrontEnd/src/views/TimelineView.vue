<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import IndicatorTip from '@/components/IndicatorTip.vue'
import RepoIcon from '@/components/RepoIcon.vue'
import ProgressStrip from '@/components/ProgressStrip.vue'
import { formatRelative, useNow } from '@/composables/time'
import { consoleHref } from '@/lib/runConsole'
import { filterTimeline, loadTimeline, timelineChoices, TIMELINE_KINDS, type TimelineFilter, type TimelineLine } from '@/lib/timeline'
import { loadProgress, type Progress } from '@/lib/progress'
import { usePlansStore } from '@/stores/plans-store'

/**
 * The Timeline (critterstack#52): what every agent on this machine did, newest first: progress, runs, claims and reports, commits
 * and PRs, questions. Each line names its agent, repository and plan node, and whether it is an agent's word or observed, as the
 * plan's Activity does. Filters ride the URL. It re-reads on the plan pushes and the run activity the page already hears, and polls
 * for what is pushed nowhere (a progress report, a commit).
 */
const route = useRoute()
const router = useRouter()
const plans = usePlansStore()
const now = useNow()

const lines = ref<TimelineLine[]>([])
const loaded = ref(false)
const progress = ref<Record<string, Progress>>({})
const opened = ref<string | null>(null)

function query(name: string): string | null {
  const value = route.query[name]
  const first = Array.isArray(value) ? value[0] : value
  return typeof first === 'string' && first.length > 0 ? first : null
}

const filter = computed<TimelineFilter>(() => ({ agent: query('agent'), repository: query('repository'), plan: query('plan'), kind: query('kind') }))
const shown = computed(() => filterTimeline(lines.value, filter.value))
const choices = computed(() => timelineChoices(lines.value))

function setFilter(name: keyof TimelineFilter, value: string | null): void {
  void router.replace({ query: { ...route.query, [name]: value ?? undefined } })
}

async function refresh(): Promise<void> {
  const read = await loadTimeline()
  if (read) lines.value = read
  loaded.value = true
}

/** A progress line opens its tree: the progress, read when it is opened. */
async function toggle(line: TimelineLine): Promise<void> {
  if (!line.progress) return
  const key = `${line.progress}|${line.at}`
  opened.value = opened.value === key ? null : key
  if (opened.value === null) return
  const read = await loadProgress(fetch, { state: 'all' })
  progress.value = Object.fromEntries((read ?? []).map((x) => [x.id, x]))
}

function when(at: string): string {
  return formatRelative(at, now.value) ?? ''
}

let debounce: ReturnType<typeof setTimeout> | null = null
function soon(): void {
  if (debounce !== null) clearTimeout(debounce)
  debounce = setTimeout(() => void refresh(), 500)
}

// A claim, a report or a run moving is pushed as a plan's status or a node's run activity; a progress report or a commit is not.
watch(() => plans.statuses, soon)
watch(() => plans.runActivity, soon)

let timer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  void refresh()
  timer = setInterval(() => void refresh(), 15_000)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
  if (debounce !== null) clearTimeout(debounce)
})
</script>

<template>
  <div class="bm-timeline">
    <h2>Timeline</h2>
    <div class="bm-timeline-filters">
      <el-select :model-value="filter.agent" placeholder="every agent" clearable size="small" data-testid="filter-agent" @update:model-value="(v: string) => setFilter('agent', v || null)">
        <el-option v-for="agent in choices.agents" :key="agent" :value="agent" :label="agent" />
      </el-select>
      <el-select :model-value="filter.repository" placeholder="every repository" clearable size="small" data-testid="filter-repository" @update:model-value="(v: string) => setFilter('repository', v || null)">
        <el-option v-for="repository in choices.repositories" :key="repository" :value="repository" :label="repository" />
      </el-select>
      <el-select :model-value="filter.plan" placeholder="every plan" clearable size="small" data-testid="filter-plan" @update:model-value="(v: string) => setFilter('plan', v || null)">
        <el-option v-for="plan in choices.plans" :key="plan" :value="plan" :label="plan" />
      </el-select>
      <el-select :model-value="filter.kind" placeholder="every kind" clearable size="small" data-testid="filter-kind" @update:model-value="(v: string) => setFilter('kind', v || null)">
        <el-option v-for="kind in TIMELINE_KINDS" :key="kind.value" :value="kind.value" :label="kind.label" />
      </el-select>
    </div>

    <el-empty v-if="loaded && shown.length === 0" :description="lines.length === 0 ? 'Nothing yet: no agent has claimed, reported, run or committed anything here' : 'Nothing matches these filters'" />

    <ol class="bm-timeline-lines">
      <li v-for="(line, index) in shown" :key="`${line.at}|${line.kind}|${index}`" class="bm-timeline-line" :data-kind="line.kind" :data-tone="line.tone ?? undefined" data-testid="timeline-line">
        <span class="bm-timeline-when">{{ when(line.at) }}</span>
        <IndicatorTip :tip="line.provenance === 'observed' ? 'Observed: critterstack saw it' : 'Asserted: an agent or a person said so'">
          <span class="bm-timeline-provenance" :data-provenance="line.provenance">{{ line.provenance === 'observed' ? '◉' : '✎' }}</span>
        </IndicatorTip>
        <span class="bm-timeline-kind">{{ line.kind }}</span>
        <span class="bm-timeline-summary">
          <button v-if="line.progress" type="button" class="bm-link-button" data-testid="open-progress" @click="toggle(line)">{{ line.summary }}</button>
          <a v-else-if="line.run" :href="consoleHref(line.link ?? `/runs/${line.run}`)">{{ line.summary }}</a>
          <a v-else-if="line.link" :href="line.link" target="_blank" rel="noopener">{{ line.summary }}</a>
          <template v-else>{{ line.summary }}</template>
        </span>
        <span class="bm-timeline-where">
          <router-link v-if="line.session" :to="{ name: 'agent', params: { sessionId: line.session } }" class="bm-timeline-agent">{{ line.agent ?? line.session.slice(0, 8) }}</router-link>
          <span v-else-if="line.agent" class="bm-timeline-agent">{{ line.agent }}</span>
          <span v-if="line.repository" class="bm-timeline-repo"><RepoIcon :repository="line.repository" :size="12" />{{ line.repository }}</span>
          <router-link v-if="line.plan && line.node" :to="{ name: 'plan-node', params: { slug: line.plan, nodeId: line.node } }" class="bm-timeline-node">{{ line.plan }}/{{ line.node }}</router-link>
        </span>
        <div v-if="line.progress && opened === `${line.progress}|${line.at}` && progress[line.progress]" class="bm-timeline-tree" data-testid="progress-tree">
          <ProgressStrip :progress="[progress[line.progress]!]" />
          <ul>
            <li v-for="step in progress[line.progress]!.steps" :key="step.id" :data-state="step.state">
              {{ step.title }} · {{ step.state }}<template v-if="step.total"> · {{ step.done ?? 0 }}/{{ step.total }}</template>
              <ul v-if="step.steps?.length">
                <li v-for="child in step.steps" :key="child.id" :data-state="child.state">
                  {{ child.title }} · {{ child.state }}<template v-if="child.total"> · {{ child.done ?? 0 }}/{{ child.total }}</template>
                </li>
              </ul>
            </li>
          </ul>
        </div>
      </li>
    </ol>
  </div>
</template>

<style scoped>
.bm-timeline-filters {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 12px;
}

.bm-timeline-filters .el-select {
  width: 200px;
}

.bm-timeline-lines {
  margin: 0;
  padding: 0;
  list-style: none;
}

.bm-timeline-line {
  display: grid;
  grid-template-columns: 90px 18px 70px minmax(0, 1fr) auto;
  gap: 4px 10px;
  align-items: baseline;
  padding: 6px 8px;
  border-bottom: 1px solid var(--bm-divider);
  font-size: 13px;
}

.bm-timeline-line[data-tone='failed'] .bm-timeline-summary {
  color: var(--bm-state-failed);
}

.bm-timeline-line[data-tone='empty'] .bm-timeline-summary {
  color: var(--bm-state-retrying);
}

.bm-timeline-when,
.bm-timeline-kind {
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-timeline-provenance[data-provenance='observed'] {
  color: var(--bm-state-passed);
}

.bm-timeline-where {
  display: flex;
  gap: 10px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
  white-space: nowrap;
}

.bm-timeline-repo {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.bm-timeline-tree {
  grid-column: 4 / -1;
  font-size: 12px;
}

.bm-timeline-tree li[data-state='failed'] {
  color: var(--bm-state-failed);
}
</style>
