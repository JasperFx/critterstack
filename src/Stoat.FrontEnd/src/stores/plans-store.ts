import type { CiOff } from '@/lib/planRunners'
import { defineStore } from 'pinia'
import { computed, ref } from 'vue'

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

/** One declared step of a test-run gate (stoat#99): pending | running | passed | failed | mismatch, or stale (stoat#256: it passed, on a
 * dirty tree or behind its release branch, and proves nothing until it runs again or a person accepts the pass). */
export interface GateStepView {
  id: string
  title: string | null
  run: string | null
  state: string
  exitCode: number | null
  at: string | null
  /** What decided the step (stoat#99): run (a Bobcat run under its own tag) | exec; null while pending. */
  evidence?: string | null
  runId?: string | null
  /** Why a failed gate-exec step failed, from the end of its output (stoat#121): description only. */
  reason?: string | null
  /** The exact command that runs this step again under its gate (stoat#157); null when it declares no command. */
  rerun?: string | null
  /** How long the step's deciding stoat gate exec run took (stoat#157); null for a Bobcat run and while running. */
  durationMs?: number | null
  /** The server's live snapshot of the step's in-flight Bobcat run (stoat#157); null otherwise. */
  progress?: import('@/lib/gateProgress').LiveRunProgress | null
  /** The step's declared working directory, environment and timeout (stoat#154); the timeout as hh:mm:ss. */
  cwd?: string | null
  env?: Record<string, string> | null
  timeout?: string | null
  /** Its deciding exec run was killed at the declared timeout (stoat#154): `state` stays failed, this says which kind. */
  timedOut?: boolean
  /** The step ran a Bobcat Gate (stoat#167): one run per unit under `{plan}/{node}/{step}/`, and `runId` is null when there are several. */
  units?: GateUnitView[] | null
  /** What kind of red it is (stoat#269): build | tests | timeout | mismatch | abandoned. Description only: it never decides the step. */
  failure?: GateFailureKind | null
  /** How many tests failed, for `tests ✕ 12` (stoat#269). */
  failedTests?: number | null
  /** The failing tests (stoat#269): at most five on a pushed card, every one in the zoom's read. From the receiver's memory, never stored. */
  failing?: FailingTest[] | null
}

/** What kind of red a gate step is (stoat#269). */
export type GateFailureKind = 'build' | 'tests' | 'timeout' | 'mismatch' | 'abandoned'

/** One failing test (stoat#269): its spec identity (or a plain test's display name) and the first line of its message, when the run carried one. */
export interface FailingTest {
  name: string
  message?: string | null
  runId: string
  /** The uid `failing_spec` takes for it. */
  uid: string
}

/** A repository gate on one node's work (stoat#189): a pass counts on the commit it ran on. */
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

/** How many sessions may work in a repository or on the machine (stoat#197). Zero is a hold. */
export interface SessionLimit {
  scope: string
  limit: number
  inUse: number
  reason?: string | null
  by: string
  at: string
  previous?: number | null
  full: boolean
  sentence: string
}

/** What a plan needs from a person (stoat#196). */
export interface PlanNeeds {
  stalled: boolean
  headline: string
  actions: {
    kind: string
    title: string
    count: number
    /** `repository` is the item's node's, as its pill spells it (stoat#237); null when it names none. */
    items: {
      label: string
      node?: string | null
      command?: string | null
      link?: string | null
      holds?: number | null
      repository?: string | null
      /** On a merge (stoat#267): the upstream PRs still open that it should follow, in the server's words. */
      after?: string | null
    }[]
  }[]
}

/** One model's tokens (stoat#183). Cache reads and writes stand apart: they are most of a worker's bill. */
export interface ModelTokens {
  model: string
  input: number
  output: number
  cacheRead: number
  cacheWrite: number
  thinking: number
  costUsd?: number | null
  total: number
}

/** One unit of a step that ran a Bobcat Gate (stoat#167): its own run, verdict and, while in flight, live count. */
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
 * One pull request on an issue or pr node (stoat#130), the shape the card's PR line, the "needs a human" strip and the
 * plan runner all read. Settled facts come from the stored observation; `checkCounts`, `failingChecks` and `mergeState`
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
  /** The failing tests its failing checks name (stoat#143); absent from older servers. */
  failingTests?: string[] | null
  /** Its base is the default branch and that is red (stoat#143): which checks, and since which commit. */
  baseRed?: { branch: string; checks: string[]; tests: string[]; since: string | null; sinceHeadline: string | null; sinceAt: string; turned?: boolean } | null
  /** The commit its merge made on the base (stoat#259), once merged; absent from older servers. */
  mergeCommit?: string | null
  /** Red because its base is: every check failing on it fails on the default branch too (stoat#143). */
  redOnBase?: boolean
  /** The head that last resolved a conflict on it (stoat#268); absent from older servers. */
  resolvedAt?: string | null
  /** CI is off and the commit gate has not passed on its head since that resolution: merge-on-green waits (stoat#268). */
  resolvedUntested?: boolean
}

