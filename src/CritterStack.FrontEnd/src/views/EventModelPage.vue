<script setup lang="ts">
import PageLoading from '@/components/PageLoading.vue'
import IndicatorTip from '@/components/IndicatorTip.vue'
/**
 * The Event Model page (issue #108): renders the pushed descriptor through the shared
 * @jasperfx/event-model-vue renderer — the same component CritterWatch consumes, which is what
 * makes "the same descriptor renders identically in both viewers" true by construction —
 * colours slices from a run's evidence (issue #107), and drills down from a clicked slice to
 * its bound scenarios — each shown as it is written (the given / when / then its body states, when the model
 * carries one) and as it ran (the same component the run page uses), and linked to its own page.
 */
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  EventModelView,
  viewportFromQuery,
  viewportToQuery,
  type EventModelElement,
  type EventModelSliceDescriptor,
  type ViewportState
} from '@jasperfx/event-model-vue'
import '@jasperfx/event-model-vue/style.css'
import {
  outcomesFor,
  outcomeOf,
  rowsOf,
  patternLabel,
  patternViolationsOf,
  sliceFor,
  undeclaredTouches,
  useEventModelStore
} from '@/stores/event-model-store'
import { useRunsStore, type RunState, type ScenarioState } from '@/stores/runs-store'
import SpecificationView from '@/components/SpecificationView.vue'
import SpecificationPreview from '@/components/SpecificationPreview.vue'
import { bodyOf, ruleOf, type SpecificationBody } from '@/lib/specificationBody'
import ModelWarningItem from '@/components/ModelWarningItem.vue'
import { bySlice, forSlice, open as openWarnings, toolLabel } from '@/lib/modelWarnings'
import { halfLabel, halfOrigin, removeHalf, staleBanner, type EventModelHalf } from '@/lib/modelHalves'
import { displayModelName, groupChoices, runSpeaksFor } from '@/lib/modelChoices'
import { ElMessage, ElMessageBox } from 'element-plus'
import { specHref } from '@/lib/specLinks'

const model = useEventModelStore()
const runs = useRunsStore()
const route = useRoute()
const router = useRouter()

/** A single string from a query value, or null — a hand-edited URL can hold an array or nothing. */
function queryString(name: string): string | null {
  const value = route?.query?.[name]
  const first = Array.isArray(value) ? value[0] : value
  return typeof first === 'string' && first.length > 0 ? first : null
}

onMounted(() => {
  // `?model=` names the model a link or the picker chose (critterstack#58); else the one the server serves bare.
  const named = queryString('model')
  if (named !== model.chosen) void model.choose(named)
  else if (model.status === 'idle') void model.load()
  void model.loadWarnings()
  void model.loadHalves()
  void model.loadChoices()
})

// ---------------------------------------------------------------- the model picker (critterstack#58)

const pickerGroups = computed(() => groupChoices(model.choices))

function halvesWord(count: number): string {
  return `${count} ${count === 1 ? 'half' : 'halves'}`
}

async function pickModel(name: string) {
  selectedRunId.value = null
  drilled.value = null
  await router.replace({ query: { ...route.query, model: name, run: undefined, spec: undefined, slice: undefined } })
  await model.choose(name)
}

