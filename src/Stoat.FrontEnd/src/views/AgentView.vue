<script setup lang="ts">
import AgentCard from '@/components/AgentCard.vue'
import NodeDetailDialog from '@/components/NodeDetailDialog.vue'
import { cardsOf, missingPlans } from '@/lib/agentBoard'
import type { ClaimRunView, ClaimStepView } from '@/lib/claimSteps'
import { fetchPlanRunners, type PlanRunner } from '@/lib/planRunners'
import { useChatStore } from '@/stores/chat-store'
import { usePlansStore } from '@/stores/plans-store'
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'

/**
 * One agent session, addressed by its Claude Code session id — the deep-link target issue #11
 * was filed for, and the reason `GET /api/agents/{sessionId}` exists.
 *
 * ⚠️ This is the route an EXTERNAL launcher navigates to, not just an internal link, which is
 * what shapes the whole component. Perch (ArcticGizmo/perch) opens it in the default browser
 * from a session row, so it arrives as a hard navigation with no store warmed and no roster
 * already fetched — and it arrives with whatever session id that other tool believes in. The
 * three states below are therefore all real, and "not found" is the one an internal link could
 * never reach: a session this box has never observed, or one whose files have aged out.
 *
 * Both tools key on the same id because it is Claude Code's own (`$CLAUDE_CODE_SESSION_ID`) —
 * the same key `claim_node` records on a claim. Nothing is correlated or guessed here.
 */

interface ClaimView {
  plan: string
  node: string
  agent: string
  claimedAt: string
  expiresAt: string
  note: string | null
  health: string
  reason: string | null
  sessionId: string | null
  link: string | null
  /** stoat#55: the holder's declared steps, and the latest run tagged for the node. */
  steps?: ClaimStepView[] | null
  run?: ClaimRunView | null
}

interface SubAgentView {
  id: string
  description: string | null
  startedAt: string | null
}

interface SessionView {
  sessionId: string
  name: string | null
  cwd: string
  tree: string | null
  project: string | null
  branch: string | null
  pid: number
  version: string | null
  entrypoint: string | null
  state: string
  stopCause: string | null
  startedAt: string | null
  lastActivityAt: string | null
  /**
   * When the session last did anything (stoat#272): the session sweep's latest tool call, kept in memory, and never older
   * than lastActivityAt (the last state transition). After a server restart it is lastActivityAt until the first sweep.
   */
  activeAt?: string | null
  observedAt: string
  subAgents: SubAgentView[]
  claims: ClaimView[]
  /** Where the LIVENESS came from: 'observed' (the box's session files) or 'declared' (stoat#53). */
  provenance: string
  /** The canonical owner/name from the checkout's git remote (stoat#64); null when unreadable. */
  repository?: string | null
  declaration: DeclarationView | null
}

/**
 * What an agent declared about itself (stoat#53) — ASSERTED, and rendered as such. On a session
 * the box also observes, this is intent and activity only: the state is still the probe's.
 */
interface DeclarationView {
  agent: string
  host: string
  repository: string | null
  intent: string | null
  activity: string | null
  declaredAt: string
  lastReportedAt: string
  expiresAt: string
  live: boolean
}

interface TreeView {
  tree: string
  project: string | null
  owners: string[]
  released: string[]
  contested: boolean
  needsCleanup: boolean
}

const props = defineProps<{ sessionId: string }>()

type Status = 'loading' | 'found' | 'missing' | 'unreachable'

const status = ref<Status>('loading')
const session = ref<SessionView | null>(null)
const trees = ref<TreeView[]>([])

/**
 * The tree this session is working, with everyone else in it. Tree ownership is a property of
 * the roster rather than of one session — "who else is in here" cannot be answered by a session
 * alone — so it comes from the roster call and is matched on the session's own tree path.
 */
const tree = computed(() =>
  session.value?.tree ? (trees.value.find((x) => x.tree === session.value!.tree) ?? null) : null,
)

/** Everyone in the tree who is not this session: the contested case, named. */
const neighbours = computed(() =>
  (tree.value?.owners ?? []).filter((x) => x !== props.sessionId),
)

