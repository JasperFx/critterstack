<script setup lang="ts">
import RepoIcon from '@/components/RepoIcon.vue'
import AgentCard from '@/components/AgentCard.vue'
import NodeDetailDialog from '@/components/NodeDetailDialog.vue'
import { agentBoard, missingPlans, type AgentRoster, type RosterSession, type RunnerRow } from '@/lib/agentBoard'
import { currentActor } from '@/lib/actor'
import { fetchPlanRunners, sendPlanRunnerCommand, type PlanRunner } from '@/lib/planRunners'
import { useChatStore } from '@/stores/chat-store'
import { usePlansStore } from '@/stores/plans-store'
import { ElMessage } from 'element-plus'
import { computed, onMounted, onUnmounted, ref } from 'vue'

/**
 * The Agents page (issue #11, rebuilt as #246's board): who is doing what, and how far along it is. Every live agent once
 * (`lib/agentBoard.ts`): the plan runners and their workers, grouped by plan in the plan's repository order, a plan's lead,
 * the sessions holding claims, the idle ones, and the ended ones folded away. Each claim is the plan board's own card
 * (`NodeCardBody` over the plans store's `NodeStatus`, through `AgentCard`), so the two pages cannot disagree about a node.
 *
 * Read-mostly: a runner's Pause and Resume, `restart` on a connected runner's own worker, `? answer`, a resume command to
 * copy and eject on an ended session. Everything else a person decides stays on the plan page. A card's click opens the node
 * in place (decision 6), so the roster keeps its place.
 */

const plans = usePlansStore()
const chat = useChatStore()

const roster = ref<AgentRoster | null>(null)
const runners = ref<PlanRunner[]>([])
/** The page's clock, moved on every poll: the board's ages ("active 20s ago", "quiet 47m") are as of the last answer. */
const now = ref(Date.now())

// Per-viewer ejection: a stopped session's file lingers on disk for days, so a backend delete
// would just be re-observed on the next sweep AND would break the observe-never-own stance —
// the roster is a derivation, not a thing Stoat owns. So "eject" is a local hide by session id,
// remembered in this browser. It only offers on ENDED sessions; a live one belongs on the board.
const dismissed = ref<Set<string>>(loadDismissed())

function loadDismissed(): Set<string> {
  try {
    return new Set(JSON.parse(localStorage.getItem('stoat.dismissedAgents') ?? '[]') as string[])
  } catch {
    return new Set()
  }
}

function dismiss(sessionId: string): void {
  const next = new Set(dismissed.value)
  next.add(sessionId)
  dismissed.value = next
  try {
    localStorage.setItem('stoat.dismissedAgents', JSON.stringify([...next]))
  } catch {
    // A viewer with storage blocked still gets the hide for this session.
  }
}

function restoreDismissed(): void {
  dismissed.value = new Set()
  try {
    localStorage.removeItem('stoat.dismissedAgents')
  } catch {
    // ignore
  }
}

const showEnded = ref(false)

const board = computed(() => (roster.value ? agentBoard(roster.value, runners.value, plans.statuses, now.value) : null))

/** The live sessions' rows, today's list: those holding claims first, then those holding nothing. */
const activeRows = computed(() => [...(board.value?.working ?? []), ...(board.value?.idle ?? [])]
  .filter((row) => !dismissed.value.has(row.session.sessionId)))

const endedRows = computed(() => (board.value?.ended ?? []).filter((row) => !dismissed.value.has(row.session.sessionId)))

const dismissedCount = computed(
  () => (roster.value?.sessions ?? []).filter((x) => dismissed.value.has(x.sessionId)).length,
)

/** Anything live on the board at all: a runner, a lead, a session at work or idle. */
const anyLive = computed(() => !!board.value &&
  (board.value.runners.length > 0 || board.value.leads.length > 0 || activeRows.value.length > 0))

const nothingObserved = computed(() => !roster.value || (roster.value.sessions.length === 0 && runners.value.length === 0))

async function fetchRoster(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) roster.value = (await response.json()) as AgentRoster
  } catch {
    // Keep the last roster rather than blanking — same stance as the plans store.
  }
}

async function fetchRunners(): Promise<void> {
  try {
    const answer = await fetchPlanRunners()
    if (Array.isArray(answer)) runners.value = answer
  } catch {
    // Keep the last list: the sessions still show without it.
  }
}