/** One fix budget (stoat#262): spent, out of, and the PR its latest attempt was spent on. */
export interface FixBudgetCount {
  used: number
  max: number
  pr: number
}

/** A node's fix budgets (stoat#262): its agent's own fixes, and the rebases other PRs' merges caused. */
export interface FixBudget {
  fix: FixBudgetCount | null
  rebase: FixBudgetCount | null
  spent: string[]
}

/** What a person can owe on one node (stoat#210). `start-runner` and `start-paused` belong to a repository, so never here. */
export type NodeNeed = 'question' | 'go-ahead' | 'fix-base' | 'merge' | 'partial' | 'findings' | 'person' | 'publish' | 'bump' | 'align' | 'bind'

/**
 * This node's own merge turned its repository's default branch red (stoat#259): the merge commit the sweep saw it turn on, the PR,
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
 * Where a node's open PR stands in its plan's merge order (stoat#267), on a node a person owes a merge: `rank` 0 merges first, `after` the upstream PRs still
 * open, and `words` the server's sentence (`after #790 (weasel-tfm): this depends on it`), null when nothing upstream is open. The server decides; views render.
 */
export interface MergeOrder {
  rank: number
  after: { node: string; pr: number; url: string; repository?: string | null }[]
  words?: string | null
}

/**
 * This node is a proposed fix for a red default branch (stoat#260): which red, who proposed it (`runner:{agent}` or a person), whether
 * anyone else touched it since, and whether the red is over. A runner withdraws only its own untouched proposal.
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

/** The five classes a card is in (stoat#233); a done card that needs nothing has none. */
export type Stance = 'you' | 'broken' | 'held' | 'moving' | 'waiting'

