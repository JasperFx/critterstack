<script setup lang="ts">
import PageLoading from '@/components/PageLoading.vue'
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import IndicatorTip from '@/components/IndicatorTip.vue'
import RepoIcon from '@/components/RepoIcon.vue'
import ProgressStrip from '@/components/ProgressStrip.vue'
import { formatRelative, useNow } from '@/composables/time'
import { consoleHref } from '@/lib/runConsole'
import { agentWords, filterTimeline, foldTimeline, loadTimeline, plansOf, stripeTip, timelineChoices, timelinePlans, TIMELINE_KINDS, type TimelineFilter, type TimelineLine } from '@/lib/timeline'
import { loadProgress, type Progress } from '@/lib/progress'
import { usePlansStore } from '@/stores/plans-store'
import { verdictTip } from '@/lib/indicatorTips'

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
/** A session's runs that follow one another fold into one line (critterstack#67), which opens to its suites. */
const rows = computed(() => foldTimeline(shown.value))
const openedFolds = ref<Set<string>>(new Set())
function foldKey(line: TimelineLine): string {
  return `${line.session}|${line.at}|${line.run}`
}
function toggleFold(line: TimelineLine): void {
  const next = new Set(openedFolds.value)
  const key = foldKey(line)
  if (next.has(key)) next.delete(key)
  else next.add(key)
  openedFolds.value = next
}

