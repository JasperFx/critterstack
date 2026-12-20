import type { CiOff } from '@/lib/ciMode'
import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { refusalReasons } from '@/lib/refusal'

/**
 * The coordination context's read side. Status arrives two ways that land in the same place:
 * a fetch of the derived-status endpoint (hydration, reconnect, the slow backstop poll) and a
 * plan_status_updated push over SignalR whenever the coordination store changes — the payload
 * is the same derived view either way, so applyStatus is a replace, never a reduction.
 */

export interface PlanSummary {
  slug: string
  title: string
  /** Server-assigned plan colour (#rrggbb) — the same hue on the board and the DAG. */
  color: string
  source: 'file' | 'store'
  sourcePath: string | null
  valid: boolean
  nodes: number
  errors: string[]
  loadedAt: string
}

/** One declared step of a test-run gate: pending | running | passed | failed | mismatch, or stale (it passed on a
 * dirty tree, and proves nothing until it runs again or a person accepts the pass). */
export interface GateStepView {
  id: string
  title: string | null
  run: string | null
  state: string
  exitCode: number | null
  at: string | null
  /** What decided the step: run (a Bobcat run under its own tag) | exec; null while pending. */
  evidence?: string | null
  runId?: string | null
  /** Why a failed gate-exec step failed, from the end of its output: description only. */
  reason?: string | null
  /** The exact command that runs this step again under its gate; null when it declares no command. */
  rerun?: string | null
  /** How long the step's deciding critterstack gate exec run took; null for a Bobcat run and while running. */
  durationMs?: number | null
  /** The server's live snapshot of the step's in-flight Bobcat run; null otherwise. */
  progress?: import('@/lib/gateProgress').LiveRunProgress | null
  /** The step's declared working directory, environment and timeout; the timeout as hh:mm:ss. */
  cwd?: string | null
  env?: Record<string, string> | null
  timeout?: string | null
  /** Its deciding exec run was killed at the declared timeout: `state` stays failed, this says which kind. */
  timedOut?: boolean
  /** The step ran a Bobcat Gate: one run per unit under `{plan}/{node}/{step}/`, and `runId` is null when there are several. */
  units?: GateUnitView[] | null
  /** What kind of red it is: build | tests | timeout | mismatch | abandoned. Description only: it never decides the step. */
  failure?: GateFailureKind | null
  /** How many tests failed, for `tests ✕ 12`. */
  failedTests?: number | null
  /** The failing tests: at most five on a pushed card, every one in the zoom's read. From the receiver's memory, never stored. */
  failing?: FailingTest[] | null
}

/** What kind of red a gate step is. */
export type GateFailureKind = 'build' | 'tests' | 'timeout' | 'mismatch' | 'abandoned'

/** One failing test: its spec identity (or a plain test's display name) and the first line of its message, when the run carried one. */
export interface FailingTest {
  name: string
  message?: string | null
  runId: string
  /** The uid `failing_spec` takes for it. */
  uid: string
}

/** A repository gate on one node's work: a pass counts on the commit it ran on. */
export interface LocalGate {
  name: string
  command: string
  role?: string | null
  primary: boolean
  standsIn: boolean
  state: 'not-run' | 'running' | 'passed' | 'failed' | 'mismatch' | 'stale'
  rerun: string
  commit?: string | null
  at?: string | null
  reason?: string | null
  sentence: string
}

/** What a plan needs from a person. */
export interface PlanNeeds {
  stalled: boolean
  headline: string
  actions: {
    kind: string
    title: string
    count: number
    /** `repository` is the item's node's, as its pill spells it; null when it names none. */
    items: {
      label: string
      node?: string | null
      command?: string | null
      link?: string | null
      holds?: number | null
      repository?: string | null
      /** On a merge: the upstream PRs still open that it should follow, in the server's words. */
      after?: string | null
      /** On a merge: every node the PR closes, when it closes more than one (one line per PR, critterstack#46). */
      nodes?: string[] | null
    }[]
  }[]
}

/** One unit of a step that ran a Bobcat Gate: its own run, verdict and, while in flight, live count. */
export interface GateUnitView {
  /** `{project}.{framework}`; null for a run under the step's own tag. */
  name: string | null
  runId: string
  suite: string
  /** running | passed | failed (an orphaned run is failed). */
  state: string
  exitCode: number | null
  at: string | null
  progress?: import('@/lib/gateProgress').LiveRunProgress | null
}

