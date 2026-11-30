<script setup lang="ts">
import { computed, h, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { layoutDag, rowGeometry } from '@/lib/dagLayout'
import { externalLink } from '@/lib/nodeLinks'
import { PLAN_VIEWS, planViewOf, viewParam, type PlanViewKey } from '@/lib/planViews'
import NodeKindIcon from '@/components/NodeKindIcon.vue'
import YamlView from '@/components/YamlView.vue'
import PlanAgents from '@/components/PlanAgents.vue'
import PlanRunnerPanel from '@/components/PlanRunnerPanel.vue'
import ResumeCommand from '@/components/ResumeCommand.vue'
import NodeCardBody from '@/components/NodeCardBody.vue'
import { historyWhen, liveProgress as cardLiveProgress } from '@/lib/cardProgress'
import { prAction } from '@/lib/prLine'
import { postNote } from '@/lib/planNotes'
import { answerQuestion, clearLead, leadLabel, questionPrompt } from '@/lib/planQuestions'
import { reviewLabel } from '@/lib/reviews'
import ReviewFindings from '@/components/ReviewFindings.vue'
import NodeEditor from '@/components/NodeEditor.vue'
import NodeDetailDialog from '@/components/NodeDetailDialog.vue'
import { opensZoom } from '@/lib/nodeDetail'
import { costLabel, costTitle } from '@/lib/planCost'
import { renamePlan, titleChanged, titleProblem } from '@/lib/planRename'
import TokenUsage from '@/components/TokenUsage.vue'
import PlanBandHeader from '@/components/PlanBandHeader.vue'
import { bandLayout, bandOrder, bandName, boardCols, collapsedBands, edgeCurve } from '@/lib/planBands'
import PlanNeedsBar from '@/components/PlanNeedsBar.vue'
import PlanNeedsPanel from '@/components/PlanNeedsPanel.vue'
import SessionLimitsBar from '@/components/SessionLimitsBar.vue'
import { setSessionLimit } from '@/lib/sessionLimits'
import AgentCapControl from '@/components/AgentCapControl.vue'
import { mergePolicyIcon } from '@/lib/machineControls'
import type { NodeEditorRequest } from '@/lib/nodeAuthoring'
import {
  behindLine,
  fetchPlanRunners,
  launchHold,
  loadRunnersCollapsed,
  resumeFor,
  runnerFor,
  runnerOfNode,
  saveRunnersCollapsed,
  sendPlanRunnerCommand,
  setCiMode,
  type AgentResume,
  type PlanRunner,
  type PlanRunnerCommandKind,
} from '@/lib/planRunners'
import { ElMessage, ElMessageBox } from 'element-plus'
import { useScrolledPast } from '@/composables/useScrolledPast'
import { currentActor } from '@/lib/actor'
import { usePlansStore, type NodeStatus } from '@/stores/plans-store'
import { useChatStore } from '@/stores/chat-store'
import { useEventModelStore } from '@/stores/event-model-store'
import { useRunsStore } from '@/stores/runs-store'
import type { GateProgress } from '@/lib/gateProgress'
import { ciRunning, ciShort, ciWords } from '@/lib/ciCounts'
import { isWorked, landingText, nextWorked, shownDetail, showsReady, shownStatus, statusChanges } from '@/lib/cardMotion'
import { withProof } from '@/lib/gateProof'
import { addBaseFix, baseFixLabel, baseFixTitle, offersBaseFix } from '@/lib/brokeBase'
import { stanceIcons } from '@/lib/stances'
import {
  edgeKey,
  inLens,
  landsOnFirstCard,
  lensCounts,
  lensOf,
  lensParam,
  LENSES,
  loadStalledDefault,
  openingLens,
  saveStalledDefault,
  stepIds,
  traceOf,
  type Lens,
} from '@/lib/planLens'
import { approvalPrompt, cardApprovals, skippedMessage, withdrawalPrompt } from '@/lib/columnApproval'
import { keysOf, withKey, type ShortcutId } from '@/lib/keyboard'
import { shortcutHelpOpen, useShortcuts } from '@/composables/useShortcuts'
import { emptyHistory, nextBlocker, nextWhere, spatialMove, travel, visit, type Direction } from '@/lib/boardCursor'
import { focusOf, type PickerCandidate } from '@/lib/nodeSearch'
import { actionFor, issueLink, nodeActions, prLink, type NodeActionId } from '@/lib/nodeActions'
import { stillSelected, tableRows, toggled, toggledAll } from '@/lib/planTable'
import { blockerLine } from '@/lib/stances'
import NodePicker from '@/components/NodePicker.vue'
import NodeActionsMenu from '@/components/NodeActionsMenu.vue'
import PlanTable from '@/components/PlanTable.vue'

/** `nodeId` is the zoomed-in node (stoat#139), from the `/plans/{slug}/nodes/{id}` deep link. */
const props = defineProps<{ slug: string; nodeId?: string }>()
const plans = usePlansStore()
const chat = useChatStore()
/** The Event Model tools' warnings (stoat#91), for a slice card's badge; pushed live like the model itself. */
const eventModel = useEventModelStore()
const runs = useRunsStore()

/** A running gate's live count for its card (stoat#99): the run store's, which SignalR keeps current, else the snapshot the status carried. */
function liveProgress(node: NodeStatus): GateProgress | null {
  return cardLiveProgress(node, runs.runById)
}

// Status changes at the observers' sweep cadence; 5s keeps the board honest without a push
// contract. Polling only lives while this view is mounted.
// Status is PUSHED (plan_status_updated over SignalR) whenever the coordination store changes;
// this slow poll is only the backstop for transitions nothing records — a claim LEASE expiring
// is time, not an event — and for a socket that silently went stale.
// A PR's CI counts live in the server's memory and are never pushed (no store event moves them),
// so while some PR here still has checks running the page asks every tick instead of every third.
const POLL_MS = 60_000
const CI_POLL_MS = 20_000
let timer: ReturnType<typeof setInterval> | null = null
let ticks = 0

const ciInFlight = computed(() => (status.value?.nodes ?? []).some((n) => ciLink(n) !== null && ciRunning(n)))

onMounted(() => {
  void plans.fetchPlans()
  void plans.fetchStatus(props.slug)
  void eventModel.loadWarnings()
  timer = setInterval(() => {
    ticks++
    if (ciInFlight.value || ticks % (POLL_MS / CI_POLL_MS) === 0) void plans.fetchStatus(props.slug)
  }, CI_POLL_MS)
  void loadRunners()
  runnerTimer = setInterval(() => void loadRunners(), RUNNER_POLL_MS)
})

// The route reuses this page from one plan to the next, so the plan just opened is asked for here.
watch(() => props.slug, (slug) => void plans.fetchStatus(slug))

onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
  if (runnerTimer !== null) clearInterval(runnerTimer)
})

/**
 * The plan's resident runner (stoat#102). Not pushed, so polled while the page is open: a press is
 * acknowledged within a poll, which is fast enough for Start and Pause.
 */
const RUNNER_POLL_MS = 3_000
let runnerTimer: ReturnType<typeof setInterval> | null = null
const runners = ref<PlanRunner[]>([])
const runner = computed(() => runnerFor(runners.value, props.slug))
/**
 * The plan's runners that have something to say beyond their band header (stoat#235): callouts, a usage limit, a base that moved.
 * They stand open above the board, so folding or banding never hides a give-up or a drift.
 */
const speakingRunners = computed(() => runners.value.filter((r) =>
  r.plan === props.slug && r.connected && (r.callouts.length > 0 || r.state === 'limited' || behindLine(r) !== null)))

/** Start all and Pause all in the plan's sticky bar (stoat#235): only when some connected runner can move. */
const planRunners = computed(() => runners.value.filter((r) => r.plan === props.slug && r.connected))
const anyPaused = computed(() => planRunners.value.some((r) => r.state === 'paused'))
const anyRunning = computed(() => planRunners.value.some((r) => r.state !== 'paused' && r.state !== 'stopping' && r.state !== 'stopped'))

/** The plan has a runner row per repository (stoat#198), so each band header carries its runner. */
const banded = computed(() => (status.value?.runners?.length ?? 0) > 0)

/** A lone runner's panel folded to a line (stoat#207), for a server with no runner rows. Callouts never fold. */
const runnersCollapsed = ref(loadRunnersCollapsed())

function toggleRunners(): void {
  runnersCollapsed.value = !runnersCollapsed.value
  saveRunnersCollapsed(runnersCollapsed.value)
}

async function loadRunners(): Promise<void> {
  try {
    runners.value = await fetchPlanRunners()
  } catch {
    // Keep the last answer; the graph does not depend on it.
  }
}

async function commandRunner(kind: PlanRunnerCommandKind, node: string | null = null, runnerId?: string): Promise<void> {
  // A node's command goes to the runner holding it (stoat#198): a plan can have one per repository.
  const nodeStatus = node ? status.value?.nodes.find((x) => x.id === node) : undefined
  const target = runnerId ?? (nodeStatus ? runnerOfNode(runners.value, props.slug, nodeStatus) : runner.value)?.runnerId
  if (!target) return
  const sent = await sendPlanRunnerCommand(target, kind, node, currentActor())
  if (!sent.ok) ElMessage.error(`The runner did not take it: ${sent.reason}`)
  await loadRunners()
}

/** Start all or Pause all (stoat#198): every connected runner of the plan the command can move. */
async function commandAll(kind: 'start' | 'pause'): Promise<void> {
  const movable = runners.value.filter((r) => r.plan === props.slug && r.connected && (kind === 'start' ? r.state === 'paused' : r.state !== 'paused' && r.state !== 'stopping'))
  await Promise.all(movable.map((r) => sendPlanRunnerCommand(r.runnerId, kind, null, currentActor())))
  await loadRunners()
}

/** How to answer the agent the runner last ran on this node, when a callout of it carries one (stoat#113). */
function resumeOf(node: NodeStatus): AgentResume | null {
  return node.plan === props.slug ? resumeFor(runnerOfNode(runners.value, props.slug, node), node.id) : null
}

/** A node a live runner can restart: one it is running, or one it gave up on. */
function restartable(node: NodeStatus): boolean {
  const r = runnerOfNode(runners.value, props.slug, node)
  if (!r || !r.connected || node.plan !== props.slug) return false
  return r.running.includes(node.id) || r.callouts.some((c) => c.kind === 'give-up' && c.node === node.id)
}