/** The outcome as a word, coloured; the provenance mark beside it stays neutral (critterstack#67: a green ◉ read as a pass). */
const OUTCOME: Record<string, string> = { passed: 'passed', failed: 'failed', running: 'running', empty: 'no tests ran' }
const choices = computed(() => timelineChoices(lines.value))
/** Every active plan, by title with its colour (critterstack#76): the plan filter's options and the legend. */
const planChoices = computed(() => timelinePlans(plans.summaries))
const colorOf = computed(() => new Map(planChoices.value.map((x) => [x.slug, x.color])))
/** The plans of a line that the page knows a colour for: none, and the line has no stripe. */
function stripePlans(line: TimelineLine): string[] {
  return plansOf(line).filter((x) => colorOf.value.has(x))
}
/** One plan is its colour; a session's line tied to several splits the stripe between them. */
function stripeBackground(line: TimelineLine): string {
  const colors = stripePlans(line).map((x) => colorOf.value.get(x)!)
  if (colors.length === 1) return colors[0]!
  const step = 100 / colors.length
  return `linear-gradient(to bottom, ${colors.map((c, i) => `${c} ${i * step}% ${(i + 1) * step}%`).join(', ')})`
}
/** The stripe opens the node, as the plan/node link did; a line tied to a plan and no node opens the plan. */
function stripeTarget(line: TimelineLine) {
  return line.plan && line.node
    ? { name: 'plan-node', params: { slug: line.plan, nodeId: line.node } }
    : { name: 'plan', params: { slug: stripePlans(line)[0]! } }
}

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
  void plans.fetchPlans()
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
        <el-option v-for="plan in planChoices" :key="plan.slug" :value="plan.slug" :label="plan.title">
          <span class="bm-timeline-swatch" :style="{ background: plan.color }" />{{ plan.title }}
        </el-option>
      </el-select>
      <el-select :model-value="filter.kind" placeholder="every kind" clearable size="small" data-testid="filter-kind" @update:model-value="(v: string) => setFilter('kind', v || null)">
        <el-option v-for="kind in TIMELINE_KINDS" :key="kind.value" :value="kind.value" :label="kind.label" />
      </el-select>
    </div>

    <ul v-if="planChoices.length" class="bm-timeline-legend" data-testid="timeline-legend">
      <li v-for="plan in planChoices" :key="plan.slug" :data-plan="plan.slug">
        <span class="bm-timeline-swatch" :style="{ background: plan.color }" />{{ plan.title }}
      </li>
    </ul>

    <PageLoading v-if="!loaded" />
    <el-empty v-else-if="shown.length === 0" :description="lines.length === 0 ? 'Nothing yet: no agent has claimed, reported, run or committed anything here' : 'Nothing matches these filters'" />

    <ol class="bm-timeline-lines">
      <template v-for="(row, index) in rows" :key="row.folded ? `fold|${foldKey(row.first)}` : `${row.line.at}|${row.line.kind}|${index}`">
      <li v-if="row.folded" class="bm-timeline-line" data-kind="run" :data-tone="row.tone" data-testid="timeline-fold">
        <span class="bm-timeline-stripe-cell">
          <IndicatorTip v-if="stripePlans(row.first).length" :tip="stripeTip(row.first, planChoices)" placement="right">
            <router-link :to="stripeTarget(row.first)" class="bm-timeline-stripe" data-testid="timeline-stripe" :style="{ background: stripeBackground(row.first) }" />
          </IndicatorTip>
        </span>
        <span class="bm-timeline-when">{{ when(row.first.at) }}</span>
        <IndicatorTip tip="Observed: critterstack saw it">
          <span class="bm-timeline-provenance" data-provenance="observed">◉</span>
        </IndicatorTip>
        <span class="bm-timeline-kind">runs</span>
        <span class="bm-timeline-summary">
          <IndicatorTip :tip="verdictTip(row.tone)"><span class="bm-timeline-outcome" :data-tone="row.tone">{{ OUTCOME[row.tone] }}</span></IndicatorTip>
          <!-- A disclosure line like the others (critterstack#74), never a big centred button. -->
          <button
            type="button"
            class="bm-timeline-disclosure"
            data-testid="open-fold"
            :aria-expanded="openedFolds.has(foldKey(row.first))"
            @click="toggleFold(row.first)"
          >{{ openedFolds.has(foldKey(row.first)) ? '▾' : '▸' }} {{ row.summary }}</button>
        </span>
        <span class="bm-timeline-where">
          <IndicatorTip :tip="row.first.agent ? row.first.session! : `A session critterstack never saw: ${row.first.session}`">
            <router-link :to="{ name: 'agent', params: { sessionId: row.first.session! } }" class="bm-timeline-agent">{{ agentWords(row.first) }}</router-link>
          </IndicatorTip>
          <span v-if="row.first.repository" class="bm-timeline-repo"><RepoIcon :repository="row.first.repository" :size="12" />{{ row.first.repository }}</span>
        </span>
        <ul v-if="openedFolds.has(foldKey(row.first))" class="bm-timeline-tree" data-testid="fold-runs">
          <li v-for="run in row.runs" :key="run.run ?? run.at" :data-tone="run.tone ?? undefined">
            <IndicatorTip :tip="verdictTip(run.tone ?? '')"><span class="bm-timeline-outcome" :data-tone="run.tone ?? undefined">{{ OUTCOME[run.tone ?? ''] ?? '' }}</span></IndicatorTip>
            <a :href="consoleHref(run.link ?? `/runs/${run.run}`)">{{ run.summary }}</a>
            <span class="bm-timeline-when"> · {{ when(run.at) }}</span>
          </li>
        </ul>
      </li>
      <template v-else>
      <li v-for="line in [row.line]" :key="`${line.at}|${line.kind}`" class="bm-timeline-line" :data-kind="line.kind" :data-tone="line.tone ?? undefined" data-testid="timeline-line">
        <span class="bm-timeline-stripe-cell">
          <IndicatorTip v-if="stripePlans(line).length" :tip="stripeTip(line, planChoices)" placement="right">
            <router-link :to="stripeTarget(line)" class="bm-timeline-stripe" data-testid="timeline-stripe" :style="{ background: stripeBackground(line) }" />
          </IndicatorTip>
        </span>
        <span class="bm-timeline-when">{{ when(line.at) }}</span>
        <IndicatorTip :tip="line.provenance === 'observed' ? 'Observed: critterstack saw it' : 'Asserted: an agent or a person said so'">
          <span class="bm-timeline-provenance" :data-provenance="line.provenance">{{ line.provenance === 'observed' ? '◉' : '✎' }}</span>
        </IndicatorTip>
        <span class="bm-timeline-kind">{{ line.kind }}</span>
        <span class="bm-timeline-summary">
          <IndicatorTip v-if="line.tone && OUTCOME[line.tone]" :tip="verdictTip(line.tone)"><span class="bm-timeline-outcome" :data-tone="line.tone" data-testid="line-outcome">{{ OUTCOME[line.tone] }}</span></IndicatorTip>
          <button v-if="line.progress" type="button" class="bm-link-button" data-testid="open-progress" @click="toggle(line)">{{ line.summary }}</button>
          <a v-else-if="line.run" :href="consoleHref(line.link ?? `/runs/${line.run}`)">{{ line.summary }}</a>
          <a v-else-if="line.link" :href="line.link" target="_blank" rel="noopener">{{ line.summary }}</a>
          <template v-else>{{ line.summary }}</template>
        </span>
        <span class="bm-timeline-where">
          <IndicatorTip v-if="line.session" :tip="line.agent ? line.session : `A session critterstack never saw: ${line.session}`">
            <router-link :to="{ name: 'agent', params: { sessionId: line.session } }" class="bm-timeline-agent">{{ agentWords(line) }}</router-link>
          </IndicatorTip>
          <span v-else-if="line.agent" class="bm-timeline-agent">{{ line.agent }}</span>
          <span v-if="line.repository" class="bm-timeline-repo"><RepoIcon :repository="line.repository" :size="12" />{{ line.repository }}</span>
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
      </template>
      </template>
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
  grid-template-columns: 4px 90px 18px 70px minmax(0, 1fr) auto;
  gap: 4px 10px;
  align-items: baseline;
  padding: 6px 8px;
  border-bottom: 1px solid var(--bm-divider);
  font-size: 13px;
}