/** A pull request's CI counted by state (the GitHub sweep's memory). */
export interface CheckCounts {
  running: number
  passed: number
  failed: number
  total: number
}

/**
 * One pull request on an issue or pr node, the shape the card's PR line and the "needs a human" strip both
 * read. Settled facts come from the stored observation; `checkCounts`, `failingChecks` and `mergeState`
 * from the GitHub sweep's memory, so they are empty for a minute after a restart.
 */
export interface PullRequest {
  number: number
  url: string
  /** open | draft | merged | closed (closed without merging: abandoned). */
  state: string
  checks: string | null
  checkCounts: CheckCounts | null
  /** The checks failing on its head, by name. */
  failingChecks: string[]
  /** The same checks with how each ended (failure, cancelled, timed_out, …); absent from older servers. */
  failedChecks?: { name: string; conclusion: string }[] | null
  /** The failed checks its repository lets end cancelled or timed out (critterstack#44); with every failed check one of them, `checks` reads passed. */
  mayCancel?: { name: string; conclusion: string }[] | null
  /** The failed checks its repository lets fail with any ending (critterstack#88), still shown here; with every failed check on one of
   *  the two lists, `checks` reads passed. */
  mayFail?: { name: string; conclusion: string }[] | null
  /** GitHub's own roll-up when `mayCancel` or `mayFail` changed what `checks` says. */
  observedChecks?: string | null
  /** approved | changes_requested | review_required, or null with no review policy. */
  review: string | null
  /** mergeable | conflicting, or null while GitHub is still computing it. */
  mergeable: string | null
  /** GitHub's mergeStateStatus, lower-case: clean, behind, dirty, blocked, unstable, … */
  mergeState: string | null
  headSha: string | null
  mergedAt: string | null
  base: string | null
  conflicts?: boolean
  behind?: boolean
  /** The failing tests its failing checks name; absent from older servers. */
  failingTests?: string[] | null
  /** Its base is the default branch and that is red: which checks, and since which commit. */
  baseRed?: { branch: string; checks: string[]; tests: string[]; since: string | null; sinceHeadline: string | null; sinceAt: string; turned?: boolean } | null
  /** The commit its merge made on the base, once merged; absent from older servers. */
  mergeCommit?: string | null
  /** Red because its base is: every check failing on it fails on the default branch too. */
  redOnBase?: boolean
  /** The head that last resolved a conflict on it; absent from older servers. */
  resolvedAt?: string | null
  /** CI is off and the commit gate has not passed on its head since that resolution: merge-on-green waits. */
  resolvedUntested?: boolean
  /** The PR's own title, from the server's sweep memory (critterstack#61); null after a restart until the next sweep. */
  title?: string | null
}

/** What a person can owe on one node. */
export type NodeNeed = 'question' | 'fix-base' | 'merge' | 'merge-refused' | 'partial' | 'findings' | 'person' | 'publish' | 'bump' | 'align' | 'bind'

/** An agent asked critterstack to merge the node's PR once green (critterstack#39), and where that stands. */
export interface MergeRequest {
  /** waiting | merging | merged | refused | withdrawn */
  state: string
  by: string
  requestedAt: string
  pr?: number | null
  /** While waiting: what it waits for. */
  why?: string | null
  /** Why it was refused or withdrawn. */
  reason?: string | null
  head?: string | null
  method?: string | null
  endedAt?: string | null
}

/**
 * This node's own merge turned its repository's default branch red: the merge commit the sweep saw it turn on, the PR,
 * what fails there and since when. `fixNode` is the plan node (`plan/node`) whose brief carries the red's marker, once one exists.
 */
export interface BrokeBase {
  repo: string
  branch: string
  commit: string
  pr: number
  url: string
  checks: string[]
  tests: string[]
  since: string
  fixNode?: string | null
}

/**
 * Where a node's open PR stands in its plan's merge order, on a node a person owes a merge: `rank` 0 merges first, `after` the upstream PRs still
 * open, and `words` the server's sentence (`after #790 (weasel-tfm): this depends on it`), null when nothing upstream is open. The server decides; views render.
 */
export interface MergeOrder {
  rank: number
  after: { node: string; pr: number; url: string; repository?: string | null }[]
  words?: string | null
}

/**
 * This node is a proposed fix for a red default branch: which red, who proposed it, whether anyone else touched it
 * since, and whether the red is over.
 */
export interface BaseFix {
  repo: string
  branch: string
  commit: string
  brokenBy: string
  proposedBy: string
  proposedAt: string
  touched: boolean
  touchedBy?: string | null
  resolved: boolean
}