/** What a waiting card is ultimately waiting on (stoat#233). `id` is spelled as the card's plan would reference it. */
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
  /** Every PR on an issue or pr node, one each (stoat#130); null on other kinds and absent from older servers. */
  prs?: PullRequest[] | null
  /** The repository's own gates on this work (stoat#189). */
  localGates?: LocalGate[] | null
  /** Set on an issue or pr node whose repository has CI off on purpose (stoat#224): nothing waits for checks. */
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
  /** A person's go-ahead for the agent loop to claim this issue node (stoat#68). */
  approvedForAgents?: { by: string; at: string } | null
  /** A person could give this node its go-ahead now (stoat#127): a bound issue, not done, not yet approved. The
   * server's rule, stamped beside approvedForAgents; what a column's "approve all" picks. */
  approvable?: boolean
  /** A person asked for this node to run next (stoat#131): the plan runner launches it ahead of every other. Null
   * once the node is done. */
  expedited?: { by: string; at: string } | null
  /** A person could expedite this node (stoat#131): a kind the runner launches, not done. The server's rule. */
  expeditable?: boolean
  /** Uses `heavy` (stoat#191): one heavy node at a time on the machine. The card's toggle (stoat#236). */
  heavy?: boolean
  /** Keeps the machine to itself while it runs (stoat#221). The card's toggle (stoat#236). */
  exclusive?: boolean
  /** Kept for a cloud agent (stoat#140): a person's mark, or the plan's own `agent: cloud` (`declared`, by 'plan'). The
   * plan runner never takes a local slot for it. Null once the node is done. */
  cloud?: { by: string; at: string | null; declared: boolean } | null
  /** A person could mark this node for a cloud agent (stoat#140): a kind the runner launches, not done. */
  cloudMarkable?: boolean
  /** `cloud` when the claim's holder is a cloud agent (stoat#140): no probe here sees it, so its lease is its health. */
  claimWhere?: string | null
  /** Where a person watches the claim's holder: a cloud session's page (stoat#140). */
  claimLink?: string | null
  /** A person allowed this test-run gate to be decided by an agent's asserted result (stoat#98). */
  assertionsAllowed?: { by: string; at: string } | null
  /** A review node's findings and the decisions on them (stoat#125). */
  review?: import('@/lib/reviews').ReviewRecord | null
  /** The shared resources a runner holds this ready node back for (stoat#101): "waiting on postgres". */
  waitingOn?: string[] | null
  /** The dependencies that are not done, as the plan spells them (stoat#227): what a merge-on-green PR waits on. */
  unmet?: string[] | null
  /** Why a ready node the plan runner would launch is not being launched, or that it is next (stoat#176). Null for a node
   * that is not ready, is claimed, or is a kind the runner never launches. */
  launch?: import('@/lib/planRunners').NodeLaunch | null
  /** What every reported attempt on this node has cost (stoat#178); null when none reported one. */
  spentUsd?: number | null
  /** The node's fix budgets (stoat#262): how often the runner resumed its agent on its own PR, for its own fixes and for rebases other
   * PRs' merges caused. The card's PR line says `rebase 1/5` or `fix 2/2`. Absent from older servers. */
  fixBudget?: FixBudget | null
  /** What the node's worker reported leaving out (stoat#200). */
  partial?: { leftOut: string[]; done?: number | null; total?: number | null; by: string; at: string; label: string } | null
  /** A person does this node (stoat#199): no agent is offered it, and it is an action for them when ready. */
  forPerson?: boolean
  /** A publish on a folder feed (stoat#217): the next -local.N the runner packs, the feed folder and the repository's way of packing. */
  pack?: { feed: string; folder: string; release: string | null; next: string | null; why: string | null; repository: string | null; recipe: string | null } | null
  /** A real publish a local pack rehearses (stoat#220): the rehearsal's id. */
  rehearsedBy?: string | null
  /** A version diamond on a consume node's pin (stoat#231): what an upstream release in the plan needs above this pin. A warning, never a status. */
  versionSkew?: string[] | null
  /** Its own merge turned its repository's default branch red (stoat#259); the card leads with it in amber. */
  brokeBase?: BrokeBase | null
  /** It is a proposed fix for a red default branch (stoat#260); absent from older servers. */
  baseFix?: BaseFix | null
  /** Which of five classes the card is in, and why in a few words (stoat#233). */
  stance?: Stance | null
  stanceWhy?: string | null
  /** A waiting card's root blockers, most urgent first, at most five; `blockedByTotal` says how many there were. */
  blockedBy?: NodeBlocker[] | null
  blockedByTotal?: number | null
  /** On a card that needs a person, is broken or held: how many not-done nodes wait on it. */
  holds?: number | null
  /** A consume node's pin as the runner moves it (stoat#218), and where a rehearsed pin stands in the replay (stoat#220). */
  pin?: { package: string; manifest: string | null; branch: string | null; pinned: string | null; rehearsal: string | null; replay: 'local' | 'due' | 'replayed' | null; real: string | null; checkout: string | null; bumpedBy?: string | null } | null
  /** Who marked this node of theirs done, and when (stoat#199). */
  markedDone?: { by: string; at: string } | null
  /** Who accepted the node's partial work (stoat#200), while it stands: a person can send it back (stoat#229). */
  partialAccepted?: { by: string; at: string } | null
  /** A done issue whose closing PR is still open (stoat#261): done on its card, not for what depends on it until the PR merges or is closed. */
  landing?: { pr: number } | null
  /** Why a passed gate reads stale (stoat#256): `dirty`, `behind`, or both comma-joined. A person may accept it as it stands. */
  stalePass?: string | null
  /** Who accepted the gate's stale pass as it stands (stoat#256), while that pass is still its newest. */
  stalePassAccepted?: { by: string; at: string; relayedBy?: string | null } | null
  /** On a node a person owes a merge (stoat#267): its place in the plan's merge order and what open PR upstream it should follow. */
  mergeOrder?: MergeOrder | null
  /** The skills this node's work uses (stoat#185), resolved from the node, its plan and its kind. */
  skills?: string[] | null
  /** What the node's latest attempt carried into its first call, in tokens (stoat#187). */
  firstCallTokens?: number | null
  /** What the node's attempts used, per model (stoat#183). */
  usage?: ModelTokens[] | null
  /** What the holder asked and is parked on (stoat#114). */
  question?: import('@/lib/planQuestions').ClaimQuestion | null
  /** Where the question waits (stoat#120): `lead` (the plan's live lead agent) or `person`. A person can answer either. */
  questionRoute?: 'lead' | 'person' | null
  /** Where the question came from (stoat#230): `claim`, an agent parked in ask_person, or `runner`, an exited agent's words kept on the plan. */
  questionSource?: 'claim' | 'runner' | null
  /** A runner question asked in the agreed form; false for an agent's closing words. */
  questionAsked?: boolean | null
  /** A slice node's Event Modeling slice name (stoat#91): what the Event Model tools' warnings join on. */
  slice?: string | null
  /** The latest note a person left on this node (stoat#119): their word, moving nothing. */
  personNote?: { nodeId: string | null; text: string; links: string[]; by: string; at: string } | null
  /** What decided a test-run gate: run (Bobcat) | exec (stoat gate exec) | asserted. Null otherwise. */
  evidence?: string | null
  /** A test-run gate's declared steps and where each stands (stoat#99); null when it declares none. */
  steps?: GateStepView[] | null
  /** A gate with no steps whose suite was a Bobcat Gate (stoat#182): one run per unit under `{plan}/{node}/`. */
  units?: GateUnitView[] | null
  /** The one clean commit a done gate's stoat gate exec evidence passed on (stoat#111); null otherwise. */
  provenAt?: string | null
  /** What a done gate proved (stoat#228): its commit, a dirty tree, and how far its release branch has moved past it. */
  proof?: import('@/lib/gateProof').GateProof | null
  /** The server's live snapshot of the gate's running Bobcat run (stoat#99); null unless one is in flight. */
  progress?: import('@/lib/gateProgress').LiveRunProgress | null
  /** A failed gate with no steps: what kind of red it is, how many tests failed and which (stoat#269); a gate with steps says it per step. */
  failure?: GateFailureKind | null
  failedTests?: number | null
  failing?: FailingTest[] | null
  /** An issue or pr node's merge policy: manual-review | merge-on-green (stoat#66). */
  merge?: string | null
  /** The plan that OWNS the node — differs from the page's plan on a borrowed node. */
  plan: string
  /** The owning plan's colour. */
  color: string
  /** The repository the node belongs to, spelled as its pill is (stoat#210). Null is the plan-level pill. The server's rule:
   * never work it out from `ref`. Absent from older servers. */
  repository?: string | null
  /** What a person owes on this node (stoat#210): the plan's `needs` with nothing cut off, so filter on this. `merge` is an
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
  /** The session limits that apply to this plan (stoat#197). */
  limits?: SessionLimit[]
  /** A person lets this plan's runners create the issue for an approved unbound node (stoat#193). */
  realizeIssues?: boolean
  /** What the plan needs from a person, grouped by action (stoat#196); null when it needs nothing. */
  needs?: PlanNeeds | null
  /** One row per repository the plan touches, with or without a runner (stoat#198). */
  runners?: import('@/lib/planRunners').PlanRunnerRow[]
  /** Every repository the plan's cards name, upstream first (stoat#240): the order of the runner rows and the bands. */
  repositoryOrder?: string[]
  /** The plan's agent cap and what is using it (stoat#181); null with no cap. */
  agentCap?: { cap: number; inUse: number; holders: { node: string; agent: string }[]; full: boolean } | null
  /** When the plan last moved — an edit, a claim event, an observed change (stoat#71). */
  lastActivityAt?: string | null
  /** An agent is working it right now: some node's claim is held by a running session. */
  live?: boolean
  /** Per repository: nodes done out of total (stoat#70). A null repository is the plan-level pill. */
  repositories?: RepositoryPill[]
  /** The agent session leading the plan's run, and whether Stoat sees it alive (stoat#120). */
  lead?: import('@/lib/planQuestions').PlanLead | null
  /** The plan's runner as the status carries it (stoat#176): `none`, or its state, who paused it and its slots. */
  runner?: import('@/lib/planRunners').PlanRunnerSummary | null
  /** What the plan's agents have cost so far, as their launcher reported it per attempt (stoat#178); null before any did. */
  spentUsd?: number | null
  /** What the plan's attempts used, per model (stoat#183). */
  usage?: ModelTokens[] | null
  /** How many attempts that total is over (stoat#178). */
  costedAttempts?: number
  /** Why Stoat cannot read GitHub right now (stoat#151): no token, a spent rate limit and its reset, or a failing sweep. */
  gitHubProblem?: string | null
}

export interface RepositoryPill {
  repository: string | null
  done: number
  total: number
  live: boolean
}

export const usePlansStore = defineStore('plans', () => {
  const summaries = ref<PlanSummary[]>([])
  const statuses = ref<Record<string, PlanStatus>>({})
  /** Slugs whose status endpoint answered 409 — registered, but the document has errors. */
  const invalid = ref<Record<string, string[]>>({})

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
    } catch {
      // Best-effort: a dead backend keeps the last list rather than blanking the view.
    }
  }

  async function fetchStatus(slug: string, fetchImpl: typeof fetch = fetch): Promise<void> {
    try {
      const response = await fetchImpl(`/api/plans/${encodeURIComponent(slug)}/status`)

      if (response.status === 409) {
        const body = (await response.json()) as { errors?: string[] }
        invalid.value = { ...invalid.value, [slug]: body.errors ?? ['invalid plan document'] }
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

  return { summaries, statuses, invalid, allPlans, summaryOf, statusOf, fetchPlans, fetchStatus, applyStatus, dropPlan }
})