.bm-timeline-disclosure {
  display: inline;
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  color: inherit;
  text-align: left;
  cursor: pointer;
}

.bm-timeline-disclosure:hover {
  color: var(--bm-link);
}

.bm-timeline-outcome {
  margin-right: 6px;
  font-size: 11px;
  font-weight: 600;
}

.bm-timeline-outcome[data-tone='passed'] { color: var(--bm-state-passed); }
.bm-timeline-outcome[data-tone='failed'] { color: var(--bm-state-failed); }
.bm-timeline-outcome[data-tone='running'] { color: var(--bm-state-running); }
.bm-timeline-outcome[data-tone='empty'] { color: var(--bm-state-retrying); }

.bm-timeline-when,
.bm-timeline-kind {
  font-size: 11px;
  color: var(--cs-neutral-500);
}

.bm-timeline-provenance {
  /* Neutral on purpose (critterstack#67): it says observed or asserted, never how anything went. */
  color: var(--cs-neutral-500);
}

.bm-timeline-where {
  display: flex;
  gap: 10px;
  font-size: 12px;
  color: var(--cs-neutral-400);
  white-space: nowrap;
}

.bm-timeline-stripe-cell {
  /* The plan's colour down the line's left edge (critterstack#76); a line tied to no plan leaves it empty. */
  align-self: stretch;
  display: flex;
  margin: -6px 0;
}

.bm-timeline-stripe-cell :deep(.bm-tip) {
  align-items: stretch;
  height: 100%;
}

.bm-timeline-stripe {
  display: block;
  width: 4px;
  min-height: 100%;
  border-radius: 2px;
}

.bm-timeline-legend {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 12px;
  margin: 0 0 10px;
  padding: 0;
  list-style: none;
  font-size: 12px;
  color: var(--cs-neutral-500);
}

.bm-timeline-swatch {
  display: inline-block;
  width: 10px;
  height: 10px;
  margin-right: 6px;
  border-radius: 2px;
  vertical-align: -1px;
}

.bm-timeline-repo {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.bm-timeline-tree {
  grid-column: 5 / -1;
  font-size: 12px;
}

.bm-timeline-tree li[data-state='failed'] {
  color: var(--bm-state-failed);
}
</style>