/** The five classes a card is in; a done card that needs nothing has none. */
export type Stance = 'you' | 'broken' | 'held' | 'moving' | 'waiting'

/** What a waiting card is ultimately waiting on. `id` is spelled as the card's plan would reference it. */
export interface NodeBlocker {
  id: string
  plan: string
  stance: Stance
  why: string
  holds: number
}

export interface NodeStatus {
  id: string
  kind: string
  title: string
  status: string
  ready: boolean
  ref: string | null
  detail: string | null
  observedTitle: string | null
  assignees: string[] | null
  openPrs: number[] | null
  observedAt: string | null
  /** When the node last moved: the newer of its observation and its latest claim's activity. Absent from older servers. */
  activityAt?: string | null
  dependsOn: string[]
  /** Set on test-run-gate nodes — the drill-in target on the runs side. */
  runId: string | null
  /**
   * GitHub's folded CI verdict (statusCheckRollup): success | failure | error | pending |
   * expected. A pr node's own head commit; an issue node's WORST open closing PR. Null when
   * nothing has checks — a repo without CI is not "pending".
   */
  checks: string | null
  /**
   * The same PR's checks counted — running, passed, failed of the total — from the GitHub sweep's
   * memory, never stored. For an issue node, the open closing PR `checks` came from. Null until a
   * sweep has counted them (and absent from older servers).
   */
  checkCounts?: CheckCounts | null
  /** Every PR on an issue or pr node, one each; null on other kinds and absent from older servers. */
  prs?: PullRequest[] | null
  /** The repository's own gates on this work. */
  localGates?: LocalGate[] | null
  /** Set on an issue or pr node whose repository has CI off on purpose: nothing waits for checks. */
  ciOff?: CiOff | null
  /** Agent holding a live monitor claim (leased assertion — expires if the agent dies). */
  claimedBy: string | null
  /** The claim's latest report_node note — the agent's own word. */
  note: string | null
  /**
   * Whether the agent holding the claim is actually there, from the session poller:
   * held | stalled | orphaned | unknown | unlinked. Null when nothing is claiming the node.
   * It never changes `status` or `ready` — the lease releases a claim, not this.
   */
  claimHealth: string | null
  /** Why the claim is not healthy, in words — the badge's tooltip. */
  claimHealthReason: string | null
  /** The Claude Code session behind the claim, when one was correlated. */
  claimSession: string | null
  /** Uses `heavy`: one heavy node at a time on the machine. Marked on the card. */
  heavy?: boolean
  /** Keeps the machine to itself while it runs. Marked on the card. */
  exclusive?: boolean
  /** `cloud` when the claim's holder is a cloud agent: no probe here sees it, so its lease is its health. */
  claimWhere?: string | null
  /** Where a person watches the claim's holder: a cloud session's page. */
  claimLink?: string | null
  /** A person allowed this test-run gate to be decided by an agent's asserted result. */
  assertionsAllowed?: { by: string; at: string } | null
  /** A review node's findings and the decisions on them. */
  review?: import('@/lib/reviews').ReviewRecord | null
  /** The dependencies that are not done, as the plan spells them: what a merge-on-green PR waits on. */
  unmet?: string[] | null
  /** Why a ready node nobody is on is not free to be claimed, or that nothing holds it. Null for a node that is not ready or is
   * claimed. */
  launch?: import('@/lib/launchHold').NodeLaunch | null
  /** What the node's worker reported leaving out. */
  partial?: { leftOut: string[]; done?: number | null; total?: number | null; by: string; at: string; label: string } | null
  /** A person does this node: no agent is offered it, and it is an action for them when ready. */
  forPerson?: boolean
  /** A publish on a folder feed: the next -local.N to pack, the feed folder and the repository's way of packing. */
  pack?: { feed: string; folder: string; release: string | null; next: string | null; why: string | null; repository: string | null; recipe: string | null } | null
  /** A real publish a local pack rehearses: the rehearsal's id. */
  rehearsedBy?: string | null
  /** A version diamond on a consume node's pin: what an upstream release in the plan needs above this pin. A warning, never a status. */
  versionSkew?: string[] | null
  /** Its own merge turned its repository's default branch red; the card leads with it in amber. */
  brokeBase?: BrokeBase | null
  /** It is a proposed fix for a red default branch; absent from older servers. */
  baseFix?: BaseFix | null
  /** Which of five classes the card is in, and why in a few words. */
  stance?: Stance | null
  stanceWhy?: string | null
  /** A waiting card's root blockers, most urgent first, at most five; `blockedByTotal` says how many there were. */
  blockedBy?: NodeBlocker[] | null
  blockedByTotal?: number | null
  /** On a card that needs a person, is broken or held: how many not-done nodes wait on it. */
  holds?: number | null
  /** A consume node's pin, and where a rehearsed pin stands in the replay. */
  pin?: { package: string; manifest: string | null; branch: string | null; pinned: string | null; rehearsal: string | null; replay: 'local' | 'due' | 'replayed' | null; real: string | null; checkout: string | null; bumpedBy?: string | null } | null
  /** Who marked this node of theirs done, and when. */
  markedDone?: { by: string; at: string } | null
  /** Who accepted the node's partial work, while it stands: a person can send it back. */
  partialAccepted?: { by: string; at: string } | null
  /** A done issue whose closing PR is still open: done on its card, not for what depends on it until the PR merges or is closed. */
  landing?: { pr: number } | null
  /** Why a passed gate reads stale: `dirty`. A person may accept it as it stands. */
  stalePass?: string | null
  /** Who accepted the gate's stale pass as it stands, while that pass is still its newest. */
  stalePassAccepted?: { by: string; at: string; relayedBy?: string | null } | null
  /** On a node a person owes a merge: its place in the plan's merge order and what open PR upstream it should follow. */
  mergeOrder?: MergeOrder | null
  /** What the holder asked and is parked on. */
  question?: import('@/lib/planQuestions').ClaimQuestion | null
  /** Where the question waits: `lead` (the plan's live lead agent) or `person`. A person can answer either. */
  questionRoute?: 'lead' | 'person' | null
  /** A slice node's Event Modeling slice name: what the Event Model tools' warnings join on. */
  slice?: string | null
  /** What a supervisor asserted about this node's issue, PRs or package and the monitor has not confirmed: pending (it counts)
   * or contradicted by a sweep (it no longer does), for a day (critterstack#8). */
  asserted?: import('@/lib/asserted').AssertedObservation[] | null
  /** The latest note a person left on this node: their word, moving nothing. */
  personNote?: { nodeId: string | null; text: string; links: string[]; by: string; at: string } | null
  /** What decided a test-run gate: run (Bobcat) | exec (critterstack gate exec) | asserted. Null otherwise. */
  evidence?: string | null
  /** A test-run gate's declared steps and where each stands; null when it declares none. */
  steps?: GateStepView[] | null
  /** A gate with no steps whose suite was a Bobcat Gate: one run per unit under `{plan}/{node}/`. */
  units?: GateUnitView[] | null
  /** The one clean commit a done gate's critterstack gate exec evidence passed on; null otherwise. */
  provenAt?: string | null
  /** What a done gate proved: its commit, a dirty tree, and how far its release branch has moved past it. */
  proof?: import('@/lib/gateProof').GateProof | null
  /** The server's live snapshot of the gate's running Bobcat run; null unless one is in flight. */
  progress?: import('@/lib/gateProgress').LiveRunProgress | null
  /** A failed gate with no steps: what kind of red it is, how many tests failed and which; a gate with steps says it per step. */
  failure?: GateFailureKind | null
  failedTests?: number | null
  failing?: FailingTest[] | null
  /** An issue or pr node's merge policy: manual-review | merge-on-green. */
  merge?: string | null
  /** An agent's request that critterstack merge the node's PR once green (critterstack#39). */
  mergeRequest?: MergeRequest | null
  /** The plan that OWNS the node — differs from the page's plan on a borrowed node. */
  plan: string
  /** The owning plan's colour. */
  color: string
  /** The repository the node belongs to, spelled as its pill is. Null is the plan-level pill. The server's rule:
   * never work it out from `ref`. Absent from older servers. */
  repository?: string | null
  /** What a person owes on this node: the plan's `needs` with nothing cut off, so filter on this. `merge` is an
   * open PR under manual-review, never the policy. Absent from older servers. */
  needs?: NodeNeed[]
  /** Leverage: how many nodes across every plan transitively wait on this one. */
  unblocks: number
  /** The distinct other plans among those dependents. */
  unblocksPlans: string[]
}