/**
 * The cards are the plans store's, so the page asks for any plan a claim or a runner names that the store does not hold
 * yet: the Agents page has its cards without a plan page having been opened first. A plan the server called invalid is
 * not asked again.
 */
function fetchMissingStatuses(): void {
  for (const slug of missingPlans(roster.value, runners.value, plans.statuses)) {
    if (!(slug in plans.invalid)) void plans.fetchStatus(slug)
  }
}

async function refresh(): Promise<void> {
  await Promise.all([fetchRoster(), fetchRunners()])
  now.value = Date.now()
  fetchMissingStatuses()
}

// Sessions change at the poller's sweep cadence (5s default) and runners are not pushed; a 10s poll keeps the roster
// honest without a push contract, and only lives while this view is mounted. Cards are pushed already (the plans store).
let timer: ReturnType<typeof setInterval> | null = null

onMounted(() => {
  void refresh()
  // A plan's lead is read off its status, so every valid plan's is asked for once; the socket's hydration does the same.
  void plans.fetchPlans().then(() => Promise.all(plans.summaries
    .filter((p) => p.valid && !(p.slug in plans.statuses))
    .map((p) => plans.fetchStatus(p.slug))))
  timer = setInterval(() => void refresh(), 10_000)
})

onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
})

/** The node zoomed in place (decision 6): NodeDetailDialog over the roster, never a trip to the plan. */
const zoomed = ref<{ plan: string; node: string } | null>(null)

function zoom(plan: string, node: string): void {
  zoomed.value = { plan, node }
}

function answer(plan: string, node: string): void {
  chat.open(plan, node)
}

/** Pause or Resume, the runner commands the plan page already sends. */
async function command(row: RunnerRow, kind: 'pause' | 'resume'): Promise<void> {
  const sent = await sendPlanRunnerCommand(row.runner.runnerId, kind, null, currentActor())
  if (!sent.ok) ElMessage.error(`The runner did not take it: ${sent.reason}`)
  await fetchRunners()
}

function planTitle(slug: string): string {
  return plans.statuses[slug]?.title ?? plans.summaryOf(slug)?.title ?? slug
}

/** Decision 7: a label, and the probe's health is left as it is. */
const QUIET_TITLE = 'No tool call for this long. A label only: whether the agent is there is the session probe\'s word'

/** Whether a runner row starts a new plan's group. */
function startsPlan(index: number): boolean {
  const rows = board.value?.runners ?? []
  return index === 0 || rows[index - 1]!.plan !== rows[index]!.plan
}

function when(at: string | null): string {
  if (!at) return ''
  return new Date(at).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })
}

function shortId(sessionId: string): string {
  return sessionId.length > 12 ? `${sessionId.slice(0, 12)}…` : sessionId
}

/**
 * Where a session runs. A declared agent has no pid this box could probe, so it reads by its host
 * instead of a pid that would mean nothing.
 */
function location(session: RosterSession): string {
  const where = session.provenance === 'declared' ? `on ${session.declaration?.host ?? 'another host'}` : `pid ${session.pid}`
  return [session.cwd || null, where, shortId(session.sessionId)].filter((x) => x).join(' · ')
}
</script>