async function restart(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      runnerOfNode(runners.value, props.slug, node)?.running.includes(node.id)
        ? `The agent working '${node.id}' is stopped, its claim released, and the node launched again from a fresh attempt. Its worktree stays.`
        : `'${node.id}' is launched again from a fresh attempt.`,
      'Restart this node?',
      { confirmButtonText: 'Restart', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await commandRunner('restart-node', node.id)
}

const status = computed(() => plans.statusOf(props.slug))

/** The plan dropdown beside the title (stoat#209). */
const plansOpen = ref(false)
// A valid plan's summary carries `errors: []`, and an empty array is truthy: falling back to it
// called a valid plan broken whenever its status failed to load or had not arrived yet.
const errors = computed(() => {
  const listed = plans.summaryOf(props.slug)?.errors
  return plans.invalid[props.slug] ?? (listed?.length ? listed : null)
})

// Geometry by arithmetic is what lets the SVG edge layer be pure: widths are fixed, and a row is
// as tall as its tallest card, from what the cards show rather than from measuring the page.
const CARD_W = 240
const CARD_H = 118
const GAP_X = 72
const GAP_Y = 20
// A claim adds one line to a card (the 13px "⚑ agent" line plus the column's 4px gap). Without it
// the card's flex column squeezed the description, cutting its second line off.
const CLAIM_LINE = 17

// Each PR line (stoat#130): an 11px line plus the column's 4px gap, at most three of them (PrLines).
const PR_LINE = 15

// The open PR's action (stoat#195, PrActionLink): a 24px row plus the column's 4px gap.
const PR_ACTION = 28

// A title wraps to a second line rather than cutting off (stoat#237): one 17px line more. Still arithmetic, never measured: a title
// longer than a line holds at 13px semibold in the card's 215px of text (about 30 characters) is given its second line.
const TITLE_LINE = 17
const TITLE_CHARS = 30

function cardHeight(node: NodeStatus): number {
  return CARD_H + (node.title.length > TITLE_CHARS ? TITLE_LINE : 0) + (node.claimedBy ? CLAIM_LINE : 0)
    + Math.min(node.prs?.length ?? 0, 3) * PR_LINE + (prAction(node.prs) ? PR_ACTION : 0)
}

/**
 * A node's id on this page: bare for the plan's own nodes, `plan/id` for a BORROWED one (a
 * junction another plan owns) — which is exactly how the owning node is named in the local
 * nodes' dependsOn.
 */
function idOnPage(n: NodeStatus): string {
  return n.plan === props.slug ? n.id : `${n.plan}/${n.id}`
}

/**
 * A dependency as this page names it. A bare id is relative to the plan that OWNS the node, so a
 * borrowed node's `build` is `{its plan}/build` here, not this plan's `build`: reading it as local
 * drew an edge from any local node that merely shared the name. A qualified reference to this plan
 * comes back bare, the way this plan's own nodes are named.
 */
function dependencyOnPage(owner: string, dependency: string): string {
  const qualified = dependency.includes('/') ? dependency : `${owner}/${dependency}`
  return qualified.startsWith(`${props.slug}/`) ? qualified.slice(props.slug.length + 1) : qualified
}

const allNodes = computed(() => [...(status.value?.nodes ?? []), ...(status.value?.borrowed ?? [])])

const layout = computed(() =>
  layoutDag(allNodes.value.map((n) => ({ id: idOnPage(n), dependsOn: n.dependsOn.map((d) => dependencyOnPage(n.plan, d)) }))),
)

const nodeById = computed(() => new Map(allNodes.value.map((n) => [idOnPage(n), n])))

function isBorrowed(id: string): boolean {
  return nodeById.value.get(id)?.plan !== props.slug
}
/**
 * The board in bands, one per repository (stoat#235): the dependency columns and their edges as layoutDag placed them, with each
 * repository's cards stacked under its header. Still arithmetic: a band is its header plus its rows, each as tall as its tallest card.
 */
const BAND_HEAD = 34
const BAND_GAP = 18

const bands = computed(() =>
  bandLayout(layout.value.nodes, (id) => nodeById.value.get(id)?.repository ?? null, bandOrder(status.value)))

/** Which band each card is in, by the page's id. */
const bandOfCard = computed(() => new Map(bands.value.flatMap((band) => band.cards.map((card) => [card.id, band.repository] as const))))

/**
 * Under a lens, a band with nothing at full strength folds to its header (stoat#238). A person can open or fold any band for this
 * visit, one at a time or all at once from the plan's bar; a band whose runner is calling out never folds, so a give-up or a drift
 * stays in sight.
 */
const openedBands = ref(new Set<string | null>())
const foldedBands = ref(new Set<string | null>())
const callingBands = computed(() => new Set<string | null>(speakingRunners.value.filter((r) => r.callouts.length > 0).map((r) => r.repository)))
const collapsed = computed(() => collapsedBands(
  bands.value,
  new Set([...highlighted.value, ...traced.value.nodes]),
  lens.value !== 'all',
  new Set([...openedBands.value, ...callingBands.value]),
  foldedBands.value,
))

function openBand(repository: string | null): void {
  openedBands.value = new Set([...openedBands.value, repository])
  const folded = new Set(foldedBands.value)
  folded.delete(repository)
  foldedBands.value = folded
}

function foldBand(repository: string | null): void {
  const opened = new Set(openedBands.value)
  opened.delete(repository)
  openedBands.value = opened
  foldedBands.value = new Set([...foldedBands.value, repository])
}

function expandAllBands(): void {
  openedBands.value = new Set(bands.value.map((band) => band.repository))
  foldedBands.value = new Set()
}

function collapseAllBands(): void {
  openedBands.value = new Set()
  foldedBands.value = new Set(bands.value.map((band) => band.repository))
}

const bandGeometry = computed(() => {
  let top = 0
  return bands.value.map((band) => {
    const folded = collapsed.value.has(band.repository)
    const rows = rowGeometry({ nodes: band.cards, rows: band.rows }, (id) => cardHeight(nodeById.value.get(id)!), CARD_H, GAP_Y)
    const geometry = { band, top, rows, folded, height: BAND_HEAD + (folded ? 0 : rows.total) }
    top += geometry.height + BAND_GAP
    return geometry
  })
})

/** Where each card sits: its slot in its band (stoat#238), and the top and height its band gives it. Folded bands place none. */
const places = computed(() => {
  const map = new Map<string, { slot: number; top: number; height: number }>()
  for (const { band, top, rows, folded } of bandGeometry.value) {
    if (folded) continue
    for (const card of band.cards) {
      map.set(card.id, { slot: card.slot, top: top + BAND_HEAD + (rows.tops[card.row] ?? 0), height: rows.heights[card.row] ?? CARD_H })
    }
  }
  return map
})

/** The cards and edges a folded band leaves out. */
const shownNodes = computed(() => layout.value.nodes.filter((n) => places.value.has(n.id)))
const shownEdges = computed(() => layout.value.edges.filter((e) => places.value.has(e.from) && places.value.has(e.to)))

const boardWidth = computed(() => Math.max(1, boardCols(bands.value, collapsed.value) * (CARD_W + GAP_X) - GAP_X))
const boardHeight = computed(() => {
  const last = bandGeometry.value.at(-1)
  return last ? last.top + last.height : 1
})

function xOf(slot: number): number {
  return slot * (CARD_W + GAP_X)
}

function placeOf(id: string): { slot: number; top: number; height: number } {
  return places.value.get(id) ?? { slot: 0, top: 0, height: CARD_H }
}

/** What a band's header says: its row and runner, its own cards' counts and go-aheads, and the repository's limit. */
function bandHeadOf(repository: string | null, cards: { id: string; col: number; row: number }[]) {
  const row = (status.value?.runners ?? []).find((r) => r.repository === repository) ?? null
  const own = cards.map((c) => c.id).filter((id) => !isBorrowed(id)).map((id) => nodeById.value.get(id)!)
  return {
    row,
    runner: row?.runner ? runners.value.find((r) => r.runnerId === row.runner!.runnerId) ?? null : null,
    done: own.filter((n) => n.status === 'done').length,
    total: own.length,
    ready: own.filter((n) => showsReady(n)).length,
    approvals: cardApprovals(cards, nodeById.value, props.slug),
    limit: repository === null ? null : (status.value?.limits ?? []).find((l) => l.scope === repository) ?? null,
    borrowedOnly: own.length === 0,
  }
}

function edgePath(from: string, to: string): string {
  const a = placeOf(from)
  const b = placeOf(to)
  return edgeCurve(xOf(a.slot) + CARD_W, a.top + a.height / 2, xOf(b.slot), b.top + b.height / 2)
}

/** A blocked edge — its downstream node is waiting on this dependency — renders muted;
 *  a satisfied one (upstream done) renders solid. */
function edgeDone(from: string): boolean {
  return nodeById.value.get(from)?.status === 'done'
}

/**
 * Where Bobcat's viewer lives, for test-run-gate drill-in. Baked at build time via
 * VITE_BOBCAT_URL, defaulting to the same localhost port Bobcat's own publishers use — so a
 * box running both needs no configuration.
 */
const bobcatUrl = import.meta.env.VITE_BOBCAT_URL ?? 'http://localhost:5525'

/** An agent is ON this node right now — a held claim (session running) or observed running. */
function isActive(node: NodeStatus): boolean {
  return isWorked(node)
}

/** The cards an agent is on, in board order (column, then row): what "go to running" cycles through. */
// Reading order on a banded board (stoat#238): band by band from the top, then left to right, then down.
const boardOrder = computed(() => bands.value.flatMap((band) =>
  [...band.cards].sort((a, b) => a.slot - b.slot || a.row - b.row).map((card) => card.id)))
const worked = computed(() => new Set(boardOrder.value.filter((id) => isActive(nodeById.value.get(id)!))))

/**
 * Cards whose status just moved, flashed once in their new status's colour, and the card "go to
 * running" just brought into view. Both are transient: a class for a moment, then gone.
 */
const flashed = ref(new Set<string>())
const focused = ref<string | null>(null)
let lastShown: string | null = null
let previousStatuses: Map<string, string> | null = null
const timers: ReturnType<typeof setTimeout>[] = []

function later(ms: number, action: () => void): void {
  timers.push(setTimeout(action, ms))
}

watch(allNodes, (nodes) => {
  const next = new Map(nodes.map((n) => [idOnPage(n), n.status]))
  const moved = statusChanges(previousStatuses, next)
  previousStatuses = next
  if (moved.length === 0) return

  flashed.value = new Set([...flashed.value, ...moved])
  later(1800, () => {
    flashed.value = new Set([...flashed.value].filter((id) => !moved.includes(id)))
  })
}, { immediate: true })

const dagScroll = ref<HTMLElement | null>(null)

/** The needs panel stays in the page's flow; once it has scrolled away, a one-line bar takes over (stoat#206). */
const needsMark = ref<HTMLElement | null>(null)
const needsPassed = useScrolledPast(needsMark)

/** Bring the next card an agent is on into view, and ring it for a moment. */
function goToWorked(): void {
  const id = nextWorked(boardOrder.value, worked.value, lastShown)
  if (id === null) return
  lastShown = id
  bringIntoView(id)
}

/**
 * Scroll a card into view, ring it and put the keyboard's focus on it (stoat#251): "go to running", a node named in the activity,
 * what the plan needs, and every key that moves. In the table it is the row; from any other view it is the board.
 */
async function bringIntoView(id: string): Promise<void> {
  focusCard(id)
  if (view.value === 'table') {
    await nextTick()
    tableRef.value?.querySelector?.<HTMLElement>(`tr[data-node-id="${typeof CSS === 'undefined' ? id : CSS.escape(id)}"]`)?.scrollIntoView?.({ block: 'nearest', inline: 'nearest' })
    if (typeof window !== 'undefined' && window.scrollX !== 0) window.scrollTo({ left: 0, top: window.scrollY })
    return
  }
  if (view.value !== 'graph') {
    await showView('graph')
    await nextTick()
  }
  // A card in a band a lens folded (stoat#238), say one the needs panel names: open its band first, or there is nothing to show.
  const band = bandOfCard.value.get(id)
  if (band !== undefined && collapsed.value.has(band)) {
    openBand(band)
    await nextTick()
  }
  const card = dagScroll.value?.querySelector<HTMLElement>(`[data-node-id="${typeof CSS === 'undefined' ? id : CSS.escape(id)}"]`)
  // Instant, not smooth: a smooth scroll of the board's own scroller did not move it at all in a browser
  // pane, and the ring is what draws the eye anyway. 'nearest' keeps the page still when the row shows.
  // It moves the board and then the page, each by the card's scroll margin, which is what clears the sticky bars.
  card?.scrollIntoView?.({ block: 'nearest', inline: 'center' })
  // Only the board scrolls sideways: a top bar wider than a narrow window let the page itself slide left, cutting off the
  // plan's own controls, and landing on a lens's first card (stoat#238) does this on every visit.
  if (typeof window !== 'undefined' && window.scrollX !== 0) window.scrollTo({ left: 0, top: window.scrollY })
  focused.value = id
  later(1600, () => {
    if (focused.value === id) focused.value = null
  })
}

onUnmounted(() => timers.forEach(clearTimeout))

/** Where the CI verdict lives: the PR itself for a pr node, the first open PR for an issue. */
function ciLink(node: NodeStatus): string | null {
  if (node.kind === 'pr') return externalLink(node)
  if (node.ref === null || !node.openPrs?.length) return null
  const [repo] = node.ref.split('#')
  return `https://github.com/${repo}/pull/${node.openPrs[0]}`
}

function ciGlyph(checks: string): string {
  if (checks === 'success') return '✓'
  if (checks === 'failure' || checks === 'error') return '✕'
  return '●'
}

/** One line of the plan's activity, as /api/plans/{slug}/timeline serves it (PlanTimeline.cs). */
interface TimelineEntry {
  at: string
  /** plan | claim | gate | github */
  source: string
  /** asserted (a person or an agent said so) | observed (a poll or gate exec saw it) */
  provenance: string
  node: string | null
  summary: string
  by: string | null
  session: string | null
  link: string | null
  /** passed | failed | running */
  tone: string | null
}

/**
 * The plan's activity, newest first: authoring, claims, gate runs and GitHub, each line naming its
 * node and who. Refetched whenever a status push lands for this plan, so a change made anywhere shows
 * up without a reload.
 */
const timeline = ref<TimelineEntry[]>([])

async function fetchTimeline(): Promise<void> {
  try {
    const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/timeline`)
    if (response.ok) {
      timeline.value = (await response.json()) as TimelineEntry[]
      return
    }

    // A server that predates the timeline still has the plan's own stream: show that, as plan lines.
    const history = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/history`)
    if (history.ok) {
      timeline.value = [...((await history.json()) as { type: string; by: string; at: string }[])]
        .reverse()
        .map((x) => ({
          at: x.at, source: 'plan', provenance: 'asserted', node: null, summary: x.type.replaceAll('_', ' '),
          by: x.by, session: null, link: null, tone: null,
        }))
    }
  } catch {
    // Stale activity beats a blank panel, same stance as the status fetches.
  }
}

const activitySources = [
  { key: 'all', label: 'all' },
  { key: 'claim', label: 'agents' },
  { key: 'gate', label: 'gates' },
  { key: 'github', label: 'GitHub' },
  { key: 'plan', label: 'plan' },
  { key: 'note', label: 'people' },
] as const
const activitySource = ref<string>('all')
const activity = computed(() =>
  activitySource.value === 'all' ? timeline.value : timeline.value.filter((x) => x.source === activitySource.value))

function sourceLabel(source: string): string {
  return activitySources.find((x) => x.key === source)?.label ?? source
}

/**
 * A person's go-ahead for the agent loop to claim an issue node (stoat#68) — the checkpoint before
 * an unattended agent starts on open-ended work. Given here, by a person; there is deliberately no
 * agent-facing way to give it.
 */
/** A one-click hold (stoat#197): no new work, on every plan, until someone releases it. Work already running carries on. */
async function holdWork(repository: string | null): Promise<void> {
  let reason = ''
  try {
    const answer = await ElMessageBox.prompt(`Why? Every held node says this, so people know when it can lift.`, `Hold ${repository ?? 'the whole machine'}?`, {
      confirmButtonText: 'Hold', cancelButtonText: 'Cancel',
    })
    reason = (answer as { value?: string }).value ?? ''
  } catch {
    return
  }
  const sent = await setSessionLimit({ repository, limit: 0, reason, by: currentActor() })
  if (!sent.ok) ElMessage.error(`The hold did not land: ${sent.reason}`)
  await plans.fetchStatus(props.slug)
}

/** A repository's CI off on purpose, or back on (stoat#224): with it off nothing waits for checks, and only merge-on-green cards merge without them. */
async function setRepositoryCi(repository: string, off: boolean): Promise<void> {
  let reason = ''
  if (off) {
    try {
      const answer = await ElMessageBox.prompt(
        'Agents will stop waiting for checks and prove their changes locally. Manual-review PRs still wait for you; only merge-on-green cards merge without CI.',
        `Turn CI off for ${repository}?`,
        { confirmButtonText: 'Turn off', cancelButtonText: 'Cancel', inputPlaceholder: 'Why, e.g. "Actions queue; CI gates the release only"' },
      )
      reason = (answer as { value?: string }).value ?? ''
    } catch {
      return
    }
  }
  const sent = await setCiMode(repository, off, currentActor(), reason)
  if (!sent.ok) ElMessage.error(`CI mode did not change: ${sent.reason}`)
  await plans.fetchStatus(props.slug)
}

/** Whether this plan's runners create issues (stoat#193). A person's call: an issue may be public. */
async function toggleRealize(): Promise<void> {
  const on = !status.value?.realizeIssues
  if (on) {
    try {
      await ElMessageBox.confirm(
        "A runner will create a GitHub issue, from its title and brief, for each unbound node you approve here. That's an action in the node's repository.",
        'Let runners create issues?',
        { confirmButtonText: 'Let them', cancelButtonText: 'Keep binding by hand', type: 'warning', autofocus: false },
      )
    } catch {
      return
    }
  }
  const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/realize-issues`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ on, by: currentActor() }),
  })
  if (!response.ok) ElMessage.error(`failed (${response.status})`)
  await plans.fetchStatus(props.slug)
}

/** A worker said it left work out (stoat#200): a person accepts it as enough. To send it back, restart the node or add a node for the rest. */
async function acceptPartial(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `Left out: ${node.partial?.leftOut.join('; ')}. What depends on '${node.id}' goes on without it.`,
      'Accept this partial work?',
      { confirmButtonText: 'Accept', cancelButtonText: 'Keep holding', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'POST', { by: currentActor() }, 'accept-partial')
}

/** Send accepted partial work back (stoat#229): the node reads partial again, and what depends on it waits. */
async function sendBackPartial(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `Left out: ${node.partial?.leftOut.join('; ')}. What depends on '${node.id}' waits again until it is done or accepted.`,
      'Send this partial work back?',
      { confirmButtonText: 'Send back', cancelButtonText: 'Keep it accepted', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'DELETE', undefined, 'accept-partial')
}

/**
 * A gate's pass on a dirty tree, or behind the branch it releases from, reads stale (stoat#256): a person may accept that pass as it
 * stands, and what depends on the gate goes on. A newer run replaces the acceptance.
 */
async function acceptStalePass(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `${node.detail ?? 'Its pass is stale.'} What depends on '${node.id}' goes on with this pass; a newer run replaces the acceptance.`,
      'Accept this pass as it stands?',
      { confirmButtonText: 'Accept', cancelButtonText: 'Verify it again', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'POST', undefined, 'accept-stale')
}

/** Take an accepted stale pass back (stoat#256): the gate reads stale again, and what depends on it waits. */
async function takeBackStalePass(node: NodeStatus): Promise<void> {
  await setApproval(node, 'DELETE', undefined, 'accept-stale')
}

/** A node a person does (stoat#199): done on their word. Only those take it; everything else is done by its evidence. */
async function toggleDone(node: NodeStatus): Promise<void> {
  if (node.markedDone) await setApproval(node, 'DELETE', undefined, 'done')
  else await setApproval(node, 'POST', { by: currentActor() }, 'done')
}

/** The fix-base need's button (stoat#260): only while no runner in that repository is up to propose the fix itself. */
function offersFix(node: NodeStatus): boolean {
  return offersBaseFix(node, status.value?.runners)
}

/** Add the fix node a runner would have proposed, as this person. It still waits for a go-ahead. */
async function proposeFix(node: NodeStatus): Promise<void> {
  const sent = await addBaseFix(node.plan, node.id, currentActor())
  if (!sent.ok) ElMessage.error(`No fix node added: ${sent.reason}`)
  else ElMessage.success(sent.added ? `Added ${sent.node}: give it the go-ahead when you want an agent on it` : `${sent.node} already fixes it`)
  await plans.fetchStatus(props.slug)
}

async function approve(node: NodeStatus): Promise<void> {
  await setApproval(node, 'POST', { by: currentActor() })
}

async function withdraw(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `The agent loop stops offering '${node.id}'. An agent already on it is not stopped.`,
      'Withdraw the go-ahead?',
      { confirmButtonText: 'Withdraw', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'DELETE')
}

/**
 * A band's "approve all" (stoat#235; a column's since stoat#127): every card of a repository's band the server says can take a
 * go-ahead (`approvable`), after a confirm naming them, in one request that records one go-ahead per card. Like the card's
 * button, a person's: there is no agent-facing way to give it.
 */
async function approveCards(ids: string[]): Promise<void> {
  try {
    await ElMessageBox.confirm(approvalPrompt(ids), 'Approve these cards for agents?', {
      confirmButtonText: 'Approve', cancelButtonText: 'Cancel', type: 'info', autofocus: false,
    })
  } catch {
    return
  }
  const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/approve`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ nodes: ids, by: currentActor() }),
  })
  const answer = (await response.json().catch(() => null)) as
    | { errors?: string[]; skipped?: { node: string; reason: string }[] }
    | null
  if (!response.ok) ElMessage.error(answer?.errors?.join(' ') ?? `failed (${response.status})`)
  else if (skippedMessage(answer?.skipped)) ElMessage.warning(skippedMessage(answer?.skipped)!)
  await plans.fetchStatus(props.slug)
}