export interface PlanStatus {
  slug: string
  title: string
  color: string
  nodes: NodeStatus[]
  ready: string[]
  /** Nodes owned by other plans that this plan's nodes depend on — drawn as ghost cards. */
  borrowed: NodeStatus[]
  /** What the plan needs from a person, grouped by action; null when it needs nothing. */
  needs?: PlanNeeds | null
  /** Every repository the plan's cards name, upstream first: the order of the bands. */
  repositoryOrder?: string[]
  /** When the plan last moved — an edit, a claim event, an observed change. */
  lastActivityAt?: string | null
  /** An agent is working it right now: some node's claim is held by a running session. */
  live?: boolean
  /** Per repository: nodes done out of total. A null repository is the plan-level pill. */
  repositories?: RepositoryPill[]
  /** The agent session leading the plan's run, and whether critterstack sees it alive. */
  lead?: import('@/lib/planQuestions').PlanLead | null
  /** Why critterstack cannot read GitHub right now: no token, a spent rate limit and its reset, or a failing sweep. */
  gitHubProblem?: string | null
}

export interface RepositoryPill {
  repository: string | null
  done: number
  total: number
  live: boolean
}

/**
 * A Bobcat run starting, progressing or finishing for a plan node (critterstack#16), as the server pushes it
 * (`node_run_activity`, NodeRunActivity.cs). Ephemeral: the start and finish are on the plan's Activity anyway.
 */