<template>
  <div>
    <h2>Agents</h2>

    <el-empty v-if="nothingObserved" description="No agent sessions observed on this box" />

    <template v-else-if="board">
      <div v-if="!anyLive" class="bm-muted bm-none-active">
        No active sessions right now<span v-if="endedRows.length"> — {{ endedRows.length }} ended below</span>.
      </div>

      <!-- The plan runners and the agents each holds (stoat#271): a worker is placed here by its runner's own report, and never
           listed again among the sessions. -->
      <section v-if="board.runners.length > 0" class="bm-agent-section" data-testid="runners">
        <h3>Runners</h3>
        <template v-for="(row, index) in board.runners" :key="row.runner.runnerId">
          <div v-if="startsPlan(index)" class="bm-runner-plan" data-testid="runner-plan">
            <router-link :to="{ name: 'plan', params: { slug: row.plan } }">{{ planTitle(row.plan) }}</router-link>
          </div>
          <div class="bm-runner" :data-runner-id="row.runner.runnerId" :data-state="row.runner.state" :data-attention="row.attention || undefined">
            <div class="bm-runner-head">
              <span class="bm-runner-glyph">⟳</span>
              <span class="bm-runner-repo"><RepoIcon :repository="row.runner.repository" :size="12" />{{ row.runner.repository ?? 'plan-level' }}</span>
              <span class="bm-runner-state" :data-state="row.runner.state" data-testid="runner-state">{{ row.state }}</span>
              <span class="bm-runner-slots" data-testid="runner-slots">{{ row.slots }}</span>
              <span class="bm-muted">{{ row.where }}</span>
              <span class="bm-runner-actions">
                <button v-if="row.canPause" type="button" class="bm-runner-button" data-testid="runner-pause" @click="command(row, 'pause')">Pause</button>
                <button v-if="row.canResume" type="button" class="bm-runner-button" data-testid="runner-resume" @click="command(row, 'resume')">Resume</button>
                <router-link :to="{ name: 'plan', params: { slug: row.plan } }" class="bm-runner-plan-link">plan ↗</router-link>
              </span>
            </div>
            <div v-if="row.runner.detail && !row.runner.connected" class="bm-muted bm-runner-detail">{{ row.runner.detail }}</div>
            <div v-if="row.cards.length > 0" class="bm-agent-cards">
              <AgentCard v-for="card in row.cards" :key="`${card.plan}/${card.node}`" :card="card" @zoom="zoom" @answer="answer" @changed="refresh" />
            </div>
            <!-- What it waits on a person for, on nodes it is not running (decision 3): a line each, opening the node in place. -->
            <div v-if="row.waiting.length > 0" class="bm-runner-waiting" data-testid="runner-waiting">
              <span class="bm-muted">waiting on you:</span>
              <a
                v-for="line in row.waiting"
                :key="`${line.kind}/${line.node}`"
                class="bm-runner-waiting-line"
                :href="`/plans/${encodeURIComponent(line.plan)}/nodes/${encodeURIComponent(line.node)}`"
                :title="line.detail"
                @click.prevent="zoom(line.plan, line.node)"
              >{{ line.icon }} {{ line.kind }} {{ line.node }}</a>
            </div>
          </div>
        </template>
      </section>

      <!-- A plan's lead (stoat#120): the session supervising the run, first responder for its workers' questions. -->
      <section v-if="board.leads.length > 0" class="bm-agent-section" data-testid="leads">
        <h3>Leads</h3>
        <div
          v-for="lead in board.leads"
          :key="lead.sessionId"
          class="bm-lead"
          :data-session="lead.sessionId"
          :data-gone="lead.gone || undefined"
        >
          <div class="bm-agent-head">
            <span class="bm-lead-glyph">★</span>
            <span>lead of</span>
            <router-link
              v-for="p in lead.plans"
              :key="p.plan"
              :to="{ name: 'plan', params: { slug: p.plan } }"
              class="bm-lead-plan"
            >{{ planTitle(p.plan) }}</router-link>
            <span class="bm-agent-name">{{ lead.agent }}</span>
            <span
              class="bm-agent-state"
              :data-state="lead.gone ? 'stopped' : (lead.session?.state ?? lead.plans[0]?.state ?? 'unknown')"
              data-testid="lead-state"
            >{{ lead.gone ? 'gone' : (lead.session?.state ?? lead.plans[0]?.state ?? 'unknown') }}</span>
            <span class="bm-muted">since {{ when(lead.plans[0]?.since ?? null) }}</span>
            <span v-if="lead.active" class="bm-muted">{{ lead.active }}</span>
            <span v-if="lead.quiet" class="bm-agent-quiet" data-testid="lead-quiet" :title="QUIET_TITLE">{{ lead.quiet }}</span>
            <router-link :to="{ name: 'agent', params: { sessionId: lead.sessionId } }" class="bm-agent-when">agent page ↗</router-link>
          </div>
          <!-- Gotcha 8: the session runs and its declaration lapsed, so report_activity is refused while await_questions answers "quiet". -->
          <div v-if="lead.lapsed" class="bm-lead-lapsed" data-testid="lead-lapsed">
            declaration lapsed: report_activity will be refused
          </div>
          <div v-for="p in lead.plans" :key="p.plan" class="bm-lead-line" data-testid="lead-plan">
            <span v-if="lead.plans.length > 1" class="bm-lead-plan-name">{{ planTitle(p.plan) }}:</span>
            <template v-if="lead.gone">
              <span class="bm-lead-gone">its session is gone</span>
              <span>· routed to a person: {{ p.toPerson }}</span>
            </template>
            <template v-else>
              <span data-testid="lead-questions">questions with the lead: {{ p.withLead }}<template v-if="p.oldest"> (oldest {{ p.oldest }})</template></span>
            </template>
            <span v-if="p.escalated > 0" data-testid="lead-escalated">· escalated to a person: {{ p.escalated }}</span>
            <span v-if="p.needs || p.stalled" data-testid="lead-needs">· plan: {{ p.needs ?? 'nothing needs you' }}<span v-if="p.stalled" class="bm-lead-stalled">, nothing running</span></span>
          </div>
          <div v-if="lead.cards.length > 0" class="bm-agent-cards">
            <AgentCard v-for="card in lead.cards" :key="`${card.plan}/${card.node}`" :card="card" @zoom="zoom" @answer="answer" @changed="refresh" />
          </div>
        </div>
      </section>

      <div
        v-for="row in activeRows"
        :key="row.session.sessionId"
        class="bm-agent"
        :data-state="row.session.state"
      >
        <div class="bm-agent-head">
          <span class="bm-agent-state" :data-state="row.session.state">{{ row.session.state }}</span>
          <router-link
            :to="{ name: 'agent', params: { sessionId: row.session.sessionId } }"
            class="bm-agent-name"
          >{{ row.session.name ?? shortId(row.session.sessionId) }}</router-link>
          <span v-if="row.session.repository ?? row.session.project" class="bm-agent-project" :title="row.session.repository ? `${row.session.repository} — from the checkout's git remote` : 'folder name — no git remote could be read'"><RepoIcon :repository="row.session.repository" :size="12" />{{ row.session.repository ?? row.session.project }}</span>
          <span v-if="row.session.branch" class="bm-agent-branch">{{ row.session.branch }}</span>
          <span
            v-if="row.session.provenance === 'declared'"
            class="bm-agent-provenance"
            data-testid="declared-badge"
            title="Nothing on this box can observe this agent — it is on the roster because it declared itself, and its liveness is that declaration's lease"
          >declared · {{ row.session.declaration?.host }}</span>
          <span v-if="row.active" class="bm-agent-active" data-testid="session-active">{{ row.active }}</span>
          <span v-if="row.quiet" class="bm-agent-quiet" data-testid="session-quiet" :title="QUIET_TITLE">{{ row.quiet }}</span>
          <!-- Decision 8: ended, and still holding a claim its lease keeps: lifted out of the folded list until the lease lapses. -->
          <span
            v-if="row.goneHolding"
            class="bm-agent-gone-holding"
            data-testid="gone-holding"
            :title="`${row.session.stopCause ?? 'gone'}: its claim holds until its lease lapses`"
          >gone, still holding</span>
          <span v-if="row.cards.length === 0" class="bm-muted" data-testid="no-plan-work">no plan work</span>
          <span class="bm-agent-when">{{ when(row.session.lastActivityAt ?? row.session.startedAt) }}</span>
        </div>
        <div class="bm-agent-cwd">{{ location(row.session) }}</div>
        <!-- The agent's own word, set apart: what it says it is doing, never a verdict. -->
        <div v-if="row.session.declaration?.activity" class="bm-agent-activity" data-testid="declared-activity">
          “{{ row.session.declaration.activity }}”
        </div>

        <div v-if="row.cards.length > 0" class="bm-agent-cards">
          <AgentCard v-for="card in row.cards" :key="`${card.plan}/${card.node}`" :card="card" @zoom="zoom" @answer="answer" @changed="refresh" />
        </div>
      </div>

      <section v-if="endedRows.length > 0" class="bm-agent-section">
        <button class="bm-ended-toggle" type="button" @click="showEnded = !showEnded">
          {{ showEnded ? '▾' : '▸' }} {{ endedRows.length }} ended session{{ endedRows.length === 1 ? '' : 's' }}
        </button>

        <div v-if="showEnded">
          <div v-for="row in endedRows" :key="row.session.sessionId" class="bm-agent is-ended" :data-state="row.session.state">
            <div class="bm-agent-head">
              <span class="bm-agent-state" :data-state="row.session.state">{{ row.session.state }}</span>
              <router-link
                :to="{ name: 'agent', params: { sessionId: row.session.sessionId } }"
                class="bm-agent-name"
              >{{ row.session.name ?? shortId(row.session.sessionId) }}</router-link>
              <span v-if="row.session.repository ?? row.session.project" class="bm-agent-project" :title="row.session.repository ? `${row.session.repository} — from the checkout's git remote` : 'folder name — no git remote could be read'"><RepoIcon :repository="row.session.repository" :size="12" />{{ row.session.repository ?? row.session.project }}</span>
              <span v-if="row.session.stopCause" class="bm-agent-stop">{{ row.session.stopCause }}</span>
              <span class="bm-agent-when">{{ when(row.session.lastActivityAt ?? row.session.startedAt) }}</span>
              <button class="bm-agent-eject" type="button" title="Hide this session from your roster" @click="dismiss(row.session.sessionId)">
                eject
              </button>
            </div>
            <div class="bm-agent-cwd">{{ location(row.session) }}</div>
          </div>
        </div>
      </section>

      <div v-if="dismissedCount > 0" class="bm-dismissed-note">
        {{ dismissedCount }} session{{ dismissedCount === 1 ? '' : 's' }} hidden on this device.
        <button class="bm-link-button" type="button" @click="restoreDismissed">restore</button>
      </div>

      <section v-if="board.unlinkedClaims.length > 0" class="bm-agent-section">
        <h3>Claims with no correlated session <span class="bm-muted">— held by agents this box cannot see</span></h3>
        <div class="bm-agent-cards">
          <AgentCard v-for="card in board.unlinkedClaims" :key="`${card.plan}/${card.node}`" :card="card" show-agent @zoom="zoom" @answer="answer" />
        </div>
      </section>

      <section v-if="board.trees.some((t) => t.contested || t.needsCleanup)" class="bm-agent-section">
        <h3>Worktrees needing a look</h3>
        <div v-for="tree in board.trees.filter((t) => t.contested || t.needsCleanup)" :key="tree.tree" class="bm-agent-claim">
          <span class="bm-claim-health" :class="tree.contested ? 'is-stalled' : 'is-orphaned'">
            {{ tree.contested ? 'contested' : 'needs cleanup' }}
          </span>
          <span class="bm-agent-note">{{ tree.tree }}</span>
          <span v-if="tree.owners.length > 0" class="bm-agent-note">{{ tree.owners.join(', ') }}</span>
        </div>
      </section>
    </template>

    <NodeDetailDialog
      v-if="zoomed"
      :slug="zoomed.plan"
      :node-id="zoomed.node"
      :open="true"
      @close="zoomed = null"
      @zoom="zoom"
    />
  </div>
</template>

<style scoped>
.bm-agent {
  padding: 10px 0;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-agent.is-ended {
  opacity: 0.72;
}

.bm-none-active {
  padding: 8px 0;
}

.bm-ended-toggle,
.bm-link-button {
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  cursor: pointer;
}

.bm-ended-toggle {
  color: var(--stoat-neutral-400);
  font-size: 13px;
}

.bm-ended-toggle:hover {
  color: var(--stoat-coat);
}

.bm-agent-eject {
  padding: 0;
  border: none;
  background: none;
  font-size: 12px;
  color: var(--stoat-neutral-600);
  cursor: pointer;
  text-decoration: underline;
  text-underline-offset: 2px;
}

.bm-agent-eject:hover {
  color: var(--bm-state-failed);
}

.bm-dismissed-note {
  margin-top: 16px;
  font-size: 12px;
  color: var(--stoat-neutral-500);
}

.bm-link-button {
  color: var(--bm-link);
  font-size: 12px;
  text-decoration: underline;
  text-underline-offset: 2px;
}

.bm-agent-head {
  display: flex;
  align-items: baseline;
  gap: 10px;
  font-size: 13px;
}

.bm-agent-state {
  font-size: 11px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
}

.bm-agent-state[data-state='running'] { color: var(--bm-state-running); }
.bm-agent-state[data-state='idle'] { color: var(--stoat-neutral-500); }
.bm-agent-state[data-state='awaiting-input'] { color: var(--bm-state-retrying); }
.bm-agent-state[data-state='stopped'] { color: var(--stoat-neutral-600); }
.bm-agent-state[data-state='unknown'] { color: var(--stoat-neutral-600); }

.bm-agent-name {
  font-weight: 600;
}

.bm-agent-provenance {
  font-size: 11px;
  padding: 0 6px;
  border: 1px dashed var(--bm-menu-text);
  border-radius: 8px;
  color: var(--bm-menu-text);
}

.bm-agent-activity {
  font-size: 12px;
  font-style: italic;
  color: var(--bm-menu-text);
  margin: 2px 0 4px;
}

.bm-agent-project,
.bm-agent-branch {
  color: var(--stoat-neutral-400);
  font-size: 12px;
}

.bm-agent-stop {
  color: var(--bm-state-failed);
  font-size: 12px;
}

.bm-agent-when {
  margin-left: auto;
  color: var(--stoat-neutral-500);
  font-size: 12px;
}

.bm-agent-cwd {
  color: var(--stoat-neutral-600);
  font-size: 11px;
  margin-top: 2px;
}

.bm-agent-claim {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-top: 6px;
  font-size: 12px;
  color: var(--bm-link);
}

.bm-agent-claim-node {
  color: var(--bm-link);
  text-decoration: none;
  font-weight: 600;
}

.bm-agent-note {
  color: var(--stoat-neutral-400);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  max-width: 420px;
}

.bm-agent-section {
  margin-top: 20px;
}

.bm-agent-section h3 {
  font-size: 14px;
  margin: 0 0 8px;
}

.bm-muted {
  color: var(--stoat-neutral-500);
  font-size: 12px;
  font-weight: 400;
}

.bm-claim-health {
  padding: 0 4px;
  border-radius: 3px;
  font-size: 10px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.02em;
}

.bm-claim-health.is-held { color: var(--bm-state-passed); background: var(--bm-state-passed-bg); }
.bm-claim-health.is-stalled { color: var(--bm-state-retrying); background: var(--bm-state-retrying-bg); }
.bm-claim-health.is-orphaned { color: var(--bm-state-failed); background: var(--bm-state-failed-bg); }
.bm-claim-health.is-unknown,
.bm-claim-health.is-unlinked { color: var(--stoat-neutral-500); background: rgba(147, 151, 171, 0.12); }

/* #246: the cards, two or three across. */
.bm-agent-cards {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
  gap: 10px;
  margin-top: 8px;
}

.bm-runner-plan {
  margin: 14px 0 4px;
  font-size: 13px;
  font-weight: 600;
}

.bm-runner-plan a {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-runner,
.bm-lead {
  padding: 10px 0;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-runner-head {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 10px;
  font-size: 13px;
}

.bm-runner-repo {
  font-weight: 600;
}

.bm-runner-state {
  font-size: 11px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--stoat-neutral-400);
}

.bm-runner-state[data-state='running'] { color: var(--bm-state-running); }
.bm-runner-state[data-state='paused'],
.bm-runner-state[data-state='limited'],
.bm-runner-state[data-state='disconnected'] { color: var(--bm-state-retrying); }
.bm-runner-state[data-state='gone'] { color: var(--bm-state-failed); }

.bm-runner-slots {
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-runner-actions {
  margin-left: auto;
  display: flex;
  align-items: baseline;
  gap: 8px;
}

.bm-runner-button {
  padding: 0 8px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 4px;
  background: none;
  font-size: 12px;
  line-height: 18px;
  color: var(--stoat-neutral-300);
  cursor: pointer;
}

.bm-runner-button:hover {
  border-color: var(--stoat-accent);
  color: var(--stoat-accent);
}

.bm-runner-plan-link {
  font-size: 12px;
  color: var(--bm-link);
  text-decoration: none;
}

.bm-runner-detail {
  margin-top: 2px;
}

.bm-runner-waiting {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: 10px;
  margin-top: 8px;
  font-size: 12px;
}

.bm-runner-waiting-line {
  color: var(--bm-state-retrying);
  text-decoration: none;
}

.bm-runner-waiting-line:hover {
  text-decoration: underline;
}

.bm-lead-glyph {
  color: var(--stoat-accent);
}

.bm-lead-plan {
  color: var(--bm-link);
  text-decoration: none;
  font-weight: 600;
}

.bm-lead-line {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 4px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-lead-gone {
  color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-agent-active {
  color: var(--stoat-neutral-500);
  font-size: 12px;
}

.bm-agent-quiet,
.bm-lead-lapsed,
.bm-lead-stalled {
  color: var(--bm-state-retrying);
  font-size: 12px;
}

.bm-lead-lapsed {
  margin-top: 4px;
}

.bm-agent-gone-holding {
  padding: 0 4px;
  border-radius: 3px;
  font-size: 10px;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.02em;
  color: var(--bm-state-failed);
  background: var(--bm-state-failed-bg);
}

.bm-lead-plan-name {
  font-weight: 600;
}
</style>