async function forgetModel() {
  const name = model.descriptor?.name
  if (!name) return
  try {
    await ElMessageBox.confirm(
      `Every half of ${displayModelName(name)} (${halvesWord(model.shownHalves.length)}) is taken out, and the model leaves this list. A producer that pushes again brings its half back.`,
      'Forget this model?',
      { confirmButtonText: 'Forget it', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  const failed = await model.forget(name)
  if (failed.length > 0) ElMessage.error(`Not every half went: ${failed.join('; ')}`)
  showHalves.value = false
  await router.replace({ query: { ...route.query, model: undefined } })
}

// ---------------------------------------------------------------- the producers' halves

const showHalves = ref(false)
const banner = computed(() => staleBanner(model.shownHalves.filter((half) => half.stale !== null)))

async function dropHalf(half: EventModelHalf) {
  try {
    await ElMessageBox.confirm(
      `${halfLabel(half)} (${half.slices} slice${half.slices === 1 ? '' : 's'}, pushed ${new Date(half.publishedAt).toLocaleString()}) leaves the model. Its next push brings it back.`,
      'Remove this half?',
      { confirmButtonText: 'Remove', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  const sent = await removeHalf(half)
  if (!sent.ok) ElMessage.error(`Not removed: ${sent.reason}`)
  await Promise.all([model.refresh(), model.loadHalves()])
}

// ---------------------------------------------------------------- the tools' warnings

const showWarnings = ref(false)
const showDismissed = ref(false)
const openCount = computed(() => openWarnings(model.warnings).length)
const listedWarnings = computed(() =>
  bySlice(showDismissed.value ? model.warnings.warnings : openWarnings(model.warnings)),
)
const drilledWarnings = computed(() => forSlice(model.warnings, drilled.value?.name))

/** A warning's slice, opened in the drill-down, when the model has it. */
function openSliceNamed(name: string) {
  const slice = model.slices.find((s) => s.name === name)
  if (!slice) return
  showWarnings.value = false
  drilled.value = slice
}

// Evidence source: newest run first, user-switchable. The join is by spec identity, so any
// run of the bound suite colours the canvas; an empty box means design-time only.
// A link from a run names it with `?run=`, so the canvas is coloured from the run the
// reader came from rather than whichever happens to be newest.
const selectedRunId = ref<string | null>(queryString('run'))
// Only runs that are evidence for the model on screen: one of their scenarios is a specification it binds (critterstack#58).
const boundIdentities = computed(() => new Set(model.slices.flatMap((slice) => (slice.specifications ?? []).map((spec) => spec.identity))))
const runChoices = computed<RunState[]>(() =>
  [...runs.allRuns]
    .filter((run) => runSpeaksFor(run.scenarios, boundIdentities.value))
    .sort((a, b) => (b.startedAt ?? '').localeCompare(a.startedAt ?? ''))
)
const evidenceRun = computed<RunState | undefined>(() =>
  selectedRunId.value ? runs.runById(selectedRunId.value) : runChoices.value[0]
)

const sliceOutcomes = computed(() =>
  evidenceRun.value ? outcomesFor(model.descriptor, evidenceRun.value.scenarios) : undefined
)

// ---------------------------------------------------------------- drill-down

const drilled = ref<EventModelSliceDescriptor | null>(null)

/**
 * The specification a link arrived for: `?spec={Feature}/{Scenario}` opens the drill-down
 * on the slice that binds it and marks that spec. The model may not be loaded yet on a hard
 * navigation, so this waits for it rather than reading once.
 */
const arrivedFor = ref<string | null>(queryString('spec'))

/** A plan's slice card links here with `?slice=Name`, to that slice's drill-down and its warnings. */
const arrivedForSlice = ref<string | null>(queryString('slice'))

watch(
  () => model.descriptor,
  () => {
    if (!arrivedForSlice.value || drilled.value) return
    const slice = model.slices.find((s) => s.name === arrivedForSlice.value)
    if (slice) drilled.value = slice
  },
  { immediate: true }
)

watch(
  () => model.descriptor,
  (descriptor) => {
    if (!arrivedFor.value || drilled.value) return
    const owner = sliceFor(descriptor, arrivedFor.value)
    if (owner) drilled.value = owner
  },
  { immediate: true }
)

function closeDrill() {
  drilled.value = null
  if (arrivedForSlice.value && router && route) {
    arrivedForSlice.value = null
    const query = { ...route.query }
    delete query.slice
    void router.replace({ query }).catch(() => {})
  }
  if (!arrivedFor.value) return
  arrivedFor.value = null
  // The spec the reader arrived for is spent once the drawer closes; leaving it in the URL would
  // reopen the drawer on the next reload of a canvas the reader has moved on from.
  if (router && route) {
    const query = { ...route.query }
    delete query.spec
    void router.replace({ query }).catch(() => {})
  }
}

function openSlice(slice: EventModelSliceDescriptor) {
  drilled.value = slice
}

// A click on any card drills into the slice that owns it — the element ids on the wire are
// unique per slice, so ownership is a lookup, not a parse.
function openElement(element: EventModelElement) {
  const owner = model.slices.find((s) => (s.elements ?? []).some((e) => e.id === element.id))
  if (owner) drilled.value = owner
}

interface BoundSpec {
  identity: string
  scenario: ScenarioState | undefined
  /** The method's rows when it ran as a data-driven specification; empty otherwise. */
  rows: ScenarioState[]
  /** The verdict: the rows' folded when there are any, else the scenario's own. */
  outcome: string | null
  undeclared: string[]
  /** The example the specification states (jasperfx#1300), when the model carries it: a preview needing no run. */
  body: SpecificationBody | null
  rule: string | null
}

const boundSpecs = computed<BoundSpec[]>(() =>
  (drilled.value?.specifications ?? []).map((spec) => {
    const scenarios = evidenceRun.value?.scenarios ?? {}
    const scenario = scenarios[spec.identity]
    return {
      identity: spec.identity,
      scenario,
      rows: rowsOf(scenarios, spec.identity),
      outcome: outcomeOf(scenarios, spec.identity),
      undeclared: drilled.value ? undeclaredTouches(drilled.value, scenario) : [],
      body: bodyOf(spec),
      rule: ruleOf(spec)
    }
  })
)

function verdictType(outcome: string | null | undefined): 'success' | 'danger' | 'warning' | 'info' {
  if (!outcome) return 'warning' // not run (or still running) — the drift colour
  if (outcome === 'CleanPass') return 'success'
  // bobcat#545: an Acceptance spec not yet passing is unfinished work, not a red build.
  if (outcome === 'PassOnRetry' || outcome === 'AcceptanceFailing') return 'warning'
  return 'danger'
}

function verdictLabel(outcome: string | null | undefined): string {
  if (outcome === 'AcceptanceFailing') return 'acceptance: failing'
  return outcome ?? 'not run'
}

// ---------------------------------------------------------------- viewport in the URL (#296)
//
// The renderer reports where the reader is; the PAGE decides that "where" belongs in the route
// query. That split is deliberate — a host embedding the canvas in a dashboard tile wants none of
// this, and a URL is the console's own idea of persistence — but the *encoding* comes from the
// package (`viewportToQuery`/`viewportFromQuery`) so a Bobcat link and a CritterWatch link to
// "CreditWallet, focused" mean the same thing.
//
// The payoff is the one the issue names: a link to a part of a 106-slice model can be pasted into
// a PR, and the reader lands on the same view rather than on the far left of a 10,000px canvas.

/**
 * Read once, on mount. Not a `watch` on the query: the canvas writes the query as the reader moves,
 * and a watch that fed it back would fight the reader for the scroll position.
 */
const initialViewport = computed(() => viewportFromQuery(route?.query as Record<string, unknown>))

/**
 * Leading-edge, then at most one write per {@link URL_COOLDOWN_MS}.
 *
 * The canvas reports every scroll frame, honestly — it does not get to decide what a host finds
 * expensive. A URL write per frame is expensive: `history.replaceState` is rate-limited by the
 * browser (Safari drops calls past ~100 in 30 seconds), and a single drag across a 106-slice model
 * is several hundred. Leading edge so a discrete action — focus, a zoom button, Esc — still lands
 * in the URL immediately; trailing so a drag ends up at the place it finished.
 */
const URL_COOLDOWN_MS = 100
let cooling: ReturnType<typeof setTimeout> | null = null
let pending: ViewportState | null = null

function writeViewport(viewport: ViewportState) {
  const query = { ...route.query, ...viewportToQuery(viewport) }
  // The package omits an absent focus/selection rather than writing empty keys, so they are cleared
  // here instead — otherwise clearing a focus would leave its crumb in the URL for ever.
  if (!viewport.focus) delete (query as Record<string, unknown>).focus
  if (!viewport.selection) delete (query as Record<string, unknown>).sel

  // `replace`, never `push`: a wheel zoom is not a navigation, and pushing one would make Back
  // walk the reader through every notch of it.
  void router.replace({ query }).catch(() => {
    // A navigation cancelled by a newer one is the normal case while someone is dragging.
  })
}

function onViewportChange(viewport: ViewportState) {
  if (!router || !route) return

  if (cooling) {
    pending = viewport
    return
  }

  writeViewport(viewport)
  cooling = setTimeout(() => {
    cooling = null
    const last = pending
    pending = null
    if (last) onViewportChange(last)
  }, URL_COOLDOWN_MS)
}

onBeforeUnmount(() => {
  if (cooling) clearTimeout(cooling)
})
</script>

<template>
  <div>
    <div class="bm-em-header">
      <h2>Event Model<span v-if="model.descriptor" data-testid="model-name"> — {{ displayModelName(model.descriptor.name) }}</span></h2>
      <!-- Which model: grouped by the repository its halves came from, each with its slices, halves and last push (critterstack#58). -->
      <el-select
        v-if="model.choices.length > 1"
        :model-value="model.descriptor?.name ?? null"
        placeholder="model"
        size="small"
        filterable
        class="bm-em-model-select"
        data-testid="model-picker"
        @update:model-value="(v: string) => void pickModel(v)"
      >
        <el-option-group v-for="group in pickerGroups" :key="group.label" :label="group.label">
          <el-option
            v-for="choice in group.models"
            :key="`${group.label}/${choice.name}`"
            :value="choice.name"
            :label="displayModelName(choice.name)"
          >
            <span>{{ displayModelName(choice.name) }}</span>
            <span class="bm-em-model-facts">
              {{ choice.slices }} slice{{ choice.slices === 1 ? '' : 's' }} · {{ halvesWord(choice.halves) }} · {{ new Date(choice.lastPushedAt).toLocaleString() }}<template v-if="choice.stale > 0"> · {{ choice.stale }} stale</template>
            </span>
          </el-option>
        </el-option-group>
      </el-select>
      <!-- Which run's evidence colours it: only this model's runs. -->
      <el-select
        v-if="runChoices.length > 0"
        :model-value="evidenceRun?.runId ?? null"
        placeholder="run evidence"
        size="small"
        class="bm-em-run-select"
        data-testid="evidence-run"
        @update:model-value="(v: string) => (selectedRunId = v)"
      >
        <el-option
          v-for="run in runChoices"
          :key="run.runId"
          :value="run.runId"
          :label="`${run.suite} — ${new Date(run.startedAt).toLocaleString()}`"
        />
      </el-select>
      <!-- the producers' halves this model is merged from. -->
      <IndicatorTip v-if="model.shownHalves.length > 0" :tip="banner ? 'The producers this model is merged from, and at least one of them is stale: open to see which' : 'The producers this model is merged from, each pushing its half'">
        <el-button
          size="small"
          :type="banner ? 'warning' : 'default'"
          plain
          data-testid="open-halves"
          @click="showHalves = true"
        >
          {{ halvesWord(model.shownHalves.length) }}
        </el-button>
      </IndicatorTip>
      <!-- what the scaffold and the import could not decide, to work through and clear. -->
      <IndicatorTip v-if="model.warnings.sources.length > 0" tip="What the scaffold and the import could not decide: fixing and re-running clears one, or a person dismisses it">
        <el-button
          size="small"
          :type="openCount > 0 ? 'warning' : 'default'"
          plain
          data-testid="open-warnings"
          @click="showWarnings = true"
        >
          ⚠ {{ openCount }} warning{{ openCount === 1 ? '' : 's' }}
        </el-button>
      </IndicatorTip>
    </div>

    <el-alert v-if="banner" type="warning" :closable="false" class="bm-em-stale" data-testid="stale-halves">
      {{ banner }}
      <el-button size="small" text @click="showHalves = true">review the halves</el-button>
    </el-alert>

    <PageLoading v-if="model.status === 'idle' || (model.status === 'loading' && !model.descriptor)" />
    <el-empty
      v-else-if="model.status === 'absent'"
      data-testid="event-model-absent"
      description="No Event Model has been published yet."
    >
      <p class="bm-em-hint">
        Push one with
        <code>curl -X PUT --data @event-model.json http://localhost:5525/api/event-model</code>
        — the file Wolverine's <code>event-model</code> export writes — or run a Bobcat spec suite: it reports its
        half to 5525, critterstack's address, by default.
      </p>
    </el-empty>

    <el-alert
      v-else-if="model.status === 'error'"
      type="error"
      title="Could not load the Event Model."
      :closable="false"
    />

    <EventModelView
      v-else-if="model.descriptor"
      class="bm-em-canvas"
      :descriptor="model.descriptor"
      :slice-outcomes="sliceOutcomes"
      :initial-viewport="initialViewport"
      @slice-click="openSlice"
      @element-click="openElement"
      @viewport-change="onViewportChange"
    />

    <el-drawer
      :model-value="drilled !== null"
      :title="drilled?.name"
      size="40%"
      @close="closeDrill"
    >
      <div v-if="drilled" data-testid="slice-drilldown">
        <div v-if="drilledWarnings.length > 0" class="bm-em-warnings" data-testid="slice-warnings">
          <ModelWarningItem v-for="view in drilledWarnings" :key="view.warning.key" :view="view" @changed="model.loadWarnings()" />
        </div>
        <!-- jasperfx#1003: a Query slice is a read in its own right, and says what it may not do. -->
        <div class="bm-em-pattern">
          <el-tag size="small" type="info" :data-pattern="drilled.pattern ?? undefined" data-testid="slice-pattern">
            {{ patternLabel(drilled.pattern) }}
          </el-tag>
        </div>
        <el-alert
          v-for="violation in patternViolationsOf(drilled)"
          :key="`${violation.role}:${violation.text}`"
          type="warning"
          :closable="false"
          :title="violation.text"
          class="bm-em-violation"
          data-testid="pattern-violation"
        />
        <p v-if="boundSpecs.length === 0" class="bm-em-nospec" data-testid="no-specs">
          No specification is bound to this slice — the orange of drift colouring.
        </p>

        <div
          v-for="bound in boundSpecs"
          :key="bound.identity"
          class="bm-em-spec"
          :data-spec="bound.identity"
          :data-arrived="bound.identity === arrivedFor ? 'true' : undefined"
        >
          <div class="bm-em-spec-title">
            <!-- Slice → specification: the rendered spec, on a page of its own. -->
            <router-link
              v-if="bound.scenario && evidenceRun"
              :to="specHref(evidenceRun.runId, bound.identity)"
              class="bm-em-spec-link"
              data-testid="open-spec"
            >
              {{ bound.identity }}
            </router-link>
            <template v-else>{{ bound.identity }}</template>
            <el-tag size="small" :type="verdictType(bound.outcome)" data-testid="spec-verdict">
              {{ verdictLabel(bound.outcome) }}
            </el-tag>
          </div>

          <!-- the method ran as rows; each is its own specification. -->
          <ul v-if="bound.rows.length > 0 && evidenceRun" class="bm-em-rows" data-testid="spec-rows">
            <li v-for="row in bound.rows" :key="row.uid">
              <router-link :to="specHref(evidenceRun.runId, row.uid)" class="bm-em-spec-link">{{ row.uid }}</router-link>
              <el-tag size="small" :type="verdictType(row.outcome)">{{ verdictLabel(row.outcome) }}</el-tag>
            </li>
          </ul>

          <!-- As written: the given / when / then the specification states, whether or not it has run. -->
          <SpecificationPreview v-if="bound.body" :body="bound.body" :rule="bound.rule" />

          <!-- As it ran: folded under the preview when there is one, so the drawer reads as the specs first. -->
          <details v-if="bound.scenario && bound.body" class="bm-em-ran" data-testid="spec-as-run">
            <summary>as it ran<template v-if="evidenceRun"> in {{ evidenceRun.suite }}</template></summary>
            <SpecificationView :scenario="bound.scenario" />
          </details>
          <SpecificationView v-else-if="bound.scenario" :scenario="bound.scenario" />

          <div v-if="bound.scenario && bound.scenario.touchedTypes.length > 0" class="bm-em-touched">
            <span class="bm-em-touched-label">touched:</span>
            <el-tag
              v-for="touched in bound.scenario.touchedTypes"
              :key="touched.fullName"
              size="small"
              :type="bound.undeclared.includes(touched.fullName) ? 'warning' : 'info'"
              :title="touched.fullName"
              class="bm-em-touched-tag"
            >
              {{ touched.name }}
            </el-tag>
            <span
              v-if="bound.undeclared.length > 0"
              class="bm-em-undeclared"
              data-testid="undeclared-touches"
            >
              {{ bound.undeclared.length }} touched type(s) the model does not declare
            </span>
          </div>
        </div>
      </div>
    </el-drawer>

    <el-drawer v-model="showHalves" title="Where this model comes from" size="40%" data-testid="halves-drawer">
      <p class="bm-em-hint">
        Each producer pushes its own half (the host's <code>event-model</code> export, each spec assembly's run), and the
        halves naming the same model are merged. A half not pushed for a week while another half was is flagged, and so is
        one pushed from another repository or checkout than the newest half, when the producers say where they pushed
        from, and one pushed from a checkout no longer on this machine (a temporary folder, a deleted worktree). It is never
        dropped on its own: removing one is your call, and its producer's next push brings it back.
      </p>
      <div v-for="half in model.shownHalves" :key="`${half.model}/${half.source}`" class="bm-em-half" :class="{ 'is-stale': half.stale }" data-testid="model-half">
        <div class="bm-em-half-head">
          <strong>{{ halfLabel(half) }}</strong>
          <IndicatorTip v-if="half.stale" :tip="`Flagged, still merged: ${half.stale}`"><el-tag size="small" type="warning" data-testid="half-stale">stale?</el-tag></IndicatorTip>
          <span class="bm-mw-spacer" />
          <el-button size="small" text data-testid="remove-half" @click="dropHalf(half)">remove</el-button>
        </div>
        <div class="bm-em-half-facts">
          {{ half.slices }} slice{{ half.slices === 1 ? '' : 's' }} · pushed {{ new Date(half.publishedAt).toLocaleString() }}
          <template v-if="halfOrigin(half)"> · from <span data-testid="half-origin">{{ halfOrigin(half) }}</span></template>
        </div>
        <div v-if="half.stale" class="bm-em-half-stale">{{ half.stale }}</div>
      </div>
      <!-- A model nothing pushes any more (a sample, a deleted worktree's): a person takes all of it out at once. -->
      <el-button v-if="model.descriptor" size="small" type="danger" plain class="bm-em-forget" data-testid="forget-model" @click="forgetModel">
        Forget {{ displayModelName(model.descriptor.name) }}
      </el-button>
    </el-drawer>

    <el-drawer v-model="showWarnings" title="What the tools could not decide" size="40%" data-testid="warnings-drawer">
      <div class="bm-em-sources">
        <div v-for="source in model.warnings.sources" :key="source.source">
          <strong>{{ toolLabel(source.tool) }}</strong>
          <span v-if="source.source !== source.tool"> ({{ source.source }})</span>
          <span v-if="source.model"> for {{ source.model }}</span>:
          {{ source.warnings - source.dismissed }} open<template v-if="source.dismissed > 0">, {{ source.dismissed }} dismissed</template>,
          reported {{ new Date(source.reportedAt).toLocaleString() }}
        </div>
        <p class="bm-em-hint">
          Fix a warning (the flag or line it names, or the code) and run the tool again with <code>--json | critterstack warnings push</code>:
          what it no longer reports is gone.
        </p>
        <el-checkbox v-model="showDismissed" size="small">show dismissed</el-checkbox>
      </div>
      <el-empty v-if="listedWarnings.length === 0" description="Nothing to work through." />
      <div v-for="group in listedWarnings" :key="group.slice" class="bm-em-warning-group">
        <h4>
          <a v-if="group.slice && model.slices.some((s) => s.name === group.slice)" href="#" @click.prevent="openSliceNamed(group.slice)">{{ group.slice }}</a>
          <template v-else>{{ group.slice || 'The project' }}</template>
        </h4>
        <ModelWarningItem v-for="view in group.warnings" :key="view.warning.key" :view="view" @changed="model.loadWarnings()" />
      </div>
    </el-drawer>
  </div>
</template>

<style scoped>
/* @jasperfx/event-model-vue draws for a light ground and has no dark styling yet: in dark mode the canvas keeps a light sheet
   (critterstack#73), so its slices, events and arrows read as they were drawn. */
.bm-em-canvas {
  background: var(--cs-canvas-plate);
  border-radius: 4px;
}

.bm-em-stale {
  margin: 8px 0;
}

.bm-em-half {
  border-left: 3px solid var(--bm-divider);
  padding: 4px 0 4px 10px;
  margin-bottom: 12px;
  font-size: 13px;
}

.bm-em-half.is-stale {
  border-left-color: var(--bm-state-retrying);
}

.bm-em-half.is-unmerged {
  opacity: 0.7;
}

.bm-em-half-head {
  display: flex;
  align-items: center;
  gap: 8px;
}

.bm-mw-spacer {
  flex: 1;
}

.bm-em-half-facts,
.bm-em-half-stale {
  font-size: 12px;
  opacity: 0.8;
}

.bm-em-warnings {
  margin-bottom: 16px;
}

.bm-em-sources {
  font-size: 13px;
  margin-bottom: 12px;
}

.bm-em-warning-group h4 {
  margin: 16px 0 8px;
}

.bm-em-warning-group h4 a {
  color: var(--bm-link);
}

.bm-em-pattern {
  margin-bottom: 12px;
}

.bm-em-violation {
  margin-bottom: 12px;
}

.bm-em-header {
  display: flex;
  align-items: center;
  gap: 16px;
}

.bm-em-run-select {
  width: 320px;
}

.bm-em-model-select {
  width: 240px;
}

.bm-em-model-facts {
  margin-left: 10px;
  font-size: 11px;
  color: var(--cs-neutral-500);
}

.bm-em-forget {
  margin-top: 16px;
}

.bm-em-hint {
  max-width: 560px;
  font-size: 13px;
  opacity: 0.8;
}

.bm-em-spec {
  margin-bottom: 20px;
}

.bm-em-spec-title {
  font-weight: 600;
  margin-bottom: 6px;
}

.bm-em-spec[data-arrived='true'] {
  border-left: 3px solid var(--bm-primary);
  padding-left: 8px;
}

.bm-em-spec-link {
  color: var(--bm-link);
}

.bm-em-rows {
  margin: 4px 0 8px;
  padding-left: 16px;
  font-size: 12px;
}

.bm-em-rows li {
  display: flex;
  align-items: center;
  gap: 6px;
}

.bm-em-touched {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  font-size: 12px;
}

.bm-em-touched-label {
  opacity: 0.7;
}

.bm-em-undeclared {
  color: var(--el-color-warning);
}

.bm-em-ran {
  margin: 4px 0 8px;
  font-size: 13px;
}

.bm-em-ran > summary {
  cursor: pointer;
  opacity: 0.75;
}

.bm-em-nospec {
  opacity: 0.75;
}
</style>