export interface NodeRunActivity {
  plan: string
  node: string
  /** run-started | run-progressed | run-finished */
  kind: string
  run: import('@/lib/nodeDetail').NodeRunDetail
  at: string
}

export const usePlansStore = defineStore('plans', () => {
  const summaries = ref<PlanSummary[]>([])
  const statuses = ref<Record<string, PlanStatus>>({})
  /** Slugs whose status endpoint answered 409 — registered, but the document has errors. */
  const invalid = ref<Record<string, string[]>>({})
  /** The plan list has been read once: until then nobody knows how many statuses make the whole. */
  const listed = ref(false)

  /**
   * Every valid plan's status is in (critterstack#62): a count over them is the whole count. ⚑ showed 5 while the page loaded, then
   * 9, a number that was never the count; it shows none until this is true.
   */
  const complete = computed(() =>
    listed.value && summaries.value.filter((p) => p.valid).every((p) => !!statuses.value[p.slug] || !!invalid.value[p.slug]))

  const allPlans = computed(() => summaries.value)

  function summaryOf(slug: string): PlanSummary | null {
    return summaries.value.find((p) => p.slug === slug) ?? null
  }

  function statusOf(slug: string): PlanStatus | null {
    return statuses.value[slug] ?? null
  }

  async function fetchPlans(fetchImpl: typeof fetch = fetch): Promise<void> {
    try {
      const response = await fetchImpl('/api/plans')
      if (!response.ok) return
      summaries.value = (await response.json()) as PlanSummary[]
      listed.value = true
    } catch {
      // Best-effort: a dead backend keeps the last list rather than blanking the view.
    }
  }

  async function fetchStatus(slug: string, fetchImpl: typeof fetch = fetch): Promise<void> {
    try {
      const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}/status`)

      if (response.status === 409) {
        const reasons = await refusalReasons(response)
        invalid.value = { ...invalid.value, [slug]: reasons.length ? reasons : ['invalid plan document'] }
        return
      }

      if (!response.ok) return

      applyStatus(slug, (await response.json()) as PlanStatus)
    } catch {
      // Same stance as fetchPlans: stale status beats a blank DAG.
    }
  }

  /** Forget a plan — after an archive, so the board stops deriving from its last status. */
  function dropPlan(slug: string): void {
    summaries.value = summaries.value.filter((p) => p.slug !== slug)
    const next = { ...statuses.value }
    delete next[slug]
    statuses.value = next
  }

  /** Fold a derived status — from a fetch or a plan_status_updated push. */
  function applyStatus(slug: string, status: PlanStatus): void {
    statuses.value = { ...statuses.value, [slug]: status }
    if (slug in invalid.value) {
      const next = { ...invalid.value }
      delete next[slug]
      invalid.value = next
    }
  }

  /** The latest run activity on any node: the node view and the plan's Activity fetch again when a run starts or finishes. */
  const runActivity = ref<NodeRunActivity | null>(null)
  function noteRunActivity(activity: NodeRunActivity): void {
    runActivity.value = activity
  }

  return { summaries, statuses, invalid, listed, complete, allPlans, summaryOf, statusOf, fetchPlans, fetchStatus, applyStatus, dropPlan, runActivity, noteRunActivity }
})