async function fetchSession(): Promise<void> {
  try {
    const response = await fetch(`/api/agents/${encodeURIComponent(props.sessionId)}`)

    // 404 is an ANSWER, not a failure: the endpoint returns it for a session nothing has
    // observed. A launcher pointing at a session this box cannot see needs to be told that
    // plainly rather than shown an empty page it will read as a broken link.
    if (response.status === 404) {
      session.value = null
      status.value = 'missing'
      return
    }

    if (!response.ok) {
      // Keep whatever is on screen; a blip should not blank a view someone is reading.
      if (status.value === 'loading') status.value = 'unreachable'
      return
    }

    session.value = (await response.json()) as SessionView
    status.value = 'found'
  } catch {
    if (status.value === 'loading') status.value = 'unreachable'
  }
}

async function fetchTrees(): Promise<void> {
  try {
    const response = await fetch('/api/agents')
    if (response.ok) trees.value = ((await response.json()) as { trees: TreeView[] }).trees ?? []
  } catch {
    // Tree ownership is context, not the subject. Losing it must not cost the page.
  }
}

interface AgentRun {
  run: { runId: string; suite: string; branch: string | null; verdict: string; failed: number | null; startedAt: string | null; finishedAt: string | null }
  link: 'session' | 'claim' | 'inferred'
}

/** This agent's test runs (stoat#76), each saying how it was tied to the agent. */
const runs = ref<AgentRun[]>([])

const LINK_WORDS: Record<string, string> = {
  session: 'started by this session',
  claim: 'for a node it holds',
  inferred: 'inferred from its checkout',
}

async function fetchRuns(): Promise<void> {
  try {
    const response = await fetch(`/api/agents/${encodeURIComponent(props.sessionId)}/runs`)
    const body: unknown = response.ok ? await response.json() : null
    if (Array.isArray(body)) runs.value = body as AgentRun[]
  } catch {
    // Context, like the tree: losing it must not cost the page.
  }
}

interface JournalLine {
  kind: string
  at: string
  title: string
  detail: string | null
  link: string | null
  /** hook (Claude Code reported it) | claim | memory (the agent recorded it) | run */
  source: string
}

/**
 * What this session did (stoat#4), oldest first: the hook-captured journal joined with its claims,
 * the decisions it recorded and its runs. Each line says where it came from, so the agent's own
 * words read apart from what was observed.
 */
const journal = ref<JournalLine[]>([])

const SOURCE_WORDS: Record<string, string> = {
  hook: 'reported by Claude Code',
  claim: 'its claim',
  memory: 'it recorded this',
  run: 'test run',
}

async function fetchJournal(): Promise<void> {
  try {
    const response = await fetch(`/api/agents/${encodeURIComponent(props.sessionId)}/journal`)
    const body = response.ok ? ((await response.json()) as { lines?: JournalLine[] }) : null
    journal.value = body?.lines ?? []
  } catch {
    // Context, like the runs: losing it must not cost the page.
  }
}

/**
 * Its claims as the plan board's cards (stoat#275): the plans store's own node statuses, with the worker strip of the runner
 * that holds each one, when one does. The store is asked for any plan a claim names that it does not hold yet.
 */
const plans = usePlansStore()
const chat = useChatStore()
const runners = ref<PlanRunner[]>([])
const now = ref(Date.now())

const cards = computed(() => (session.value ? cardsOf(session.value, runners.value, plans.statuses, now.value) : []))

async function fetchRunners(): Promise<void> {
  try {
    const answer = await fetchPlanRunners()
    if (Array.isArray(answer)) runners.value = answer
  } catch {
    // Context: without it a card has no worker strip, and still reads.
  }
}

function fetchMissingStatuses(): void {
  const roster = session.value ? { sessions: [session.value], trees: [], unlinkedClaims: [] } : null
  for (const slug of missingPlans(roster, [], plans.statuses)) {
    if (!(slug in plans.invalid)) void plans.fetchStatus(slug)
  }
}

/** The node zoomed in place (decision 6). */
const zoomed = ref<{ plan: string; node: string } | null>(null)

function isExternal(link: string): boolean {
  return /^https?:\/\//.test(link)
}

function refresh(): void {
  void Promise.all([fetchSession(), fetchRunners()]).then(() => {
    now.value = Date.now()
    fetchMissingStatuses()
  })
  void fetchTrees()
  void fetchRuns()
  void fetchJournal()
}