async function withdrawCards(ids: string[]): Promise<void> {
  try {
    await ElMessageBox.confirm(withdrawalPrompt(ids), 'Withdraw these cards\' go-ahead?', {
      confirmButtonText: 'Withdraw', cancelButtonText: 'Keep', type: 'warning', autofocus: false,
    })
  } catch {
    return
  }
  const query = ids.map((id) => `node=${encodeURIComponent(id)}`).join('&')
  const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/approve?${query}&by=${encodeURIComponent(currentActor())}`, {
    method: 'DELETE',
  })
  if (!response.ok) {
    const refusal = (await response.json().catch(() => null)) as { errors?: string[] } | null
    ElMessage.error(refusal?.errors?.join(' ') ?? `failed (${response.status})`)
  }
  await plans.fetchStatus(props.slug)
}

/**
 * Expedite (stoat#131): the plan runner launches this node ahead of every other, whatever its leverage. A person's,
 * like the go-ahead: no agent-facing way to set it. It never skips the go-ahead, a dependency or a shared resource.
 */
async function toggleExpedite(node: NodeStatus): Promise<void> {
  if (node.expedited) await setApproval(node, 'DELETE', undefined, 'expedite')
  else await setApproval(node, 'POST', { by: currentActor() }, 'expedite')
}

/**
 * Keep a node for a cloud agent (stoat#140): the plan runner never takes a local slot for it, and hands it to its
 * --cloud-launcher when it has one. A person's mark; a node the plan itself declares `agent: cloud` is changed by editing it.
 */
async function toggleCloud(node: NodeStatus): Promise<void> {
  if (node.cloud?.declared && node.cloud.by === 'plan') {
    ElMessage.info(`The plan declares 'agent: cloud' on '${node.id}' — edit the node (✎) to run it locally.`)
    return
  }
  if (node.cloud) await setApproval(node, 'DELETE', undefined, 'cloud')
  else await setApproval(node, 'POST', { by: currentActor() }, 'cloud')
}

/**
 * Heavy (stoat#191) and exclusive (stoat#221) from the card (stoat#236), through their own endpoint: a replace would clear the
 * node's go-ahead, and how much of the machine a node takes says nothing about whether an agent may start on it.
 */
async function toggleMachineUse(node: NodeStatus, change: { heavy?: boolean; exclusive?: boolean }): Promise<void> {
  await setApproval(node, 'POST', { ...change, by: currentActor() }, 'machine-use')
}

/** The ☁ button's tooltip (stoat#140). */
function cloudTitle(node: NodeStatus): string {
  if (!node.cloud) return 'Keep this node for a cloud agent: the plan runner takes no local slot for it, and hands it to its --cloud-launcher if it has one'
  return node.cloud.by === 'plan'
    ? 'The plan keeps this node for a cloud agent (agent: cloud). Edit the node to run it locally.'
    : `Kept for a cloud agent by ${node.cloud.by}: the plan runner takes no local slot for it. Click to take it back.`
}

/**
 * Node authoring (stoat#109): the editor dialog's request, null while closed. A save is pushed back as
 * plan_status_updated like any other change; the fetch makes it immediate for this tab.
 */
const editor = ref<NodeEditorRequest | null>(null)

/** The review node whose findings dialog is open (stoat#125). */
const reviewing = ref<string | null>(null)
const reviewingNode = computed(() => (reviewing.value === null ? null : nodeById.value.get(reviewing.value) ?? null))

/** A person answers what the node's agent asked (stoat#114); the agent, parked in ask_person, carries on. */
async function answer(node: NodeStatus): Promise<void> {
  const question = node.question
  if (!question) return
  let text: string
  try {
    const reply = await ElMessageBox.prompt(questionPrompt(question), `${question.agent} asks, on '${node.id}'`, {
      confirmButtonText: 'Answer', cancelButtonText: 'Not now', inputType: 'textarea',
      inputValue: question.recommended ?? question.options[0] ?? '', inputPlaceholder: 'Your answer',
    })
    text = (reply as { value: string }).value
  } catch {
    return
  }
  if (!text.trim()) return

  const sent = await answerQuestion(node.plan, node.id, question.id, text, currentActor())
  if (!sent.ok) ElMessage.error(`The answer was not recorded: ${sent.reason}`)
  await plans.fetchStatus(props.slug)
}

/** A person takes the lead away from an agent (stoat#120): its questions come to them from then on. */
async function rename(): Promise<void> {
  const current = status.value?.title ?? props.slug
  let next: string
  try {
    ;({ value: next } = await ElMessageBox.prompt(`The slug, ${props.slug}, stays: it is every claim's and reference's key.`, 'Rename the plan', {
      inputValue: current,
      confirmButtonText: 'Rename',
      cancelButtonText: 'Cancel',
      inputValidator: (value: string) => titleProblem(value) ?? true,
    }))
  } catch {
    return
  }
  if (!titleChanged(next, current)) return
  const sent = await renamePlan(props.slug, next, currentActor())
  if (!sent.ok) ElMessage.error(`The plan was not renamed: ${sent.reason}`)
  await Promise.all([plans.fetchStatus(props.slug), plans.fetchPlans()])
}

async function dropLead(): Promise<void> {
  const lead = status.value?.lead
  if (!lead) return
  try {
    await ElMessageBox.confirm(
      `${lead.agent} stops being this plan's lead. Questions marked for an agent come to you instead.`,
      'Clear the lead?',
      { confirmButtonText: 'Clear', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  const sent = await clearLead(props.slug, currentActor())
  if (!sent.ok) ElMessage.error(`The lead was not cleared: ${sent.reason}`)
  await plans.fetchStatus(props.slug)
}

/** A person's note on the plan (`node` null) or a node (stoat#119): asked for, posted, and on the Activity at once. */
async function addNote(node: string | null): Promise<void> {
  let text: string
  try {
    const answer = await ElMessageBox.prompt(
      'On the record as your word: it shows on the card and in the Activity, and never changes a status.',
      node === null ? 'A note on this plan' : `A note on '${node}'`,
      { confirmButtonText: 'Add note', cancelButtonText: 'Cancel', inputType: 'textarea', inputPlaceholder: 'Merged by hand in #5044 …' },
    )
    text = (answer as { value: string }).value
  } catch {
    return
  }
  if (!text.trim()) return

  const sent = await postNote(props.slug, node, text, currentActor())
  if (!sent.ok) {
    ElMessage.error(`The note was not added: ${sent.reason}`)
    return
  }
  await plans.fetchStatus(props.slug)
  await fetchTimeline()
}

async function nodeSaved(): Promise<void> {
  editor.value = null
  await plans.fetchStatus(props.slug)
}

/**
 * How an issue or pr node's PR lands, set per node from its pill: reviewed by a person (the default),
 * or merged by the plan runner as soon as Stoat sees its CI green. Turning review OFF asks first,
 * because it removes the one look a person gets before the change reaches the default branch.
 */
function mergePolicyOf(node: NodeStatus): 'manual-review' | 'merge-on-green' {
  return node.merge === 'merge-on-green' ? 'merge-on-green' : 'manual-review'
}

function hasMergePolicy(node: NodeStatus, id: string): boolean {
  // A consume's policy is its pin-bump PR's (stoat#226), so it has one once the runner has opened that PR.
  const opensPrs = node.kind === 'issue' || node.kind === 'pr' || (node.kind === 'consume' && (node.prs?.length ?? 0) > 0)
  return opensPrs && !isBorrowed(id) && !['done', 'merged', 'closed'].includes(node.status)
}

function mergedPr(node: NodeStatus): string {
  if (node.kind === 'pr') return 'this PR'
  if (node.kind === 'consume') return `the pin-bump PR that moves '${node.id}'`
  return `the PR that closes '${node.id}'`
}

async function toggleMergePolicy(node: NodeStatus): Promise<void> {
  const next = mergePolicyOf(node) === 'merge-on-green' ? 'manual-review' : 'merge-on-green'
  if (next === 'merge-on-green') {
    try {
      await ElMessageBox.confirm(
        `The plan runner will merge ${mergedPr(node)} as soon as its CI is green, with no review by a person. A PR with no CI, failing CI, or two PRs for one issue still wait for you.`,
        'Merge on green?',
        { confirmButtonText: 'Auto-merge', cancelButtonText: 'Keep review', type: 'warning', autofocus: false },
      )
    } catch {
      return
    }
  }
  await setApproval(node, 'POST', { merge: next, by: currentActor() }, 'merge')
}

/**
 * Let an agent's ASSERTED result decide this test-run gate (stoat#98), for a suite Stoat cannot
 * observe. Like the go-ahead it is a person's call, made here, with no agent-facing way to make it:
 * the agent the gate waits on could otherwise allow itself.
 */
async function allowAsserted(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `An agent's own word that '${node.id}' passed will then be enough to mark it done. Stoat will show it as asserted, never as observed.`,
      'Allow asserted results?',
      { confirmButtonText: 'Allow', cancelButtonText: 'Keep observed only', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'POST', undefined, 'allow-asserted')
}

/** A person asks for a done gate to be verified again (stoat#124): its last pass stops counting, nothing else changes. */
async function reverify(node: NodeStatus): Promise<void> {
  try {
    await ElMessageBox.confirm(
      `'${node.id}' goes stale and ready again: its last pass stops counting, and the plan runner verifies it afresh. Its evidence and grants stay.`,
      'Verify this gate again?',
      { confirmButtonText: 'Re-verify', cancelButtonText: 'Keep it done', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }
  await setApproval(node, 'POST', undefined, 'reverify')
}

/** What decided a gate, in a word: a Bobcat run, a command Stoat watched exit, or an agent's word. */
function evidenceLabel(evidence: string): string {
  return evidence === 'run' ? 'bobcat run' : evidence === 'exec' ? 'gate exec' : evidence === 'asserted' ? 'asserted' : evidence
}

function evidenceTitle(evidence: string): string {
  return evidence === 'run'
    ? 'Observed: a Bobcat run under this gate\'s tag'
    : evidence === 'exec'
      ? 'Observed: a command run through stoat gate exec, judged by its exit code'
      : 'Asserted: an agent\'s own word, which a person allowed to decide this gate. Not observed.'
}

async function withdrawAsserted(node: NodeStatus): Promise<void> {
  await setApproval(node, 'DELETE', undefined, 'allow-asserted')
}

async function setApproval(
  node: NodeStatus,
  method: 'POST' | 'DELETE',
  body?: object,
  route: 'approve' | 'allow-asserted' | 'merge' | 'reverify' | 'expedite' | 'cloud' | 'done' | 'accept-partial' | 'accept-stale' | 'machine-use' = 'approve',
): Promise<void> {
  const url = `/api/plans/${encodeURIComponent(node.plan)}/nodes/${encodeURIComponent(node.id)}/${route}`
    + (method === 'DELETE' || !body ? `?by=${encodeURIComponent(currentActor())}` : '')
  const response = await fetch(url, {
    method,
    headers: body ? { 'Content-Type': 'application/json' } : undefined,
    body: body ? JSON.stringify(body) : undefined,
  })
  if (!response.ok) {
    const refusal = (await response.json().catch(() => null)) as { errors?: string[]; message?: string } | null
    ElMessage.error(refusal?.errors?.join(' ') ?? refusal?.message ?? `failed (${response.status})`)
  }
  // The push re-derives the status; the backstop fetch makes it immediate for this tab.
  await plans.fetchStatus(props.slug)
}

const route = useRoute()
const router = useRouter()

/**
 * Zoom into a card (stoat#139): a click anywhere on it that is not one of its own buttons or links opens the node's
 * modal, through the route, so the URL is the deep link. A borrowed card zooms on its own plan's page.
 */
function zoom(event: { target: unknown }, id: string): void {
  if (!opensZoom(event.target)) return
  const node = nodeById.value.get(id)
  if (!node) return
  // Under a lens, a muted waiting card lights its path to what it is ultimately waiting on (stoat#234) before anything else.
  if (cardLens(id) === 'muted' && node.stance === 'waiting') {
    trace.value = id
    return
  }
  void router.push({ name: 'plan-node', params: { slug: node.plan, nodeId: node.id }, query: route.query })
}

function closeZoom(): void {
  void router.push({ name: 'plan', params: { slug: props.slug }, query: route.query })
}

function zoomTo(plan: string, id: string): void {
  void router.push({ name: 'plan-node', params: { slug: plan, nodeId: id }, query: route.query })
}

/** The open view (stoat#208). The zoom's routes carry the query, so a card zoomed from any view closes back onto it. */
const view = computed<PlanViewKey>(() => planViewOf(route.query.view))

function showView(next: PlanViewKey): Promise<unknown> {
  return router.replace({ query: { ...route.query, view: viewParam(next) } })
}

/** The export — what importing it back would leave unchanged. Refetched as the plan changes. */
const yaml = ref<string | null>(null)

async function fetchYaml(): Promise<void> {
  try {
    const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}/export`)
    if (response.ok) yaml.value = await response.text()
  } catch {
    // Keep the last document rather than blanking the tab.
  }
}

/**
 * The lens (stoat#234): which class of card is at full strength, the rest muted. In the URL, so a link carries it; All is left
 * out. A stalled plan opens in ✋ unless this browser turned that off, decided once per plan visit when its status first lands,
 * so a person who then picks All is never put back.
 */
const lens = computed<Lens>(() => lensOf(route.query.lens))
const stalledDefault = ref(loadStalledDefault())
let lensOpenedFor: string | null = null

function showLens(next: Lens): void {
  trace.value = null
  openedBands.value = new Set()
  foldedBands.value = new Set()
  void router.replace({ query: { ...route.query, lens: lensParam(next) } })
}

function toggleStalledDefault(): void {
  stalledDefault.value = !stalledDefault.value
  saveStalledDefault(stalledDefault.value)
}

watch(status, async (current) => {
  if (!current || lensOpenedFor === props.slug) return
  lensOpenedFor = props.slug
  const opening = openingLens(route.query.lens, current.needs?.stalled === true, stalledDefault.value, lensCounts(allNodes.value).you)
  if (opening !== null) await router.replace({ query: { ...route.query, lens: lensParam(opening) } })
  // Opened in a lens, by the stalled default or a link (stoat#238): land on its first card, once. Never again on a pushed update.
  if (landsOnFirstCard(lens.value, view.value, props.nodeId)) {
    await nextTick()
    stepLens(1)
  }
}, { immediate: true })

const lensCount = computed(() => lensCounts(allNodes.value))
const highlighted = computed(() =>
  lens.value === 'all' ? new Set<string>() : new Set(allNodes.value.filter((n) => inLens(n, lens.value)).map(idOnPage)))

/** A card's dependencies as this page names them, for the trace's walk upstream. */
function dependenciesOnPage(id: string): string[] {
  const node = nodeById.value.get(id)
  return node ? node.dependsOn.map((d) => dependencyOnPage(node.plan, d)) : []
}

/** The muted waiting card a person asked to trace to its root blockers (stoat#233's `blockedBy`), or null. */
const trace = ref<string | null>(null)
const traced = computed(() => {
  const node = trace.value === null ? undefined : nodeById.value.get(trace.value)
  if (!node) return { nodes: new Set<string>(), edges: new Set<string>() }
  return traceOf(trace.value!, dependenciesOnPage, (node.blockedBy ?? []).map((b) => dependencyOnPage(node.plan, b.id)))
})

/** `on` for a card the lens or a trace lights, `muted` for the rest; nothing at all under All. */
function cardLens(id: string): 'on' | 'muted' | undefined {
  if (lens.value === 'all') return undefined
  return highlighted.value.has(id) || traced.value.nodes.has(id) ? 'on' : 'muted'
}

function edgeLens(from: string, to: string): 'lit' | 'on' | 'muted' | undefined {
  if (lens.value === 'all') return undefined
  if (traced.value.edges.has(edgeKey(from, to))) return 'lit'
  return highlighted.value.has(from) && highlighted.value.has(to) ? 'on' : 'muted'
}

/** The lens's counter, `2 of 7`: where the one cursor is among the highlighted cards, in board order. */
const lensOrder = computed(() => boardOrder.value.filter((id) => highlighted.value.has(id)))
const lensPosition = computed(() => {
  const index = cursor.value === null ? -1 : lensOrder.value.indexOf(cursor.value)
  return index < 0 ? null : index + 1
})

/** `j` / `k`, and the lens's ‹ ›: the next card in the order the person sees, stopping at either end. */
function stepLens(direction: 1 | -1): void {
  const next = stepIds(navOrder.value, cursor.value, direction)
  if (next === null) return
  moveTo(next)
}

// ── The keyboard (stoat#250-#254) ───────────────────────────────────────────────────────────────────────────────────
// One cursor (a card's page id) shared by the lens's stepping, the board, the table and the detail. Every key is in
// lib/keyboard.ts; this is only what each does here.

/** The keyboard's focus: a card's page id. Persistent, unlike the ring `focused` flashes. */
const cursor = ref<string | null>(null)
const focusHistory = ref(emptyHistory())

/** Put the focus on a card without scrolling: where `bringIntoView` starts. Moving somewhere new is remembered for `[`. */
function focusCard(id: string): void {
  if (cursor.value === id) return
  focusHistory.value = visit(focusHistory.value, cursor.value, id)
  cursor.value = id
}

/** Move the focus and show the card; with a card's detail open, the detail follows (Gmail's next message). */
function moveTo(id: string): void {
  void bringIntoView(id)
  if (props.nodeId && nodeById.value.get(id)) {
    const node = nodeById.value.get(id)!
    void router.replace({ name: 'plan-node', params: { slug: node.plan, nodeId: node.id }, query: route.query })
  }
}

/** The order `j` and `k` walk: the table's rows in the table, else the shown cards, only the lit ones under a lens. */
const navOrder = computed(() => {
  if (view.value === 'table') return tableOrder.value
  // A folded band's cards are skipped: a person folded it to pass it by.
  const shown = boardOrder.value.filter((id) => places.value.has(id))
  return lens.value === 'all' ? shown : shown.filter((id) => highlighted.value.has(id) || traced.value.nodes.has(id))
})

/** The card the action keys act on: the one open in its detail, else the focused one. */
const target = computed<NodeStatus | null>(() => {
  if (props.nodeId) return nodeById.value.get(props.nodeId) ?? null
  return cursor.value === null ? null : nodeById.value.get(cursor.value) ?? null
})

const targetId = computed(() => (props.nodeId ? props.nodeId : cursor.value))

function say(message: string): void {
  ElMessage({ message, type: 'info', duration: 2500, grouping: true })
}

function needsCard(): NodeStatus | null {
  if (target.value) return target.value
  say(`Pick a card first: ${keysOf('card.next')}, ${keysOf('attention.next')}, or ${keysOf('search')} to search.`)
  return null
}

/** A card that needs a person or is stuck: what `n` and F2 visit, whatever the lens. */
function needsAttention(id: string): boolean {
  const stance = nodeById.value.get(id)?.stance
  return stance === 'you' || stance === 'broken' || stance === 'held'
}

function nextAttention(direction: 1 | -1, wanted: (id: string) => boolean, none: string): void {
  const order = view.value === 'table' ? tableOrder.value : boardOrder.value
  const next = nextWhere(order, cursor.value, wanted, direction)
  if (next === null) say(none)
  else moveTo(next)
}

/** The cells the arrow keys move over: every placed card, by band, slot and row. */
const cells = computed(() => bandGeometry.value.flatMap((g, band) => (g.folded ? [] : g.band.cards.map((c) => ({ id: c.id, band, slot: c.slot, row: c.row })))))

function arrow(direction: Direction): void {
  if (view.value === 'table') {
    if (direction === 'up' || direction === 'down') stepLens(direction === 'down' ? 1 : -1)
    return
  }
  const next = spatialMove(cells.value, cursor.value, direction)
  if (next !== null) moveTo(next)
}

/** `b` again from one of a card's blockers goes to the next of that card's blockers, not to the blocker's own. */
let blockerTrail: { from: string; blockers: string[] } | null = null

function blockerPageId(blocker: { id: string; plan: string }): string {
  return dependencyOnPage(blocker.plan, blocker.id.includes('/') ? blocker.id : `${blocker.plan}/${blocker.id}`)
}

function goToBlocker(): void {
  const node = needsCard()
  if (!node) return
  const here = targetId.value!
  if (blockerTrail === null || !blockerTrail.blockers.includes(here)) {
    const blockers = (node.blockedBy ?? []).map(blockerPageId)
    if (blockers.length === 0) {
      say(node.status === 'done' ? `'${node.id}' is done.` : `'${node.id}' names no root blocker: it is ${node.stance ?? node.status}${node.stanceWhy ? `, ${node.stanceWhy}` : ''}.`)
      return
    }
    blockerTrail = { from: here, blockers }
  }
  const next = nextBlocker(blockerTrail.blockers, blockerTrail.blockers.includes(here) ? here : null)
  if (next === null) return
  if (!nodeById.value.has(next)) {
    say(`'${next}' is not drawn on this plan.`)
    return
  }
  moveTo(next)
}

/** Each lens's key, for its pill's tooltip. */
const lensKeys: Record<Lens, ShortcutId> = { all: 'lens.all', you: 'lens.you', stuck: 'lens.stuck', moving: 'lens.moving' }

/** The picker (stoat#253): a search over the plan, or a card's dependents for `⇧B`. */
const picker = ref<{ mode: 'search' | 'list'; title: string; ids: string[] | null } | null>(null)
const lensLabels: Record<Lens, string> = { all: 'All', you: '✋ You', stuck: '⨯ Stuck', moving: '⟳ Moving' }

const pickerCandidates = computed<PickerCandidate[]>(() => {
  const ids = picker.value?.ids ?? boardOrder.value
  return ids.filter((id) => nodeById.value.has(id)).map((id) => ({
    pageId: id,
    node: nodeById.value.get(id)!,
    mutedBy: lens.value !== 'all' && !highlighted.value.has(id) ? lensLabels[lens.value] : null,
  }))
})

function openSearch(): void {
  picker.value = { mode: 'search', title: 'Find a card', ids: null }
}

function openDependents(): void {
  const node = needsCard()
  if (!node) return
  const here = targetId.value!
  const ids = layout.value.edges.filter((e) => e.from === here).map((e) => e.to)
  if (ids.length === 0) {
    say(`Nothing on this plan depends on '${node.id}'.`)
    return
  }
  picker.value = { mode: 'list', title: `Needed by '${node.id}' (${ids.length})`, ids }
}

function picked(id: string, open: boolean): void {
  picker.value = null
  moveTo(id)
  const node = nodeById.value.get(id)
  if (open && node) void router.push({ name: 'plan-node', params: { slug: node.plan, nodeId: node.id }, query: route.query })
}

/** Space: the peek (JetBrains' quick documentation), which follows the focus until Space or Esc closes it. */
const peeking = ref(false)
const peeked = computed(() => (peeking.value && cursor.value ? nodeById.value.get(cursor.value) ?? null : null))

/** `⌥↵`: every action on the card, its key beside it. */
const actionsOpen = ref(false)

function actionsOf(node: NodeStatus, id: string) {
  return nodeActions({ node, borrowed: isBorrowed(id), restartable: restartable(node), hasMergePolicy: hasMergePolicy(node, id), offersBaseFix: offersFix(node) })
}

const targetActions = computed(() => (target.value && targetId.value ? actionsOf(target.value, targetId.value) : []))

function openZoom(): void {
  const node = needsCard()
  if (!node || props.nodeId) return
  void router.push({ name: 'plan-node', params: { slug: node.plan, nodeId: node.id }, query: route.query })
}

async function copy(text: string, what: string): Promise<void> {
  try {
    await navigator.clipboard.writeText(text)
    say(`Copied ${what}: ${text}`)
  } catch {
    ElMessage.error(`Could not copy ${what}`)
  }
}

/**
 * A go-ahead from the keyboard (decided 2026-11-12): no confirm, like the card's button, but a toast with Undo, since one
 * key now starts an agent on the issue.
 */
async function approveWithUndo(node: NodeStatus): Promise<void> {
  await approve(node)
  if (!plans.statusOf(props.slug)?.nodes.find((n) => n.id === node.id)?.approvedForAgents) return
  const toast = ElMessage({
    type: 'success',
    duration: 6000,
    message: h('span', [
      `Go-ahead given to '${node.id}'. `,
      h('button', {
        type: 'button',
        class: 'bm-undo',
        onClick: async () => {
          toast.close()
          await setApproval(node, 'DELETE')
        },
      }, 'Undo'),
    ]),
  })
}

/** Run one card action, from its key or the `⌥↵` menu. Inapplicable, it says why and does nothing. */
async function runAction(id: NodeActionId): Promise<void> {
  const node = needsCard()
  if (!node) return
  const pageId = targetId.value!
  const action = actionsOf(node, pageId).find((a) => a.id === id)
  if (action && !action.enabled) {
    say(`${action.label}: not on '${node.id}', ${action.why}.`)
    return
  }
  actionsOpen.value = false
  switch (id) {
    case 'open': return openZoom()
    case 'peek':
      peeking.value = !peeking.value
      return
    case 'approve': return approveWithUndo(node)
    case 'withdraw': return withdraw(node)
    case 'expedite': return toggleExpedite(node)
    case 'merge': return toggleMergePolicy(node)
    case 'partial': return acceptPartial(node)
    case 'send-back': return sendBackPartial(node)
    case 'accept-stale': return acceptStalePass(node)
    case 'take-back-stale': return takeBackStalePass(node)
    case 'restart': return restart(node)
    case 'answer': return answer(node)
    case 'done': return toggleDone(node)
    case 'base-fix': return proposeFix(node)
    case 'pr': window.open(prLink(node)!, '_blank', 'noopener'); return
    case 'issue': window.open(issueLink(node)!, '_blank', 'noopener'); return
    case 'copy': return copy(node.id, 'the node id')
    case 'copy-link': return copy(`${window.location.origin}/plans/${encodeURIComponent(node.plan)}/nodes/${encodeURIComponent(node.id)}`, 'a link')
    case 'edit':
      editor.value = { mode: 'edit', id: node.id }
      return
    case 'note': return addNote(node.id)
  }
}

/** `a` and `⇧A`: in the table with rows selected, every selected card (the bulk bar's buttons); else the one card. */
function goAhead(withdrawing: boolean): void {
  if (view.value === 'table' && selected.value.size > 0) {
    const approvals = cardApprovals([...selected.value].map((id, row) => ({ id, col: 0, row })), nodeById.value, props.slug)
    const ids = withdrawing ? approvals.approved : approvals.approvable
    if (ids.length === 0) say(withdrawing ? 'No selected card has a go-ahead to withdraw.' : 'No selected card is waiting for a go-ahead.')
    else void (withdrawing ? withdrawSelected(ids) : approveSelected(ids))
    return
  }
  void runAction(withdrawing ? 'withdraw' : 'approve')
}

// ── The table (stoat#243) ──────────────────────────────────────────────────────────────────────────────────────────

const tableRef = ref<HTMLElement | null>(null)
const tableGroups = computed(() => tableRows(boardOrder.value, nodeById.value, (id) => lens.value === 'all' || highlighted.value.has(id)))
const tableOrder = computed(() => tableGroups.value.flatMap((g) => g.ids))

/** The table's selection, for bulk go-aheads. Rows that leave the table leave it, so a bulk action never reaches them. */
const selected = ref(new Set<string>())
watch(tableOrder, (rows) => {
  selected.value = stillSelected(selected.value, rows)
})

async function approveSelected(ids: string[]): Promise<void> {
  await approveCards(ids)
  selected.value = new Set()
}

async function withdrawSelected(ids: string[]): Promise<void> {
  await withdrawCards(ids)
  selected.value = new Set()
}

function toggleView(): void {
  void showView(view.value === 'table' ? 'graph' : 'table').then(() => {
    if (cursor.value) void bringIntoView(cursor.value)
  })
}

function foldCursorBand(): void {
  const node = needsCard()
  if (!node) return
  const band = bandOfCard.value.get(targetId.value!)
  if (band === undefined) return
  if (collapsed.value.has(band)) openBand(band)
  else if (callingBands.value.has(band)) say(`${bandName(band)}'s runner is calling out, so its band stays open.`)
  else foldBand(band)
}

function toggleAllBands(): void {
  if (bands.value.some((b) => !collapsed.value.has(b.repository) && !callingBands.value.has(b.repository))) collapseAllBands()
  else expandAllBands()
}

/** Esc, one layer at a time: the peek, the selection, the trace, then the focus. */
function clearOne(): boolean {
  if (peeking.value) peeking.value = false
  else if (selected.value.size > 0) selected.value = new Set()
  else if (trace.value) trace.value = null
  else if (cursor.value) cursor.value = null
  else return false
  return true
}

const cardKeys: Partial<Record<ShortcutId, () => unknown>> = {
  open: () => runAction('open'),
  peek: () => runAction('peek'),
  actions: () => {
    if (needsCard()) actionsOpen.value = true
  },
  approve: () => goAhead(false),
  withdraw: () => goAhead(true),
  expedite: () => runAction('expedite'),
  merge: () => runAction('merge'),
  partial: () => runAction('partial'),
  restart: () => runAction('restart'),
  answer: () => runAction('answer'),
  pr: () => runAction('pr'),
  issue: () => runAction('issue'),
  copy: () => runAction('copy'),
  'copy-link': () => runAction('copy-link'),
}

useShortcuts({
  ...cardKeys,
  'card.next': () => stepLens(1),
  'card.previous': () => stepLens(-1),
  'card.left': () => arrow('left'),
  'card.right': () => arrow('right'),
  'card.up': () => arrow('up'),
  'card.down': () => arrow('down'),
  'attention.next': () => nextAttention(1, needsAttention, 'Nothing on this plan needs you or is stuck.'),
  'attention.previous': () => nextAttention(-1, needsAttention, 'Nothing on this plan needs you or is stuck.'),
  'yours.next': () => nextAttention(1, (id) => nodeById.value.get(id)?.stance === 'you', 'Nothing on this plan is waiting on a person.'),
  blocker: goToBlocker,
  dependents: openDependents,
  'history.back': () => {
    const step = travel(focusHistory.value, cursor.value, 'back')
    if (!step) return say('Nothing further back.')
    focusHistory.value = step.history
    cursor.value = step.id
    void bringIntoView(step.id)
  },
  'history.forward': () => {
    const step = travel(focusHistory.value, cursor.value, 'forward')
    if (!step) return say('Nothing further forward.')
    focusHistory.value = step.history
    cursor.value = step.id
    void bringIntoView(step.id)
  },
  search: openSearch,
  'lens.all': () => showLens('all'),
  'lens.you': () => showLens('you'),
  'lens.stuck': () => showLens('stuck'),
  'lens.moving': () => showLens('moving'),
  'view.toggle': toggleView,
  'band.fold': () => (view.value === 'graph' ? foldCursorBand() : false),
  'bands.all': () => (view.value === 'graph' ? toggleAllBands() : false),
  clear: () => (props.nodeId ? false : clearOne()),
  select: () => {
    if (view.value !== 'table' || !cursor.value) return false
    selected.value = toggled(selected.value, cursor.value)
  },
  'select.all': () => {
    if (view.value !== 'table') return false
    selected.value = toggledAll(selected.value, tableOrder.value)
  },
}, () => !!status.value && editor.value === null && reviewing.value === null && picker.value === null && !actionsOpen.value && !shortcutHelpOpen.value)

/** `?focus={id}` (stoat#253): a link that focuses a card without opening it. Opening is the `/nodes/{id}` route's. */
watch(status, async (current) => {
  const wanted = focusOf(route.query.focus)
  if (!current || wanted === null || !nodeById.value.has(wanted)) return
  await nextTick()
  void bringIntoView(wanted)
  void router.replace({ query: { ...route.query, focus: undefined } })
}, { immediate: true })

// Each follows the plan while it is open, and asks nothing of the server while it is not.
watch([view, status], () => {
  if (view.value === 'yaml') void fetchYaml()
  if (view.value === 'activity') void fetchTimeline()
}, { immediate: true })
</script>

<template>
  <div class="bm-plan-page" :class="{ 'has-needs': status?.needs }">
    <div class="bm-plan-header">
      <div class="bm-plan-heading">
        <h2>{{ status?.title ?? slug }}</h2>
        <button
          v-if="status"
          type="button"
          class="bm-plan-rename"
          data-testid="plan-rename"
          title="Rename this plan (its title; the slug stays)"
          @click="rename"
        >✎</button>
        <!-- One hop to any other plan without going back through the boards (stoat#209). -->
        <el-popover v-model:visible="plansOpen" trigger="click" placement="bottom-start" :width="380">
          <template #reference>
            <el-button size="small" data-testid="plan-switch" title="Go to another plan">Plans ▾</el-button>
          </template>
          <nav class="bm-plan-list" aria-label="Plans">
            <router-link
              v-for="p in plans.summaries.filter((x) => x.valid)"
              :key="p.slug"
              :to="{ name: 'plan', params: { slug: p.slug }, query: route.query }"
              class="bm-plan-option"
              :class="{ 'is-current': p.slug === slug }"
              :style="{ '--plan-color': p.color }"
              :title="p.title"
              @click="plansOpen = false"
            >
              <span class="bm-chip-swatch" /><span class="bm-plan-option-title">{{ p.title }}</span>
            </router-link>
          </nav>
        </el-popover>
        <!-- stoat#120: the agent session leading this run, first responder for its workers' questions. Gone reads so:
             its questions are the person's then. -->
        <span
          v-if="status?.lead"
          class="bm-plan-lead"
          :class="{ 'is-gone': !status.lead.live }"
          :title="status.lead.live
            ? `Questions marked for an agent go to ${status.lead.agent} first (session ${status.lead.session}). It holds none of your checkpoints.`
            : `Stoat does not see ${status.lead.agent}'s session alive, so every question comes to you.`"
        >
          <router-link :to="{ name: 'agent', params: { sessionId: status.lead.session } }">{{ leadLabel(status.lead) }}</router-link>
          <button type="button" class="bm-plan-lead-clear" title="Clear the lead" @click="dropLead">×</button>
        </span>
        <!-- stoat#178: what the plan's agents have cost so far, from each attempt's reported cost; stoat#209: its tokens one press away. -->
        <el-popover v-if="status?.usage?.length" trigger="click" placement="bottom-start" width="auto">
          <template #reference>
            <el-button size="small" data-testid="plan-cost" :title="costTitle">{{ costLabel(status) ?? 'tokens' }} ▾</el-button>
          </template>
          <TokenUsage :usage="status.usage" />
        </el-popover>
        <span v-else-if="costLabel(status)" class="bm-plan-cost" data-testid="plan-cost" :title="costTitle">{{ costLabel(status) }}</span>
      </div>
      <div class="bm-plan-controls">
        <!-- A toggle that reads as one (stoat#236): the machine's hold moved to the top bar, since it holds every plan. -->
        <button
          type="button"
          class="bm-plan-toggle"
          :class="{ 'is-on': !!status?.realizeIssues }"
          :aria-pressed="!!status?.realizeIssues"
          data-test="realize-issues"
          :title="status?.realizeIssues
            ? 'Runners create the issue for a node you approve. Click to stop.'
            : 'Let runners create the issue for an unbound node you approve, from its title and brief. Issues may be public.'"
          @click="toggleRealize"
        ><span class="bm-plan-toggle-icon" aria-hidden="true">⚙</span> runners create issues: {{ status?.realizeIssues ? 'on' : 'off' }}</button>
      </div>
    </div>

    <SessionLimitsBar v-if="status?.limits?.length" :limits="status.limits" @changed="plans.fetchStatus(slug)" />
    <div ref="needsMark" class="bm-plan-needs-mark">
      <PlanNeedsPanel
        v-if="status?.needs"
        :needs="status.needs"
        :adds-base-fix="(id: string) => !!nodeById.get(id) && !isBorrowed(id) && offersFix(nodeById.get(id)!)"
        @jump="bringIntoView"
        @add-base-fix="(id: string) => nodeById.get(id) && proposeFix(nodeById.get(id)!)"
      />
    </div>
    <!-- No height of its own: the bar lies over the page, so its coming and going moves nothing, and the views stack under it. -->
    <div class="bm-plan-needs-sticky">
      <PlanNeedsBar v-if="status?.needs && needsPassed" :needs="status.needs" @jump="bringIntoView" />
    </div>

    <!-- Each repository's runner heads its band on the board (stoat#235); a runner with something more to say (callouts, a usage
         limit, a base that moved) also stands open here, so nothing it waits on a person for is ever folded or banded away. -->
    <template v-if="banded">
      <PlanRunnerPanel
        v-for="r in speakingRunners"
        :key="r.runnerId"
        :plan="slug"
        :runner="r"
        @command="(kind, node) => commandRunner(kind, node ?? null, r.runnerId)"
        @answer="(node) => chat.open(slug, node)"
      />
    </template>
    <PlanRunnerPanel
      v-else-if="status"
      :plan="slug"
      :runner="runner"
      :collapsed="runnersCollapsed"
      @toggle="toggleRunners"
      @command="(kind, node) => commandRunner(kind, node ?? null)"
      @answer="(node) => chat.open(slug, node)"
    />

    <PlanAgents v-if="status" :status="status" class="bm-plan-page-agents" />

    <!-- stoat#151: a throttled or failing GitHub sweep is said on the plan, not only on nodes never observed: every issue,
         PR and consume card shows what Stoat last saw until it can read GitHub again. -->
    <el-alert v-if="status?.gitHubProblem" type="warning" :closable="false" class="bm-plan-github-problem" data-testid="github-problem"
      title="Stoat cannot read GitHub right now">
      {{ status.gitHubProblem }}. Issue, PR and consume cards show what Stoat last saw.
    </el-alert>

    <el-alert v-if="errors && !status" type="error" :closable="false" title="This plan document has errors">
      <ul class="bm-plan-errors">
        <li v-for="error in errors" :key="error">{{ error }}</li>
      </ul>
    </el-alert>

    <!-- The board's outline until the status lands (stoat#237): an empty page, or an empty "Ready" row, read as nothing to do. -->
    <div v-if="!status && !errors" class="bm-plan-skeleton" data-test="plan-skeleton" aria-busy="true" aria-label="Loading the plan">
      <div v-for="i in 6" :key="i" class="bm-plan-skeleton-card" />
    </div>

    <!-- Outside any tab component on purpose (stoat#208): el-tabs clips its panes, so nothing in one could stick. -->
    <nav v-if="status" class="bm-plan-views" role="tablist" aria-label="Views of this plan">
      <button
        v-for="option in PLAN_VIEWS"
        :key="option.key"
        type="button"
        role="tab"
        class="bm-plan-view"
        :class="{ 'is-current': view === option.key }"
        :aria-selected="view === option.key"
        :title="option.key === 'graph' || option.key === 'table' ? withKey(option.key === 'graph' ? 'The board' : 'The cards as rows, what needs you first; select rows for bulk go-aheads', 'view.toggle') : undefined"
        @click="showView(option.key)"
      >{{ option.label }}</button>
      <div class="bm-plan-views-right">
      <!-- The lens (stoat#234): which class of card stands at full strength while the rest are muted. -->
      <div v-if="view === 'graph' || view === 'table'" class="bm-plan-lens" role="group" aria-label="Lens" data-test="plan-lens">
        <button
          v-for="option in LENSES"
          :key="option.key"
          type="button"
          class="bm-plan-lens-option"
          :class="[`is-${option.key}`, { 'is-current': lens === option.key }]"
          :aria-pressed="lens === option.key"
          :data-test="`lens-${option.key}`"
          :title="withKey(option.title, lensKeys[option.key])"
          @click="showLens(option.key)"
        >{{ option.label }} <span class="bm-plan-lens-count">{{ lensCount[option.key] }}</span></button>
        <span v-if="lens !== 'all'" class="bm-plan-lens-step" data-test="lens-step" :title="`${keysOf('card.next')} and ${keysOf('card.previous')} step through the highlighted cards`">
          <button type="button" :disabled="lensOrder.length === 0" :title="withKey('Previous highlighted card', 'card.previous')" @click="stepLens(-1)">‹</button>
          {{ lensPosition ?? '–' }} of {{ lensOrder.length }}
          <button type="button" :disabled="lensOrder.length === 0" :title="withKey('Next highlighted card', 'card.next')" @click="stepLens(1)">›</button>
        </span>
        <span v-if="trace" class="bm-plan-lens-trace" data-test="lens-trace">
          tracing {{ trace }}
          <button type="button" :title="withKey('Stop tracing', 'clear')" @click="trace = null">×</button>
        </span>
        <button
          type="button"
          class="bm-plan-lens-default"
          :class="{ 'is-on': stalledDefault }"
          :aria-pressed="stalledDefault"
          data-test="lens-stalled-default"
          :title="stalledDefault
            ? 'A stalled plan opens showing what needs you (✋). Click to open every plan on All.'
            : 'Every plan opens on All. Click to open a stalled plan showing what needs you (✋).'"
          @click="toggleStalledDefault"
        >✋ when stalled</button>
      </div>
      <!-- The plan's own controls, where they stay in reach however far down the board a person is (stoat#235). -->
      <div class="bm-plan-bar-controls">
        <button v-if="anyPaused" type="button" class="bm-plan-bar-button" data-test="start-all" title="Start every paused runner of this plan" @click="commandAll('start')">Start all</button>
        <button v-if="anyRunning" type="button" class="bm-plan-bar-button" data-test="pause-all" title="Pause every runner of this plan: no new claims; agents already out there finish" @click="commandAll('pause')">Pause all</button>
        <button v-if="bands.length > 1 && view === 'graph'" type="button" class="bm-plan-bar-button" data-test="expand-all" :title="withKey('Open every repository\'s band', 'bands.all')" @click="expandAllBands">Expand all</button>
        <button v-if="bands.length > 1 && view === 'graph'" type="button" class="bm-plan-bar-button" data-test="collapse-all" :title="withKey('Fold every repository\'s band to its header (a band whose runner is calling out stays open)', 'bands.all')" @click="collapseAllBands">Collapse all</button>
        <button type="button" class="bm-plan-bar-button" data-test="find-card" :title="withKey('Find a card by id, title, or issue or PR number', 'search')" @click="openSearch">⌕ find</button>
        <AgentCapControl :slug="slug" :cap="status.agentCap ?? null" @changed="plans.fetchStatus(slug)" />
      </div>
      </div>
    </nav>

    <!-- v-show, so the board keeps its scroll position through a trip to another view. -->
    <div v-if="status" v-show="view === 'graph'" class="bm-plan-graph">
      <!-- What is ready is said per repository on each band's header (stoat#235); the old chip row was a third copy of the needs. -->
      <div class="bm-board-tools">
        <el-button
          size="small"
          class="bm-go-worked"
          :disabled="worked.size === 0"
          :title="worked.size === 0 ? 'No agent is on any card right now' : 'Bring the next card an agent is working into view'"
          @click="goToWorked"
        >
          <span v-if="worked.size > 0" class="bm-spinner" />go to running ({{ worked.size }})
        </el-button>
        <el-button size="small" class="bm-add-node" title="Add a node to this plan" @click="editor = { mode: 'add' }">+ node</el-button>
        <el-button size="small" class="bm-add-note" title="A note on this plan, as your word: it moves no status" @click="addNote(null)">+ note</el-button>
      </div>

      <div ref="dagScroll" class="bm-dag-scroll">
        <div class="bm-dag" :style="{ width: `${boardWidth}px`, height: `${boardHeight}px` }">
          <!-- A band per repository (stoat#235), under the cards: its header stays at the left edge as the board scrolls. -->
          <div
            v-for="g in bandGeometry"
            :key="g.band.repository ?? ''"
            class="bm-band"
            :class="{ 'is-folded': g.folded }"
            :data-folded="g.folded || undefined"
            :style="{ top: `${g.top}px`, height: `${g.height}px`, width: `${boardWidth}px` }"
          >
            <div class="bm-band-sticky">
              <!-- A disclosure arrow first on the band's line: a person folds or opens any band (stoat#205), and under a lens a band with
                   nothing at full strength starts folded (stoat#238). A band whose runner is calling out never folds, so it has none. -->
              <button
                v-if="g.folded"
                type="button"
                class="bm-band-fold"
                data-test="band-open"
                :title="foldedBands.has(g.band.repository)
                  ? `Show ${bandName(g.band.repository)}'s cards again.`
                  : `Nothing in ${bandName(g.band.repository)} is in this lens. Show its cards anyway, muted.`"
                @click="openBand(g.band.repository)"
              >▶</button>
              <button
                v-else-if="!callingBands.has(g.band.repository)"
                type="button"
                class="bm-band-fold"
                data-test="band-fold"
                :title="`Fold ${bandName(g.band.repository)} to this line`"
                @click="foldBand(g.band.repository)"
              >▼</button>
              <PlanBandHeader
                :plan="slug"
                :repository="g.band.repository"
                v-bind="bandHeadOf(g.band.repository, g.band.cards)"
                @command="(kind, runnerId) => commandRunner(kind, null, runnerId)"
                @hold="holdWork"
                @ci="setRepositoryCi"
                @approve="approveCards"
                @withdraw="withdrawCards"
              />
              <span v-if="g.folded" class="bm-band-folded" data-test="band-folded">{{ g.band.cards.length }} card{{ g.band.cards.length === 1 ? '' : 's' }}{{ foldedBands.has(g.band.repository) ? ', folded' : ', none in this lens' }}</span>
            </div>
          </div>
          <svg
            class="bm-edges"
            :width="boardWidth"
            :height="boardHeight"
            :viewBox="`0 0 ${boardWidth} ${boardHeight}`"
          >
            <path
              v-for="edge in shownEdges"
              :key="`${edge.from}->${edge.to}`"
              :d="edgePath(edge.from, edge.to)"
              class="bm-edge"
              :data-done="edgeDone(edge.from)"
              :data-lens="edgeLens(edge.from, edge.to)"
            />
          </svg>

          <div
            v-for="placed in shownNodes"
            :key="placed.id"
            class="bm-node"
            :data-status="shownStatus(nodeById.get(placed.id)!)"
            :data-ready="nodeById.get(placed.id)!.ready"
            :data-borrowed="isBorrowed(placed.id)"
            :data-node-id="placed.id"
            :data-worked="worked.has(placed.id)"
            :data-flash="flashed.has(placed.id)"
            :data-focus="focused === placed.id"
            :data-cursor="cursor === placed.id || undefined"
            :data-expedited="!!nodeById.get(placed.id)!.expedited"
            :data-stance="nodeById.get(placed.id)!.stance ?? undefined"
            :data-lens="cardLens(placed.id)"
            :data-traced="trace === placed.id || undefined"
            @click="zoom($event, placed.id)"
            :style="{
              left: `${xOf(placeOf(placed.id).slot)}px`,
              top: `${placeOf(placed.id).top}px`,
              width: `${CARD_W}px`,
              height: `${placeOf(placed.id).height}px`,
              '--plan-color': nodeById.get(placed.id)!.color,
            }"
          >
            <NodeCardBody
              :node="nodeById.get(placed.id)!"
              :borrowed="isBorrowed(placed.id)"
              :progress="liveProgress(nodeById.get(placed.id)!)"
              :hold="launchHold(nodeById.get(placed.id)!, runner)"
              :warnings="eventModel.warnings"
              shortcuts
              @answer="answer"
            >
              <template #head>
                <button
                  v-if="!isBorrowed(placed.id)"
                  type="button"
                  class="bm-node-edit"
                  :class="{ 'is-pushed': !showsReady(nodeById.get(placed.id)!) }"
                  :title="`Edit, rewire or remove '${placed.id}', or add a node after it (also in ${keysOf('actions')})`"
                  @click="editor = { mode: 'edit', id: placed.id }"
                >✎</button>
                <button
                  v-if="!isBorrowed(placed.id) && (nodeById.get(placed.id)!.expedited || nodeById.get(placed.id)!.expeditable)"
                  type="button"
                  class="bm-node-expedite"
                  :class="{ 'is-expedited': !!nodeById.get(placed.id)!.expedited }"
                  :title="nodeById.get(placed.id)!.expedited
                    ? withKey(`expedited by ${nodeById.get(placed.id)!.expedited!.by}: the plan runner launches it next. Click to take it back.`, 'expedite')
                    : withKey('Expedite: the plan runner launches this node next, ahead of everything else ready (it still needs its go-ahead)', 'expedite')"
                  @click="toggleExpedite(nodeById.get(placed.id)!)"
                >⇡</button>
                <button
                  v-if="!isBorrowed(placed.id) && (nodeById.get(placed.id)!.cloud || nodeById.get(placed.id)!.cloudMarkable)"
                  type="button"
                  class="bm-node-cloud"
                  :class="{ 'is-cloud': !!nodeById.get(placed.id)!.cloud }"
                  data-testid="cloud-toggle"
                  :title="cloudTitle(nodeById.get(placed.id)!)"
                  @click="toggleCloud(nodeById.get(placed.id)!)"
                >☁</button>
                <button
                  v-if="!isBorrowed(placed.id) && (nodeById.get(placed.id)!.heavy || nodeById.get(placed.id)!.expeditable)"
                  type="button"
                  class="bm-node-machine"
                  :class="{ 'is-on': !!nodeById.get(placed.id)!.heavy }"
                  :aria-pressed="!!nodeById.get(placed.id)!.heavy"
                  data-testid="heavy-toggle"
                  :title="nodeById.get(placed.id)!.heavy
                    ? 'Heavy: one heavy node at a time on the whole machine, across every plan; light work carries on. Click to take it off.'
                    : 'Mark heavy: one heavy node at a time on the whole machine (a big test suite, a stress run); light work carries on'"
                  @click="toggleMachineUse(nodeById.get(placed.id)!, { heavy: !nodeById.get(placed.id)!.heavy })"
                >⛰</button>
                <button
                  v-if="!isBorrowed(placed.id) && (nodeById.get(placed.id)!.exclusive || nodeById.get(placed.id)!.expeditable)"
                  type="button"
                  class="bm-node-machine"
                  :class="{ 'is-on': !!nodeById.get(placed.id)!.exclusive }"
                  :aria-pressed="!!nodeById.get(placed.id)!.exclusive"
                  data-testid="exclusive-toggle"
                  :title="nodeById.get(placed.id)!.exclusive
                    ? 'Exclusive: this node keeps the whole machine to itself while it runs. Click to take it off.'
                    : 'Mark exclusive: the whole machine to itself while it runs (a benchmark, a memory test); everything else waits'"
                  @click="toggleMachineUse(nodeById.get(placed.id)!, { exclusive: !nodeById.get(placed.id)!.exclusive })"
                >🔒</button>
              </template>
              <template #controls>
                <div class="bm-node-links">
                  <button
                    v-if="!isBorrowed(placed.id) && offersFix(nodeById.get(placed.id)!)"
                    type="button"
                    class="bm-node-approve bm-node-findings"
                    data-test="add-base-fix"
                    :title="baseFixTitle(nodeById.get(placed.id)!)"
                    @click="proposeFix(nodeById.get(placed.id)!)"
                  >{{ baseFixLabel }}</button>
                  <button
                    v-if="nodeById.get(placed.id)!.status === 'partial' && !isBorrowed(placed.id)"
                    type="button"
                    class="bm-node-approve bm-node-findings"
                    data-test="accept-partial"
                    :title="withKey(`${nodeById.get(placed.id)!.partial?.label}. Left out: ${nodeById.get(placed.id)!.partial?.leftOut.join('; ')}. Accepting lets what depends on it go on.`, 'partial')"
                    @click="acceptPartial(nodeById.get(placed.id)!)"
                  >accept {{ nodeById.get(placed.id)!.partial?.label }}</button>
                  <button
                    v-if="nodeById.get(placed.id)!.partialAccepted && !isBorrowed(placed.id)"
                    type="button"
                    class="bm-node-approve bm-node-findings"
                    data-test="send-back-partial"
                    :title="`accepted as partial by ${nodeById.get(placed.id)!.partialAccepted!.by}. Left out: ${nodeById.get(placed.id)!.partial?.leftOut.join('; ')}. Sending it back holds what depends on it again.`"
                    @click="sendBackPartial(nodeById.get(placed.id)!)"
                  >send back</button>
                  <button
                    v-if="nodeById.get(placed.id)!.forPerson && !isBorrowed(placed.id) && (nodeById.get(placed.id)!.markedDone || nodeById.get(placed.id)!.ready)"
                    type="button"
                    class="bm-node-approve"
                    :class="{ 'is-approved': nodeById.get(placed.id)!.markedDone }"
                    data-test="mark-done"
                    :title="nodeById.get(placed.id)!.markedDone ? `marked done by ${nodeById.get(placed.id)!.markedDone!.by} — click to take that back` : 'A person does this node: mark it done when you have'"
                    @click="toggleDone(nodeById.get(placed.id)!)"
                  >{{ nodeById.get(placed.id)!.markedDone ? '✓ done' : 'mark done' }}</button>
                  <template v-if="nodeById.get(placed.id)!.kind === 'issue' && !nodeById.get(placed.id)!.forPerson && !isBorrowed(placed.id) && nodeById.get(placed.id)!.status !== 'done'">
                    <button
                      v-if="nodeById.get(placed.id)!.approvedForAgents"
                      type="button"
                      class="bm-node-approve is-approved"
                      :title="withKey(`approved for agents by ${nodeById.get(placed.id)!.approvedForAgents!.by} — click to withdraw`, 'withdraw')"
                      @click="withdraw(nodeById.get(placed.id)!)"
                    >
                      ✓ agents
                    </button>
                    <button
                      v-else
                      type="button"
                      class="bm-node-approve"
                      :title="withKey('Give the agent loop the go-ahead to claim this issue (stoat run-plan)', 'approve')"
                      @click="approve(nodeById.get(placed.id)!)"
                    >
                      approve for agents
                    </button>
                  </template>
                  <button
                    v-if="hasMergePolicy(nodeById.get(placed.id)!, placed.id)"
                    type="button"
                    class="bm-node-merge"
                    :class="`is-${mergePolicyOf(nodeById.get(placed.id)!)}`"
                    :title="mergePolicyOf(nodeById.get(placed.id)!) === 'merge-on-green'
                      ? withKey('Merge on green: the plan runner merges the PR once its CI is green. Click to require a person\'s review again.', 'merge')
                      : withKey('Manual review: a person reviews and merges the PR. Click to let the runner merge it once its CI is green.', 'merge')"
                    :aria-label="mergePolicyOf(nodeById.get(placed.id)!) === 'merge-on-green' ? 'merge on green' : 'manual review'"
                    @click="toggleMergePolicy(nodeById.get(placed.id)!)"
                  >
                    <!-- Who merges, as an icon (stoat#237): "◉ review" read like a button asking for a review. -->
                    {{ mergePolicyIcon(mergePolicyOf(nodeById.get(placed.id)!)) }}
                  </button>
                  <button
                    v-if="reviewLabel(nodeById.get(placed.id)!.review) && !isBorrowed(placed.id)"
                    type="button"
                    class="bm-node-approve bm-node-findings"
                    :title="nodeById.get(placed.id)!.kind === 'test-run-gate' ? 'The findings on this gate\'s red: accept each as fix work, or reject it' : 'The review\'s findings: accept, edit or reject each one'"
                    @click="reviewing = placed.id"
                  >{{ reviewLabel(nodeById.get(placed.id)!.review) }}</button>
                  <ResumeCommand v-if="resumeOf(nodeById.get(placed.id)!)" :resume="resumeOf(nodeById.get(placed.id)!)!" compact />
                  <button
                    v-if="restartable(nodeById.get(placed.id)!)"
                    type="button"
                    class="bm-node-approve bm-node-restart"
                    :title="withKey('Stop this node\'s agent, release its claim and launch it again', 'restart')"
                    @click="restart(nodeById.get(placed.id)!)"
                  >
                    {{ resumeOf(nodeById.get(placed.id)!) ? '↻' : '↻ restart' }}
                  </button>
                  <template v-if="nodeById.get(placed.id)!.kind === 'test-run-gate' && !isBorrowed(placed.id)">
                    <span
                      v-if="nodeById.get(placed.id)!.evidence"
                      class="bm-node-evidence"
                      :class="`is-${nodeById.get(placed.id)!.evidence}`"
                      :title="evidenceTitle(nodeById.get(placed.id)!.evidence!)"
                    >
                      {{ evidenceLabel(nodeById.get(placed.id)!.evidence!) }}
                    </span>
                    <button
                      v-if="nodeById.get(placed.id)!.assertionsAllowed"
                      type="button"
                      class="bm-node-approve is-asserted"
                      :title="`asserted results allowed by ${nodeById.get(placed.id)!.assertionsAllowed!.by} — click to require observed evidence again`"
                      @click="withdrawAsserted(nodeById.get(placed.id)!)"
                    >
                      ✓ asserted ok
                    </button>
                    <button
                      v-else-if="nodeById.get(placed.id)!.status !== 'done'"
                      type="button"
                      class="bm-node-approve"
                      title="Let an agent's own reported result decide this gate, for a suite Stoat cannot observe"
                      @click="allowAsserted(nodeById.get(placed.id)!)"
                    >
                      allow asserted
                    </button>
                    <button
                      v-if="nodeById.get(placed.id)!.stalePass && !isBorrowed(placed.id)"
                      type="button"
                      class="bm-node-approve bm-node-findings"
                      data-test="accept-stale"
                      :title="`${nodeById.get(placed.id)!.detail ?? 'its pass is stale'}. Accepting this pass as it stands lets what depends on it go on; a newer run replaces the acceptance (stoat#256).`"
                      @click="acceptStalePass(nodeById.get(placed.id)!)"
                    >accept as it stands</button>
                    <button
                      v-if="nodeById.get(placed.id)!.stalePassAccepted && !isBorrowed(placed.id)"
                      type="button"
                      class="bm-node-approve is-approved"
                      data-test="take-back-stale"
                      :title="`${nodeById.get(placed.id)!.stalePassAccepted!.by} accepted its stale pass as it stands. Taking it back holds what depends on it again.`"
                      @click="takeBackStalePass(nodeById.get(placed.id)!)"
                    >✓ accepted stale</button>
                    <button
                      v-if="nodeById.get(placed.id)!.status === 'done'"
                      type="button"
                      class="bm-node-approve bm-node-reverify"
                      title="Verify this gate again: its last pass stops counting (stoat#124)"
                      @click="reverify(nodeById.get(placed.id)!)"
                    >
                      ⟲ re-verify
                    </button>
                  </template>
                  <a
                    v-if="nodeById.get(placed.id)!.checks && ciLink(nodeById.get(placed.id)!) && !nodeById.get(placed.id)!.prs?.length"
                    class="bm-ci"
                    :data-checks="nodeById.get(placed.id)!.checks"
                    :href="ciLink(nodeById.get(placed.id)!)!"
                    target="_blank"
                    rel="noopener"
                    :title="`CI: ${nodeById.get(placed.id)!.checks}${nodeById.get(placed.id)!.checkCounts ? ` — ${ciWords(nodeById.get(placed.id)!.checkCounts!)}` : ''}`"
                  >
                    {{ ciGlyph(nodeById.get(placed.id)!.checks!) }} CI<span
                      v-if="nodeById.get(placed.id)!.checkCounts"
                      class="bm-ci-counts"
                    >{{ ` ${ciShort(nodeById.get(placed.id)!.checkCounts!)}` }}</span>
                  </a>
                  <a
                    v-if="externalLink(nodeById.get(placed.id)!)"
                    :href="externalLink(nodeById.get(placed.id)!)!"
                    target="_blank"
                    rel="noopener"
                  >
                    {{ nodeById.get(placed.id)!.ref }}
                  </a>
                  <!--
                    Drill-in leaves for Bobcat's own viewer. Bobcat is a separate MIT tool that
                    Stoat observes over HTTP, so the run card lives there — linking out to the
                    real one beats rendering a second, staler copy of it here.
                  -->
                  <a
                    v-if="nodeById.get(placed.id)!.runId"
                    :href="`${bobcatUrl}/runs/${nodeById.get(placed.id)!.runId}`"
                    target="_blank"
                    rel="noopener"
                  >
                    run ↗
                  </a>
                </div>
              </template>
            </NodeCardBody>
          </div>
        </div>
      </div>
    </div>

    <!-- The cards as rows, what needs a person first (stoat#243), with bulk go-aheads. -->
    <div v-if="status && view === 'table'" ref="tableRef" class="bm-plan-table-view">
      <PlanTable
        :slug="slug"
        :groups="tableGroups"
        :node-by-id="nodeById"
        :cursor="cursor"
        :selected="selected"
        :lens-label="lens === 'all' ? null : lensLabels[lens]"
        @focus="focusCard"
        @zoom="(id: string) => zoom({ target: null }, id)"
        @toggle="(id: string) => (selected = toggled(selected, id))"
        @toggle-all="(ids: string[]) => (selected = toggledAll(selected, ids))"
        @select="(ids: string[]) => (selected = new Set(ids))"
        @approve="approveSelected"
        @withdraw="withdrawSelected"
        @clear="selected = new Set()"
      />
    </div>

    <!-- Space's peek (stoat#252): the focused card in brief, following the focus until Space or Esc closes it. -->
    <aside v-if="peeked" class="bm-peek" data-test="peek" :style="{ '--plan-color': peeked.color }" aria-live="polite">
      <div class="bm-peek-head">
        <NodeKindIcon :kind="peeked.kind" />
        <strong>{{ cursor }}</strong>
        <span class="bm-peek-status" :data-status="shownStatus(peeked)">{{ shownStatus(peeked) }}<template v-if="landingText(peeked)"> · {{ landingText(peeked) }}</template></span>
        <span v-if="peeked.stance" class="bm-peek-stance">{{ stanceIcons[peeked.stance] }} {{ peeked.stanceWhy }}</span>
      </div>
      <div class="bm-peek-title">{{ peeked.title }}</div>
      <div v-if="blockerLine(peeked)" class="bm-peek-line">{{ blockerLine(peeked) }}</div>
      <div v-if="shownDetail(peeked)" class="bm-peek-line">{{ withProof(peeked, shownDetail(peeked)) }}</div>
      <div v-if="peeked.claimedBy" class="bm-peek-line">⚑ {{ peeked.claimedBy }}{{ peeked.claimHealth ? ` (${peeked.claimHealth})` : '' }}</div>
      <div v-if="peeked.question" class="bm-peek-line">? {{ peeked.question.agent }} asks: {{ peeked.question.text }}</div>
      <div v-if="peeked.needs?.length" class="bm-peek-line">You owe: {{ peeked.needs.join(', ') }}</div>
      <div v-if="peeked.ref" class="bm-peek-line">{{ peeked.ref }}{{ peeked.repository && !peeked.ref.startsWith(peeked.repository) ? ` · ${peeked.repository}` : '' }}</div>
      <div class="bm-peek-keys">{{ keysOf('open') }} open · {{ keysOf('actions') }} actions · {{ keysOf('peek') }} close</div>
    </aside>

    <NodePicker
      :open="picker !== null"
      :title="picker?.title ?? ''"
      :mode="picker?.mode ?? 'search'"
      :candidates="pickerCandidates"
      @close="picker = null"
      @pick="picked"
    />

    <NodeActionsMenu
      v-if="target"
      :open="actionsOpen"
      :node-id="target.id"
      :actions="targetActions"
      @close="actionsOpen = false"
      @run="(id: NodeActionId) => runAction(id)"
    />

    <section v-if="status && view === 'activity'" class="bm-activity">
      <h3>
        Activity <span class="bm-activity-count">{{ activity.length }} of {{ timeline.length }}</span>
        <span class="bm-activity-filters">
          <button
            v-for="s in activitySources"
            :key="s.key"
            type="button"
            class="bm-activity-filter"
            :class="{ 'is-current': activitySource === s.key }"
            @click="activitySource = s.key"
          >{{ s.label }}</button>
        </span>
      </h3>
      <p v-if="timeline.length === 0" class="bm-activity-empty">Nothing has happened on this plan yet.</p>
      <div v-else class="bm-activity-list">
        <div
          v-for="(entry, i) in activity"
          :key="`${entry.at}-${i}`"
          class="bm-activity-row"
          :class="[`is-${entry.provenance}`, entry.tone ? `tone-${entry.tone}` : '', { 'is-person': entry.source === 'note' }]"
          :title="entry.source === 'note' ? 'a person\'s note: their word, moving nothing'
            : entry.provenance === 'asserted' ? 'asserted: a person or an agent said so' : 'observed: Stoat saw it'"
        >
          <span class="bm-activity-when">{{ historyWhen(entry.at) }}</span>
          <span class="bm-activity-source">{{ sourceLabel(entry.source) }}</span>
          <span class="bm-activity-what">
            <button
              v-if="entry.node && nodeById.has(entry.node)"
              type="button"
              class="bm-activity-node"
              :title="`Show '${entry.node}' on the graph`"
              @click="bringIntoView(entry.node)"
            >{{ entry.node }}</button>
            <span v-else-if="entry.node" class="bm-activity-node is-gone">{{ entry.node }}</span>
            <a v-if="entry.link" :href="entry.link" target="_blank" rel="noopener" class="bm-activity-summary">{{ entry.summary }}</a>
            <span v-else class="bm-activity-summary">{{ entry.summary }}</span>
          </span>
          <router-link
            v-if="entry.session"
            :to="{ name: 'agent', params: { sessionId: entry.session } }"
            class="bm-activity-by"
          >{{ entry.by }}</router-link>
          <span v-else class="bm-activity-by">{{ entry.by ?? '' }}</span>
        </div>
      </div>
    </section>

    <div v-if="status && view === 'yaml'">
      <p class="bm-yaml-hint">
        The plan as a schema-1 document. Importing it back changes nothing; the store is the
        record, and this is a copy of it.
      </p>
      <YamlView v-if="yaml !== null" :yaml="yaml" :file-name="`${slug}.yaml`" />
    </div>

    <ReviewFindings
      v-if="reviewingNode"
      :slug="slug"
      :node="reviewingNode.id"
      :review="reviewingNode.review ?? null"
      :kind="reviewingNode.kind"
      :open="reviewing !== null"
      @close="reviewing = null"
      @changed="plans.fetchStatus(slug)"
    />

    <NodeDetailDialog
      v-if="nodeId"
      :slug="slug"
      :node-id="nodeId"
      :open="true"
      @close="closeZoom"
      @zoom="zoomTo"
      @changed="fetchTimeline"
    />

    <NodeEditor
      v-if="status"
      :slug="slug"
      :nodes="status.nodes"
      :request="editor"
      @close="editor = null"
      @saved="nodeSaved"
      @note="(id: string) => addNote(id)"
    />
  </div>
</template>

<style scoped>
/* What stands at the top of the window once the page scrolls (stoat#206, #208), for whatever has to clear it. It keeps
   the bar's room whenever the plan has needs, shown or not, so nothing resizes as the bar comes and goes. */
.bm-plan-page {
  --bm-plan-bar-h: 0px;
  --bm-plan-views-h: 30px;
  /* The board's own sticky header: since stoat#235 the band header of the band in view, sticky inside its band. */
  --bm-dag-columns-h: 34px;
}

.bm-plan-page.has-needs {
  --bm-plan-bar-h: 34px;
}

.bm-plan-needs-mark {
  /* Holds the panel's margin in, so this ends where the sticky bar begins. */
  display: flow-root;
}

.bm-plan-needs-sticky {
  position: sticky;
  top: 0;
  z-index: 21;
  height: 0;
}

.bm-plan-page-agents {
  margin-bottom: 8px;
}

/* Never wraps: a button that broke onto two lines beside a long issue link doubled the links row
   and squeezed the card's description. The link beside it ellipsizes instead. */
.bm-node-approve {
  flex-shrink: 0;
  white-space: nowrap;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 16px;
  color: var(--stoat-neutral-400);
  cursor: pointer;
}

/* How the node's PR lands (merge policy): a quiet outline when a person reviews, the running colour
   when the runner merges it on green, since that is the one where something happens on its own. */
.bm-node-merge {
  flex-shrink: 0;
  white-space: nowrap;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  font-size: 11px;
  line-height: 16px;
  color: var(--stoat-neutral-400);
  cursor: pointer;
}

.bm-node-merge.is-merge-on-green {
  border-color: var(--bm-state-running);
  color: var(--bm-state-running);
}

.bm-node-merge:hover {
  border-color: var(--stoat-accent-600);
  color: var(--stoat-accent-300);
}

.bm-node-approve:hover {
  border-color: var(--stoat-accent-600);
  color: var(--stoat-accent-300);
}

.bm-node-approve.is-approved {
  border-color: var(--bm-state-passed);
  color: var(--bm-state-passed);
}

.bm-node-approve.is-asserted {
  border-color: var(--bm-state-retrying);
  color: var(--bm-state-retrying);
}

.bm-node-evidence {
  padding: 0 5px;
  border-radius: 4px;
  font-size: 11px;
  line-height: 16px;
  /* One line like its neighbours: "gate exec" wrapping to two doubled the links row on a failed
     gate (restart + evidence + allow asserted), and the card squeezed every other row to fit. */
  white-space: nowrap;
  color: var(--stoat-neutral-300);
  background: var(--stoat-surface-soft);
}

/* An agent's word is never drawn like an observation. */
.bm-node-evidence.is-asserted {
  color: var(--bm-state-retrying);
  border: 1px dashed var(--bm-state-retrying);
}

.bm-yaml-hint {
  margin: 0 0 12px;
  color: var(--stoat-neutral-500);
  font-size: 13px;
}

.bm-plan-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px 16px;
  flex-wrap: wrap;
  margin-bottom: 12px;
}

.bm-plan-heading,
.bm-plan-controls {
  display: flex;
  align-items: center;
  gap: 8px 12px;
  flex-wrap: wrap;
  min-width: 0;
}

.bm-plan-heading h2 {
  margin: 0;
}

/* Element Plus spaces a button from the one before it; these rows space their own. */
.bm-plan-controls .el-button + .el-button {
  margin-left: 0;
}

.bm-plan-list {
  display: flex;
  flex-direction: column;
  gap: 2px;
  max-height: 360px;
  overflow-y: auto;
}

.bm-plan-option {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 4px 6px;
  border-radius: 4px;
  font-size: 13px;
  color: var(--stoat-neutral-200);
  text-decoration: none;
}

.bm-plan-option:hover {
  background: rgba(147, 151, 171, 0.08);
}

/* The plan being viewed: a soft fill of its own colour, so the list doubles as "you are here". */
.bm-plan-option.is-current {
  background: color-mix(in srgb, var(--plan-color) 18%, transparent);
}

.bm-plan-option-title {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.bm-chip-swatch {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--plan-color);
  flex: none;
}

.bm-go-worked {
  margin-left: auto;
}

/* stoat#178: the plan's running cost. */
.bm-plan-cost {
  font-size: 12px;
  color: var(--bm-menu-text);
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 10px;
  padding: 1px 8px;
  white-space: nowrap;
}

/* stoat#120: the plan's lead agent, beside the title. */
.bm-plan-lead {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 0 4px 0 8px;
  border: 1px solid var(--bm-state-running);
  border-radius: 10px;
  font-size: 12px;
  line-height: 20px;
}

.bm-plan-lead.is-gone {
  border-style: dashed;
  opacity: 0.7;
}

.bm-plan-lead a {
  color: inherit;
  text-decoration: none;
}

.bm-plan-rename {
  border: none;
  background: none;
  padding: 0 4px;
  cursor: pointer;
  color: var(--el-text-color-secondary);
  font-size: 15px;
}

.bm-plan-rename:hover {
  color: var(--el-text-color-primary);
}

.bm-plan-lead-clear {
  border: none;
  background: none;
  padding: 0 2px;
  cursor: pointer;
  color: inherit;
}

.bm-activity-row.is-person .bm-activity-summary {
  font-style: italic;
}

.bm-go-worked + .bm-add-node {
  margin-left: 8px;
}

/* A card's edit control: quiet until the card is looked at. */
.bm-node-edit {
  padding: 0 2px;
  border: none;
  background: none;
  color: var(--stoat-neutral-500);
  font-size: 12px;
  line-height: 1;
  cursor: pointer;
}

.bm-node-expedite {
  padding: 0 2px;
  border: none;
  background: none;
  color: var(--stoat-neutral-500);
  font-size: 12px;
  line-height: 1;
  cursor: pointer;
}

.bm-node-cloud {
  padding: 0 2px;
  border: none;
  background: none;
  color: var(--stoat-neutral-500);
  font-size: 12px;
  line-height: 1;
  cursor: pointer;
}

.bm-node-machine {
  padding: 0 2px;
  border: none;
  background: none;
  color: var(--stoat-neutral-500);
  font-size: 11px;
  line-height: 1;
  cursor: pointer;
  opacity: 0.55;
}

.bm-node-machine:hover {
  opacity: 1;
}

/* Heavy or exclusive (stoat#236): how much of the machine it takes, in the warning colour. */
.bm-node-machine.is-on {
  opacity: 1;
  color: var(--el-color-warning);
}

.bm-plan-toggle {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 10px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-400);
  font-size: 12px;
  cursor: pointer;
}

.bm-plan-toggle.is-on {
  border-color: var(--el-color-primary);
  color: var(--el-color-primary);
}

.bm-node-cloud:hover {
  color: var(--stoat-accent-300);
}

/* Kept for a cloud agent (stoat#140): never a local slot. */
.bm-node-cloud.is-cloud {
  color: var(--el-color-primary);
}

.bm-node-expedite:hover {
  color: var(--stoat-accent-300);
}

/* Expedited (stoat#131): the runner's next launch, so it reads as the running colour, like auto-merge. */
.bm-node-expedite.is-expedited {
  color: var(--bm-state-running);
  font-weight: 700;
}

.bm-node[data-expedited='true'] {
  box-shadow: 0 0 0 1px var(--bm-state-running);
}

.bm-node-edit.is-pushed {
  margin-left: auto;
}

.bm-node-edit:hover {
  color: var(--stoat-accent-300);
}

/* Sticky under the views row, like it: the window scrolls past the board's own height, and a tools row that scrolled with
   the page ended up half under the views, its buttons cut in two. 32px, which the board's max-height leaves room for. */
.bm-board-tools {
  position: sticky;
  top: calc(var(--bm-plan-bar-h) + var(--bm-plan-views-h));
  z-index: 19;
  box-sizing: border-box;
  display: flex;
  align-items: center;
  gap: 8px;
  height: 32px;
  margin: 0 -20px;
  padding: 0 20px 8px;
  background: var(--stoat-ground);
}

/* Both scrollbars stay on the window once the views stick (stoat#214): the board takes what the window has left under the
   sticky bars and the board's own sticky tools row (32px), and never less than a usable board on a short window. No padding on top:
   a sticky header stops at the padding's edge, and cards would show above it. */
.bm-dag-scroll {
  box-sizing: border-box;
  max-height: max(320px, calc(100vh - var(--bm-plan-bar-h) - var(--bm-plan-views-h) - 32px));
  overflow: auto;
  padding: 0 4px 24px;
}

.bm-dag {
  position: relative;
  margin-top: 8px;
}

.bm-edges {
  position: absolute;
  inset: 0;
  pointer-events: none;
}

.bm-edge {
  fill: none;
  stroke: var(--stoat-neutral-700);
  stroke-width: 1.5;
  stroke-dasharray: 5 4;
}

.bm-edge[data-done='true'] {
  stroke: var(--bm-state-passed);
  stroke-dasharray: none;
}

.bm-node {
  position: absolute;
  box-sizing: border-box;
  /* A jump lands a card clear of what stands at the top of the window. */
  scroll-margin-top: calc(var(--bm-plan-bar-h) + var(--bm-plan-views-h) + var(--bm-dag-columns-h));
  scroll-margin-bottom: 8px;
  /* A click on the card zooms into it (stoat#139). */
  cursor: zoom-in;
  border: 1px solid var(--stoat-neutral-800);
  /* The home plan's colour: the same hue the ready board uses for this plan. */
  border-left: 4px solid var(--plan-color, var(--stoat-neutral-800));
  border-radius: 6px;
  background: var(--stoat-surface);
  padding: 8px 10px;
  overflow: hidden;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

/* A row never shrinks below its line: content taller than the arithmetic height (cardHeight) is cut
   at the card's bottom edge, where it shows, instead of squeezing every row's text to ~10px. */
.bm-node > * {
  flex-shrink: 0;
}

/* A borrowed node — owned by another plan, drawn here because something depends on it. */
.bm-node[data-borrowed='true'] {
  border-style: dashed;
  border-left-style: solid;
  background: var(--stoat-surface-soft);
}

.bm-node[data-ready='true'] {
  box-shadow: 0 0 0 2px var(--stoat-accent-700);
}

.bm-node-head > * {
  flex: none;
}

/* "An agent is on this right now": a turning ring in the accent, per the brand, in the card's head
   and on the go-to-running button. */
.bm-spinner {
  display: inline-block;
  width: 9px;
  height: 9px;
  box-sizing: border-box;
  border-radius: 50%;
  border: 2px solid rgba(145, 132, 217, 0.25);
  border-top-color: var(--stoat-accent);
  animation: bm-spin 0.8s linear infinite;
  flex: none;
}

.bm-go-worked .bm-spinner {
  margin-right: 6px;
  vertical-align: -1px;
}

@keyframes bm-spin {
  to { transform: rotate(360deg); }
}

/* The whole card says it too: a slow accent glow, so a worked card is found at a glance on a wide board. */
.bm-node[data-worked='true'] {
  animation: bm-worked-glow 2.4s ease-in-out infinite;
}

@keyframes bm-worked-glow {
  0%, 100% { box-shadow: 0 0 0 1px rgba(145, 132, 217, 0.55), 0 0 6px rgba(145, 132, 217, 0.15); }
  50% { box-shadow: 0 0 0 1px rgba(145, 132, 217, 1), 0 0 16px rgba(145, 132, 217, 0.45); }
}

/* A status change flashes once in the new status's colour; "go to running" rings the card it shows.
   On an overlay, so neither fights the worked glow for the card's own animation. */
.bm-node {
  --flash-color: var(--stoat-accent);
}

.bm-node[data-status='done'] {
  --flash-color: var(--bm-state-passed);
}

.bm-node[data-status='failed'],
.bm-node[data-status='failing'],
.bm-node[data-status='missing'],
.bm-node[data-status='mismatch'] {
  --flash-color: var(--bm-state-failed);
}

.bm-node[data-status='running'] {
  --flash-color: var(--bm-state-running);
}

.bm-node[data-flash='true']::after,
.bm-node[data-focus='true']::after {
  content: '';
  position: absolute;
  inset: 0;
  border-radius: inherit;
  pointer-events: none;
}

.bm-node[data-flash='true']::after {
  animation: bm-status-flash 1.8s ease-out forwards;
}

.bm-node[data-focus='true']::after {
  animation: bm-focus-ring 1.6s ease-out forwards;
}

/* The keyboard's focus (stoat#251): a steady ring, unlike the flash, that stays until the focus moves. */
.bm-node[data-cursor='true'] {
  outline: 2px solid var(--stoat-accent);
  outline-offset: 2px;
}

.bm-peek {
  position: fixed;
  right: 20px;
  bottom: 20px;
  z-index: 30;
  width: 360px;
  max-width: calc(100vw - 40px);
  padding: 10px 12px;
  border: 1px solid var(--stoat-neutral-700);
  border-left: 3px solid var(--plan-color, var(--stoat-accent));
  border-radius: 6px;
  background: var(--stoat-ground);
  box-shadow: 0 6px 24px rgba(0, 0, 0, 0.35);
  font-size: 12px;
}

.bm-peek-head {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}

.bm-peek-status {
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
}

.bm-peek-stance {
  color: var(--stoat-neutral-400);
}

.bm-peek-title {
  margin: 6px 0 4px;
  font-size: 13px;
  font-weight: 600;
}

.bm-peek-line {
  margin-top: 3px;
  color: var(--stoat-neutral-300, inherit);
}

.bm-peek-keys {
  margin-top: 8px;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

@keyframes bm-status-flash {
  0% { box-shadow: inset 0 0 0 2px var(--flash-color); background: color-mix(in srgb, var(--flash-color) 28%, transparent); }
  100% { box-shadow: inset 0 0 0 2px transparent; background: transparent; }
}

@keyframes bm-focus-ring {
  0%, 60% { box-shadow: inset 0 0 0 2px var(--stoat-accent); }
  100% { box-shadow: inset 0 0 0 2px transparent; }
}

@media (prefers-reduced-motion: reduce) {
  .bm-spinner,
  .bm-node[data-worked='true'],
  .bm-node[data-flash='true']::after,
  .bm-node[data-focus='true']::after {
    animation: none;
  }

  .bm-spinner {
    border-color: var(--stoat-accent);
  }

  .bm-node[data-worked='true'] {
    box-shadow: 0 0 0 1px var(--stoat-accent);
  }
}

.bm-ci {
  flex-shrink: 0;
  font-weight: 600;
}

.bm-ci-counts {
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}

.bm-ci[data-checks='success'] { color: var(--bm-state-passed) !important; }
.bm-ci[data-checks='failure'],
.bm-ci[data-checks='error'] { color: var(--bm-state-failed) !important; }
.bm-ci[data-checks='pending'],
.bm-ci[data-checks='expected'] { color: var(--bm-state-running) !important; }

/* A direct child of the page, so it stays up for the page's whole length. It bleeds over .bm-main's padding, or what
   scrolls under it would show either side. */
.bm-plan-views {
  position: sticky;
  top: var(--bm-plan-bar-h);
  z-index: 20;
  box-sizing: border-box;
  display: flex;
  gap: 16px;
  height: var(--bm-plan-views-h);
  margin: 0 -20px 12px;
  padding: 0 20px;
  background: var(--stoat-ground);
  border-bottom: 1px solid var(--bm-divider);
}

.bm-plan-view {
  padding: 6px 2px;
  border: none;
  border-bottom: 2px solid transparent;
  margin-bottom: -1px;
  background: none;
  font: inherit;
  font-size: 13px;
  color: var(--stoat-neutral-500);
  cursor: pointer;
}

.bm-plan-view:hover {
  color: var(--stoat-neutral-200);
}

.bm-plan-view.is-current {
  border-bottom-color: var(--stoat-accent);
  color: var(--stoat-coat);
}

.bm-activity {
  max-width: 920px;
}

.bm-activity-empty {
  margin: 0;
  color: var(--stoat-neutral-500);
  font-size: 13px;
}

.bm-activity h3 {
  font-size: 14px;
  margin: 0 0 8px;
}

.bm-activity-count {
  color: var(--stoat-neutral-500);
  font-size: 12px;
  font-weight: 400;
}

.bm-activity-filters {
  display: inline-flex;
  gap: 4px;
  margin-left: 12px;
  vertical-align: 1px;
}

.bm-activity-filter {
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 4px;
  background: none;
  font-size: 11px;
  line-height: 18px;
  color: var(--stoat-neutral-500);
  cursor: pointer;
}

.bm-activity-filter.is-current {
  border-color: var(--stoat-accent);
  color: var(--stoat-neutral-200);
}

.bm-activity-list {
  border-top: 1px solid var(--bm-divider);
}

.bm-activity-row {
  display: grid;
  grid-template-columns: 112px 56px minmax(0, 1fr) auto;
  align-items: baseline;
  gap: 12px;
  padding: 5px 0;
  border-bottom: 1px solid var(--bm-divider);
  font-size: 12px;
}

.bm-activity-when {
  color: var(--stoat-neutral-500);
  white-space: nowrap;
}

.bm-activity-source {
  color: var(--stoat-neutral-500);
  text-transform: uppercase;
  letter-spacing: 0.04em;
  font-size: 10px;
}

.bm-activity-what {
  min-width: 0;
  color: var(--stoat-neutral-300);
  overflow-wrap: anywhere;
}

.bm-activity-node {
  margin-right: 6px;
  padding: 0 5px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font: inherit;
  font-weight: 600;
  color: var(--stoat-neutral-200);
  cursor: pointer;
}

.bm-activity-node:hover {
  border-color: var(--stoat-accent);
}

.bm-activity-node.is-gone {
  cursor: default;
  color: var(--stoat-neutral-500);
}

a.bm-activity-summary {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-activity-row.tone-passed .bm-activity-summary {
  color: var(--bm-state-passed);
}

.bm-activity-row.tone-failed .bm-activity-summary {
  color: var(--bm-state-failed);
}

.bm-activity-row.tone-running .bm-activity-summary {
  color: var(--bm-state-running);
}

/* An agent's or a person's word, never drawn like an observation (the card's asserted pill does the same). */
.bm-activity-row.is-asserted .bm-activity-summary {
  font-style: italic;
}

.bm-activity-by {
  color: var(--stoat-neutral-500);
  white-space: nowrap;
  text-decoration: none;
}

a.bm-activity-by:hover {
  color: var(--bm-link);
}

.bm-node-links {
  margin-top: auto;
  display: flex;
  align-items: center;
  /* 6px, not 10: a failed gate's three (restart, evidence, allow asserted) need the room. */
  gap: 6px;
  min-width: 0;
  overflow: hidden;
  font-size: 12px;
}

.bm-node-links a {
  color: var(--bm-link);
  text-decoration: none;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

/* The node-state grammar, extending the run cards' running/passed/failed/retrying tokens:
   evidence states use the same colors; coordination-only states stay neutral. */
.bm-node[data-status='done'] {
  border-left-color: var(--bm-state-passed);
  background: var(--bm-state-passed-bg);
}

.bm-node[data-status='failed'],
.bm-node[data-status='missing'],
.bm-node[data-status='mismatch'] {
  border-left-color: var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
}

/* stoat#121: failed, with its agent still on it — the red edge without the red fill of a verdict. */
.bm-node[data-status='failing'] {
  border-left-color: var(--bm-state-failed);
}

.bm-node[data-status='running'] {
  border-left-color: var(--bm-state-running);
  background: var(--bm-state-running-bg);
}

.bm-node[data-status='claimed'],
.bm-node[data-status='pr-open'],
.bm-node[data-status='abandoned'],
.bm-node[data-status='stale'],
.bm-node[data-status='findings'],
.bm-node[data-status='partial'],
.bm-node[data-status='fixing'] {
  border-left-color: var(--bm-state-retrying);
  background: var(--bm-state-retrying-bg);
}

.bm-node[data-status='unrealized'] {
  border-style: dashed;
}

.bm-node[data-status='unknown'] {
  opacity: 0.75;
}

.bm-plan-errors {
  margin: 0;
  padding-left: 18px;
}

/* The lens (stoat#234): in the sticky views row, so it adds nothing to what stands at the top of the window. */
.bm-plan-views-right {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-left: auto;
  min-width: 0;
}

.bm-plan-bar-controls {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-shrink: 0;
}

.bm-plan-bar-button {
  padding: 1px 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-300);
  font: inherit;
  font-size: 12px;
  cursor: pointer;
}

.bm-plan-bar-button:hover {
  border-color: var(--stoat-accent-300);
  color: var(--stoat-accent-300);
}

/* A repository's band (stoat#235): under the cards, its header pinned to the board's left edge as it scrolls sideways. */
.bm-band {
  position: absolute;
  left: 0;
  box-sizing: border-box;
  border-top: 1px solid var(--bm-divider);
  background: color-mix(in srgb, var(--stoat-surface) 35%, transparent);
  pointer-events: none;
}

/* Sticky on both edges, inside its band: it stays at the board's top and left while a person reads the band, and leaves with it. */
.bm-band-sticky {
  display: flex;
  align-items: center;
  gap: 6px;
  position: sticky;
  top: 0;
  left: 0;
  z-index: 2;
  box-sizing: border-box;
  width: max-content;
  height: 30px;
  padding: 6px 8px 0 4px;
  border-radius: 0 0 6px 0;
  background: var(--stoat-ground);
  pointer-events: auto;
}

.bm-band-fold {
  flex: none;
  width: 18px;
  padding: 0;
  border: none;
  background: none;
  color: var(--stoat-neutral-200);
  font: inherit;
  font-size: 10px;
  line-height: 1;
  cursor: pointer;
}

.bm-band-fold:hover {
  color: var(--stoat-accent-300);
}

.bm-band-folded {
  flex: none;
  color: var(--stoat-neutral-400);
  font-size: 12px;
  white-space: nowrap;
}

.bm-plan-lens {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 0;
  overflow-x: auto;
  white-space: nowrap;
  font-size: 12px;
}

.bm-plan-lens-option,
.bm-plan-lens-default,
.bm-plan-lens-step button,
.bm-plan-lens-trace button {
  padding: 1px 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  background: none;
  color: var(--stoat-neutral-300);
  font: inherit;
  cursor: pointer;
}

.bm-plan-lens-option:hover,
.bm-plan-lens-default:hover {
  border-color: var(--stoat-accent-300);
  color: var(--stoat-accent-300);
}

.bm-plan-lens-option.is-current {
  border-color: var(--stoat-accent);
  background: color-mix(in srgb, var(--stoat-accent) 18%, transparent);
  color: var(--stoat-neutral-100);
}

.bm-plan-lens-option.is-you.is-current { border-color: var(--bm-state-retrying); background: var(--bm-state-retrying-bg); }
.bm-plan-lens-option.is-stuck.is-current { border-color: var(--bm-state-failed); background: var(--bm-state-failed-bg); }
.bm-plan-lens-option.is-moving.is-current { border-color: var(--bm-state-running); }

.bm-plan-lens-count {
  font-variant-numeric: tabular-nums;
  opacity: 0.75;
}

.bm-plan-lens-step,
.bm-plan-lens-trace {
  color: var(--stoat-neutral-400);
  font-variant-numeric: tabular-nums;
}

.bm-plan-lens-step button,
.bm-plan-lens-trace button {
  padding: 0 6px;
}

.bm-plan-lens-default {
  opacity: 0.6;
}

.bm-plan-lens-default.is-on {
  opacity: 1;
}

/* A muted card steps back without disappearing: it is still the board a person reads, only quieter. */
.bm-node[data-lens='muted'] {
  opacity: 0.28;
  filter: grayscale(0.85);
  transition: opacity 0.15s;
}

.bm-node[data-lens='muted']:hover {
  opacity: 0.6;
}

/* The focused card is never muted (stoat#251): `n` and search go to a card whatever the lens, and it must be seen. */
.bm-node[data-lens='muted'][data-cursor='true'] {
  opacity: 1;
  filter: none;
}

.bm-node[data-lens='muted'][data-stance='waiting'] {
  cursor: crosshair;
}

.bm-node[data-lens='on'][data-stance='you'] { box-shadow: 0 0 0 2px var(--bm-state-retrying); }
.bm-node[data-lens='on'][data-stance='broken'] { box-shadow: 0 0 0 2px var(--bm-state-failed); }
.bm-node[data-lens='on'][data-stance='held'] { box-shadow: 0 0 0 2px var(--stoat-neutral-400); }
.bm-node[data-lens='on'][data-stance='moving'] { box-shadow: 0 0 0 2px var(--bm-state-running); }
.bm-node[data-traced='true'] { box-shadow: 0 0 0 2px var(--stoat-accent); }

.bm-edge[data-lens='muted'] {
  opacity: 0.15;
}

.bm-edge[data-lens='lit'] {
  stroke: var(--stoat-accent);
  stroke-width: 2.5;
  stroke-dasharray: none;
}

/* The board's outline while the plan loads (stoat#237). */
.bm-plan-skeleton {
  display: grid;
  grid-template-columns: repeat(auto-fill, 240px);
  gap: 20px 72px;
  margin-top: 16px;
}

.bm-plan-skeleton-card {
  height: 118px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 6px;
  background: var(--stoat-surface);
  animation: bm-skeleton-pulse 1.4s ease-in-out infinite;
}

@keyframes bm-skeleton-pulse {
  0%, 100% { opacity: 0.45; }
  50% { opacity: 0.8; }
}

@media (prefers-reduced-motion: reduce) {
  .bm-plan-skeleton-card {
    animation: none;
  }
}
</style>