// The same 10s cadence AgentsView uses, against a 5s poller sweep. Only while mounted.
let timer: ReturnType<typeof setInterval> | null = null

onMounted(() => {
  refresh()
  timer = setInterval(refresh, 10_000)
})

onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
})

// A launcher can navigate from one session straight to another without unmounting the view,
// so the id is watched rather than only read at mount.
watch(
  () => props.sessionId,
  () => {
    status.value = 'loading'
    session.value = null
    runs.value = []
    journal.value = []
    refresh()
  },
)

function when(at: string | null): string {
  if (!at) return ''
  return new Date(at).toLocaleString(undefined, {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  })
}
</script>

<template>
  <div class="bm-agent-detail">
    <div class="bm-agent-detail-back">
      <router-link :to="{ name: 'agents' }">← All agents</router-link>
    </div>

    <el-empty v-if="status === 'loading'" description="Loading…" />

    <!-- The deep-link failure worth wording carefully: the id is legitimate, this box just has
         no record of it. Says which id, so the person holding the link can see what was asked. -->
    <div v-else-if="status === 'missing'">
      <el-empty description="No session with this id has been observed on this box" />
      <div class="bm-agent-detail-id">{{ sessionId }}</div>
      <p class="bm-muted">
        Either the agent ran on another machine, or its session files have aged out of
        <code>~/.claude</code>. Stoat observes sessions rather than owning them, so it cannot
        answer for one it has never seen.
      </p>
    </div>

    <el-empty v-else-if="status === 'unreachable'" description="Could not reach Stoat" />

    <template v-else-if="session">
      <h2>
        <span class="bm-agent-state" :data-state="session.state">{{ session.state }}</span>
        {{ session.name ?? session.sessionId }}
      </h2>

      <div class="bm-agent-detail-meta">
        <span v-if="session.repository ?? session.project" data-testid="session-repository">{{ session.repository ?? session.project }}</span>
        <span v-if="session.branch">{{ session.branch }}</span>
        <span v-if="session.stopCause" class="bm-agent-stop">{{ session.stopCause }}</span>
        <span v-if="session.provenance === 'declared'" data-testid="declared-on">declared · on {{ session.declaration?.host }}</span>
        <span v-else>pid {{ session.pid }}</span>
        <span v-if="session.version">v{{ session.version }}</span>
        <span v-if="session.entrypoint">{{ session.entrypoint }}</span>
      </div>

      <div class="bm-agent-cwd">{{ session.cwd }}</div>
      <div class="bm-agent-detail-id">{{ session.sessionId }}</div>

      <div class="bm-agent-detail-times">
        <span v-if="session.startedAt">started {{ when(session.startedAt) }}</span>
        <!-- Informational only, and deliberately so: change detection ignores LastActivityAt, so
             this is as old as the last state TRANSITION rather than the last tool call. -->
        <span v-if="session.lastActivityAt">last transition {{ when(session.lastActivityAt) }}</span>
      </div>

      <!-- stoat#53: the agent's own account of itself, labelled as exactly that. -->
      <section v-if="session.declaration" class="bm-agent-section" data-testid="declaration">
        <h3>
          What the agent says
          <span class="bm-muted">— declared{{ session.declaration.live ? `, until ${when(session.declaration.expiresAt)}` : ', no longer renewed' }}</span>
        </h3>
        <div v-if="session.declaration.intent"><span class="bm-muted">intent</span> {{ session.declaration.intent }}</div>
        <div v-if="session.declaration.activity"><span class="bm-muted">doing</span> {{ session.declaration.activity }}</div>
        <div v-if="session.declaration.repository" class="bm-muted">{{ session.declaration.repository }}</div>
        <div v-if="session.provenance === 'observed'" class="bm-muted bm-claim-reason">
          This session is also observed on this box, so its state above is the box's, not the declaration's.
        </div>
      </section>

      <section class="bm-agent-section">
        <h3>Claims</h3>
        <div v-if="session.claims.length === 0" class="bm-muted">
          This session holds no plan node.
        </div>
        <div v-if="cards.length > 0" class="bm-agent-cards" data-testid="claim-cards">
          <AgentCard
            v-for="card in cards"
            :key="`${card.plan}/${card.node}`"
            :card="card"
            :session-link="false"
            @zoom="(plan: string, node: string) => (zoomed = { plan, node })"
            @answer="(plan: string, node: string) => chat.open(plan, node)"
            @changed="refresh"
          />
        </div>
        <div v-for="claim in session.claims.filter((c) => c.reason)" :key="`reason/${claim.plan}/${claim.node}`" class="bm-muted bm-claim-reason">
          {{ claim.plan }}/{{ claim.node }}: {{ claim.reason }}
        </div>
      </section>

      <section v-if="session.subAgents.length > 0" class="bm-agent-section">
        <h3>Sub-agents in flight</h3>
        <div v-for="sub in session.subAgents" :key="sub.id" class="bm-agent-subagent">
          {{ sub.description ?? sub.id }}
          <span v-if="sub.startedAt" class="bm-agent-when">{{ when(sub.startedAt) }}</span>
        </div>
      </section>

      <section v-if="runs.length > 0" class="bm-agent-section" data-testid="runs">
        <h3>Test runs</h3>
        <!-- Strongest link first, and every one says which it is: a run stamped by this session is
             its own; one tagged for a node it holds speaks for its work; one from its checkout is
             only inferred — two agents sharing a checkout both see it. -->
        <router-link
          v-for="entry in runs"
          :key="entry.run.runId"
          :to="{ name: 'run', params: { runId: entry.run.runId } }"
          class="bm-agent-run"
          :data-verdict="entry.run.verdict"
        >
          <span class="bm-agent-run-verdict">{{ entry.run.verdict }}</span>
          <span class="bm-agent-run-suite">{{ entry.run.suite }}</span>
          <span v-if="entry.run.failed" class="bm-agent-run-failed">{{ entry.run.failed }} failed</span>
          <span class="bm-agent-when">{{ when(entry.run.finishedAt ?? entry.run.startedAt) }}</span>
          <span class="bm-agent-run-link" :data-link="entry.link">{{ LINK_WORDS[entry.link] }}</span>
        </router-link>
      </section>

      <section v-if="journal.length > 0" class="bm-agent-section" data-testid="journal">
        <h3>Journal</h3>
        <div v-for="(line, i) in journal" :key="i" class="bm-journal-line" :data-kind="line.kind" :data-source="line.source">
          <span class="bm-agent-when">{{ when(line.at) }}</span>
          <span class="bm-journal-kind">{{ line.kind }}</span>
          <a v-if="line.link && isExternal(line.link)" :href="line.link" target="_blank" rel="noopener" class="bm-journal-title">{{ line.title }} ↗</a>
          <router-link v-else-if="line.link" :to="line.link" class="bm-journal-title">{{ line.title }}</router-link>
          <span v-else class="bm-journal-title">{{ line.title }}</span>
          <span v-if="line.detail" class="bm-journal-detail" :title="line.detail">{{ line.detail }}</span>
          <span class="bm-journal-source">{{ SOURCE_WORDS[line.source] ?? line.source }}</span>
        </div>
      </section>

      <section v-if="tree" class="bm-agent-section">
        <h3>Working tree</h3>
        <div class="bm-agent-cwd">{{ tree.tree }}</div>
        <!-- Contested is the finding resource locking never had: two live sessions in one tree
             overwrite each other silently. A worktree is its own root, so two agents in two
             worktrees of one repo are correctly NOT contested. -->
        <div v-if="tree.contested" class="bm-tree-contested">
          ⚠️ Contested — {{ neighbours.length }} other live session{{ neighbours.length === 1 ? '' : 's' }} in this tree:
          <router-link
            v-for="other in neighbours"
            :key="other"
            :to="{ name: 'agent', params: { sessionId: other } }"
            class="bm-agent-claim-node"
          >
            {{ other }}
          </router-link>
        </div>
        <div v-else class="bm-muted">Held by this session alone.</div>
        <div v-if="tree.needsCleanup" class="bm-muted">
          A <code>.claude/worktrees</code> tree whose sessions are all gone, still on disk.
        </div>
      </section>
    </template>

    <NodeDetailDialog
      v-if="zoomed"
      :slug="zoomed.plan"
      :node-id="zoomed.node"
      :open="true"
      @close="zoomed = null"
      @zoom="(plan: string, node: string) => (zoomed = { plan, node })"
    />
  </div>
</template>

<style scoped>
/* #246: the claims as cards, two or three across, as on the Agents page. */
.bm-agent-cards {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(280px, 1fr));
  gap: 10px;
  margin-top: 8px;
}

.bm-journal-line {
  display: grid;
  grid-template-columns: 90px 96px minmax(160px, 2fr) minmax(120px, 2fr) 150px;
  gap: 10px;
  align-items: baseline;
  padding: 3px 0;
  font-size: 13px;
}

.bm-journal-kind,
.bm-journal-source {
  font-size: 11px;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--stoat-neutral-500);
}

.bm-journal-title {
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

a.bm-journal-title {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-journal-detail {
  font-size: 12px;
  color: var(--stoat-neutral-400);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}

/* The agent's own words, set apart from what was observed. */
.bm-journal-line[data-source='memory'] .bm-journal-title {
  font-style: italic;
}

/*
 * Scoped styles are per-view in this SPA, so the classes AgentsView defines are redeclared here
 * rather than shared. Kept deliberately identical for the ones that appear in both — a session's
 * state, claim and health read the same on the roster and on its own page, because a deep link
 * should land somewhere that looks like the place it came from.
 */
.bm-agent-detail-back {
  margin-bottom: 12px;
  font-size: 12px;
}

.bm-agent-detail-back a {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-agent-detail h2 {
  display: flex;
  align-items: baseline;
  gap: 10px;
  margin: 0 0 6px;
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

/* The run-together meta line is what this exists to prevent: several optional spans, any of
   which may be absent, need separators that disappear with them. Flex gap does that; a
   punctuation separator in the markup would leave orphans when its neighbour is null. */
.bm-agent-detail-meta,
.bm-agent-detail-times {
  display: flex;
  flex-wrap: wrap;
  gap: 12px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-agent-detail-times {
  margin-top: 6px;
  color: var(--stoat-neutral-500);
}

.bm-agent-stop {
  color: var(--bm-state-failed);
}

.bm-agent-cwd {
  color: var(--stoat-neutral-600);
  font-size: 11px;
  margin-top: 4px;
}

.bm-agent-detail-id {
  margin-top: 2px;
  font-family: var(--bm-font-mono, ui-monospace, SFMono-Regular, Menlo, monospace);
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-agent-section {
  margin-top: 24px;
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

.bm-agent-claim {
  display: flex;
  flex-wrap: wrap;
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

.bm-claim-reason,
.bm-agent-note {
  flex-basis: 100%;
  color: var(--stoat-neutral-400);
}

.bm-agent-when {
  margin-left: auto;
  color: var(--stoat-neutral-500);
  font-size: 12px;
}

.bm-agent-subagent {
  display: flex;
  align-items: baseline;
  gap: 8px;
  margin-top: 4px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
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

.bm-tree-contested {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-top: 6px;
  font-size: 12px;
  color: var(--bm-state-retrying);
}
.bm-agent-run {
  display: flex;
  align-items: baseline;
  gap: 10px;
  padding: 3px 0;
  color: inherit;
  text-decoration: none;
  font-size: 13px;
}

.bm-agent-run:hover .bm-agent-run-suite {
  color: var(--bm-link);
}

.bm-agent-run-verdict {
  width: 64px;
  flex: none;
  color: var(--stoat-neutral-400);
}

.bm-agent-run[data-verdict='passed'] .bm-agent-run-verdict {
  color: var(--bm-state-passed);
}

.bm-agent-run[data-verdict='failed'] .bm-agent-run-verdict,
.bm-agent-run[data-verdict='orphaned'] .bm-agent-run-verdict,
.bm-agent-run-failed {
  color: var(--bm-state-failed);
}

.bm-agent-run[data-verdict='running'] .bm-agent-run-verdict {
  color: var(--bm-state-running);
}

.bm-agent-run-link {
  margin-left: auto;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-agent-run-link[data-link='inferred'] {
  font-style: italic;
}
</style>
