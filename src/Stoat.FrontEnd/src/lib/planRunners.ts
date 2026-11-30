/**
 * The resident plan runners (stoat#102): `stoat run-plan <slug> <dir> --watch` registers one, and the
 * plan page starts, pauses, resumes it and restarts a node. A repository with no runner says how to start
 * one in a terminal, and since stoat#245 a person's Start on its band launches one on the server's machine.
 */

/** How a person resumes the agent that ran a node, in its own context (stoat#113). */
export interface AgentResume {
  session: string
  worktree: string
  /** `cd <worktree> && claude --resume <session>`, quoted for the shell. */
  command: string
}

export interface PlanRunnerCallout {
  kind: 'go-ahead' | 'review' | 'give-up' | 'question' | 'unmergeable' | 'merge' | 'fix' | 'cloud' | 'main-red' | 'drift' | 'limit' | string
  node: string | null
  detail: string
  at: string
  /** Null for a callout about a node no agent of the runner ran (a go-ahead, a limit). */
  resume?: AgentResume | null
  /** On a `question` (stoat#115): the agent asked a person, so the runner holds the node until it is
   * dismissed or restarted. False: its closing words, shown because its node did not go done. */
  asked?: boolean
}

export interface PlanRunnerCommandView {
  commandId: string
  kind: string
  node: string | null
  by: string
  at: string
  state: 'queued' | 'sent' | 'accepted' | 'refused' | string
  reason: string | null
}

/** The plan's base against its integration branch (stoat#118). */
export interface BaseDrift {
  base: string
  behind: number
  conflicts: string[]
  commits: string[]
}

/** Who paused a runner, and when (stoat#176). */
export interface PlanRunnerPause {
  by: string
  at: string
}

/** A plan's runner as its status carries it (stoat#176). */
export interface PlanRunnerSummary {
  /** `none` when no runner is registered; otherwise what the runner reported, or gone / disconnected. */
  state: string
  runnerId?: string | null
  host?: string | null
  repository?: string | null
  paused?: PlanRunnerPause | null
  parallel?: number | null
  slotsInUse: number
  detail?: string | null
}

/**
 * Why a ready node the plan runner would launch is not being launched (stoat#176): `paused`, `no-runner`, `stopping`,
 * `limited`, `waiting-for-slot`, `resource`, `go-ahead`, `held`, `exclusive` (another node keeps the machine), `draining` (this exclusive
 * node waits for the machine to empty) — or `next`, when nothing holds it.
 */
export interface NodeLaunch {
  reason: 'paused' | 'no-runner' | 'stopping' | 'limited' | 'waiting-for-slot' | 'agent-cap' | 'session-limit' | 'exclusive' | 'draining' | 'machine-resource' | 'resource' | 'go-ahead' | 'held' | 'next' | string
  detail: string
}

/** One repository a plan touches, with or without a runner (stoat#198). */
export interface PlanRunnerRow {
  repository: string | null
  /** running, paused, stopping, limited, waiting, held, waiting-for-go-ahead, waiting-on-dependency, no-work, no-runner, runner-gone. */
  state: string
  detail: string
  ready: number
  awaitingGoAhead: number
  working: string[]
  runner: { runnerId: string; host: string; projectDir: string; state: string; registeredAt: string; parallel?: number | null; connected: boolean } | null
  /** Live runners sharing this checkout (a duplicate); null or empty when there is one. */
  duplicates?: string[] | null
  /** Set while the repository's CI is off on purpose (stoat#224); null or absent while CI is on and watched. */
  ciOff?: CiOff | null
}

/** A repository's CI off on purpose (stoat#224): who, when and why, and the commit gate workers prove a change with instead. */
export interface CiOff {
  reason?: string | null
  by: string
  at: string
  gate?: string | null
  gateCommand?: string | null
  scope?: string | null
  sentence: string
}

/** Turn a repository's CI off on purpose, or back on (stoat#224). A person's control, with no MCP twin. */
export async function setCiMode(
  repository: string,
  off: boolean,
  by: string,
  reason = '',
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const query = new URLSearchParams({ by })
  if (off && reason.trim()) query.set('reason', reason.trim())
  try {
    const response = await fetchImpl(`/api/repositories/${repository}/ci-off?${query}`, { method: off ? 'POST' : 'DELETE' })
    if (response.ok) return { ok: true }
    const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

export interface PlanRunner {
  runnerId: string
  plan: string
  projectDir: string
  repository: string | null
  host: string
  pid: number
  /** running | paused | waiting | stopping | stopped while connected; gone | disconnected once not (stoat#112) */
  state: string
  /** Its command stream is open right now: the only sign of life the wire has. */
  connected: boolean
  registeredAt: string
  lastSeenAt: string
  running: string[]
  callouts: PlanRunnerCallout[]
  detail: string | null
  commands: PlanRunnerCommandView[]
  /** How the base has moved against the integration branch (stoat#118); null without one, or before the first check. */
  base?: BaseDrift | null
  /** Who paused it and when, while it is paused (stoat#176). */
  paused?: PlanRunnerPause | null
  /** Its --parallel: with `running`, how many of its slots are in use (stoat#176). */
  parallel?: number | null
  /** The agents a person answered through Stoat, and what each did with it (stoat#141). */
  conversations?: { node: string; question: string; answer: string; by: string; at: string; running: boolean; tail: string | null; reply: string | null }[] | null
  /** Every agent process it holds (stoat#271): `[]` once it is gone or disconnected; null or absent from a runner that predates the
   * field, whose nodes only `running` and the plan's claims place. */
  workers?: RunnerWorker[] | null
}

/** Why a runner's agent is running (stoat#271). */
export type RunnerWorkerKind =
  | 'launch'
  | 'fix-ci'
  | 'rebase'
  | 'fix-gate'
  | 'test-resolution'
  | 'answer'
  | 'continue'
  | 'restart'
  | 'resolve'
  | 'base-fix'

/**
 * One agent process a runner holds (stoat#271): the runner's word about its own process. It carries no health on purpose: whether
 * its session is running, idle or gone is the session probe's word.
 */
export interface RunnerWorker {
  node: string
  /** The session its claim was made with; null from a launcher that takes no preset session. */
  session: string | null
  worktree: string
  /** The node's launch attempt this runner is on; 0 when it launched none (a PR it took over after a restart). */
  attempt: number
  maxAttempts: number
  kind: RunnerWorkerKind | string
  startedAt: string
  model?: string | null
  /** On a follow-up kind only: which attempt of the budget its cause spends, never a launch. */
  fixAttempt?: number | null
  maxFixAttempts?: number | null
  log?: string | null
}

/**
 * The panel's word on a base the integration branch is behind but would merge cleanly with (stoat#118), or null. A
 * conflict is a `drift` callout instead; catching up cleanly is a decision, not an alarm, so it is said and no more.
 */
export function behindLine(runner: PlanRunner | null): string | null {
  const drift = runner?.connected ? runner.base : null
  if (!drift || drift.behind === 0 || drift.conflicts.length > 0) return null
  return `${drift.behind} commit${drift.behind === 1 ? '' : 's'} behind ${drift.base}, merges cleanly`
}

/**
 * How to resume the agent a CONNECTED runner last ran on a node, from its callouts (stoat#113), or null.
 * A runner that is gone says nothing: its callouts describe a loop nobody is running.
 */
export function resumeFor(runner: PlanRunner | null, node: string): AgentResume | null {
  if (!runner?.connected) return null
  return runner.callouts.find((c) => c.node === node && c.resume)?.resume ?? null
}

export type PlanRunnerCommandKind = 'start' | 'pause' | 'resume' | 'restart-node' | 'dismiss-question' | 'answer-question'

export async function fetchPlanRunners(fetchImpl: typeof fetch = fetch): Promise<PlanRunner[]> {
  const response = await fetchImpl('/api/plans/runners')
  if (!response.ok) throw new Error(`HTTP ${response.status}`)
  return (await response.json()) as PlanRunner[]
}

/** The runner a plan page shows: a connected one first, then the most recently registered. */
export function runnerFor(runners: PlanRunner[], plan: string): PlanRunner | null {
  const mine = runners.filter((r) => r.plan === plan)
  return (
    [...mine].sort(
      (a, b) => Number(b.connected) - Number(a.connected) || Date.parse(b.registeredAt) - Date.parse(a.registeredAt),
    )[0] ?? null
  )
}

export async function sendPlanRunnerCommand(
  runnerId: string,
  kind: PlanRunnerCommandKind,
  node: string | null,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/runners/${encodeURIComponent(runnerId)}/commands`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ kind, node, by }),
    })
    if (response.ok) return { ok: true }
    const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: body.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The runner of a plan that holds a node (stoat#198): the one running it or calling it out, else the one in its repository. */
export function runnerOfNode(runners: PlanRunner[], plan: string, node: { id: string; repo?: string | null }): PlanRunner | null {
  const mine = runners.filter((r) => r.plan === plan && r.connected)
  return (
    mine.find((r) => r.running.includes(node.id) || r.callouts.some((c) => c.node === node.id)) ??
    mine.find((r) => r.repository && node.repo && r.repository.toLowerCase() === node.repo.toLowerCase()) ??
    runnerFor(runners, plan)
  )
}

const RUNNERS_OPEN_KEY = 'stoat.plan.runners.open'

/** Whether the plan page's runners section is folded to one line (stoat#207), per person in this browser: folded until someone opens it. */
export function loadRunnersCollapsed(): boolean {
  try {
    return localStorage.getItem(RUNNERS_OPEN_KEY) !== 'true'
  } catch {
    return true
  }
}

export function saveRunnersCollapsed(collapsed: boolean): void {
  try {
    localStorage.setItem(RUNNERS_OPEN_KEY, String(!collapsed))
  } catch {
    // Remembering is a convenience; the section still folds.
  }
}

const ROW_STATE_WORDS: Record<string, string> = {
  'waiting-for-go-ahead': 'waiting for go-ahead',
  'waiting-on-dependency': 'waiting on a dependency',
  'no-work': 'no work ready',
  'no-runner': 'no runner',
  'runner-gone': 'runner gone',
}

/** A runner row's state in words (stoat#198), as a band header says it (stoat#235). */
export function rowStateWord(state: string): string {
  return ROW_STATE_WORDS[state] ?? state
}

/** A row's start command (stoat#198): the page's, naming the checkout the row wants. */
export function rowCommand(plan: string, row: { repository: string | null }): string {
  return startCommand(plan).replace('<projectDir>', row.repository ? `<a checkout of ${row.repository}>` : '<a checkout>')
}

/** The command that starts a runner for a plan, for the page to offer when there is none. */
export function startCommand(plan: string): string {
  return `stoat run-plan ${plan} <projectDir> --watch --paused --agent-args "--dangerously-skip-permissions"`
}

/**
 * The header Stoat's own page sends on a request that starts a process on the server's machine (stoat#245). A browser sends a
 * custom header cross-origin only after a preflight Stoat never answers, so another web page cannot start a runner.
 */
export const PERSON_HEADER = 'X-Stoat-Person'

/** What a Start runs with (stoat#245). `source` says where the checkout came from: request, repository, last-runner or none. */
export interface RunnerLaunchSettings {
  checkout: string | null
  launcher: string
  parallel: number
  agentArgs: string | null
  source: 'request' | 'repository' | 'last-runner' | 'none' | string
}

/** The last runner the page started for a plan and repository, and how far it got. */
export interface RunnerStartView {
  launchId: string
  pid: number
  log: string
  command: string
  by: string
  startedAt: string
  lines: string[]
  registered: boolean
  exited: boolean
}

/** What a Start would run, and every reason it would be refused (stoat#245). */
export interface RunnerStartPreview {
  plan: string
  repository: string
  settings: RunnerLaunchSettings
  arguments: string[]
  command: string
  refusals: string[]
  launchers: string[]
  latest: RunnerStartView | null
}

/** What a person may change in the Start dialog; a field left out keeps the repository's setting. */
export interface RunnerLaunchOverrides {
  checkout?: string | null
  launcher?: string | null
  parallel?: number | null
  agentArgs?: string | null
}

/** The preview's query: only what the person set, so the server fills in the rest from the repository's settings. */
export function runnerStartQuery(repository: string, overrides: RunnerLaunchOverrides = {}): string {
  const query = new URLSearchParams({ repository })
  if (overrides.checkout?.trim()) query.set('checkout', overrides.checkout.trim())
  if (overrides.launcher?.trim()) query.set('launcher', overrides.launcher.trim())
  if (overrides.parallel != null) query.set('parallel', String(overrides.parallel))
  if (overrides.agentArgs != null) query.set('agentArgs', overrides.agentArgs)
  return query.toString()
}

async function errorsOf(response: Response): Promise<string[]> {
  const body = (await response.json().catch(() => ({}))) as { errors?: string[] }
  return body.errors?.length ? body.errors : [`HTTP ${response.status}`]
}

/** What a Start for this repository would run, and why it would be refused. */
export async function fetchRunnerStart(
  plan: string,
  repository: string,
  overrides: RunnerLaunchOverrides = {},
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true; preview: RunnerStartPreview } | { ok: false; reason: string }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(plan)}/runner-start?${runnerStartQuery(repository, overrides)}`)
    if (!response.ok) return { ok: false, reason: (await errorsOf(response)).join(' ') }
    return { ok: true, preview: (await response.json()) as RunnerStartPreview }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** A person's Start: the server launches `stoat run-plan` for the repository on its own machine. Refused, it says every reason. */
export async function startRunner(
  plan: string,
  repository: string,
  settings: { checkout: string; launcher: string; parallel: number; agentArgs: string },
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true; started: RunnerStartView | null } | { ok: false; reasons: string[] }> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(plan)}/runner-start`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', [PERSON_HEADER]: '1' },
      body: JSON.stringify({ repository, ...settings, by }),
    })
    if (!response.ok) return { ok: false, reasons: await errorsOf(response) }
    const body = (await response.json().catch(() => ({}))) as { preview?: RunnerStartPreview }
    return { ok: true, started: body.preview?.latest ?? null }
  } catch (e) {
    return { ok: false, reasons: [e instanceof Error ? e.message : 'request failed'] }
  }
}

/** The last runner the page started for the repository: its log's tail, and whether it registered or exited. Null when there is none. */
export async function fetchRunnerStartLog(plan: string, repository: string, fetchImpl: typeof fetch = fetch): Promise<RunnerStartView | null> {
  try {
    const response = await fetchImpl(`/api/plans/${encodeURIComponent(plan)}/runner-start/log?${new URLSearchParams({ repository })}`)
    return response.ok ? ((await response.json()) as RunnerStartView) : null
  } catch {
    return null
  }
}

/** Keep polling a started runner's log until it registered or its process exited. */
export function startStillComingUp(view: RunnerStartView | null): boolean {
  return view !== null && !view.registered && !view.exited
}

/** A started runner in a few words, for the band: its last line while it comes up, how it ended if it died, nothing once it registered. */
export function startLine(view: RunnerStartView | null): string | null {
  if (!view || view.registered) return null
  const last = [...view.lines].reverse().find((line) => line.trim().length > 0)?.trim()
  if (view.exited) return `the runner exited before it registered${last ? `: ${last}` : ''}`
  return `starting (pid ${view.pid})${last ? `: ${last}` : ''}`
}

/** A held repository in words (stoat#197, #245): who holds it and since when, as a band header says it. */
export function holdLine(limit: { by: string; at: string }, now: Date = new Date()): string {
  const at = new Date(limit.at)
  if (Number.isNaN(at.getTime())) return `held by ${limit.by}`
  const pad = (n: number) => String(n).padStart(2, '0')
  const time = `${pad(at.getHours())}:${pad(at.getMinutes())}`
  const sameDay = at.toDateString() === now.toDateString()
  return `held by ${limit.by} since ${sameDay ? time : `${at.getFullYear()}-${pad(at.getMonth() + 1)}-${pad(at.getDate())} ${time}`}`
}

/**
 * The badge a ready card shows instead of "ready" when the plan runner will not launch it yet (stoat#176), or null. The
 * runner panel's poll is newer than the pushed status (a pause touches no stored event), so a CONNECTED runner that is paused
 * holds every node the status calls next or slot-bound; otherwise the node's own launch decides. Only a pause and a full
 * slot are badged: everything else the card already says (its claim, its go-ahead, the resource it waits on).
 */
export function launchHold(
  node: { ready: boolean; launch?: NodeLaunch | null },
  runner: PlanRunner | null,
): { kind: 'paused' | 'slot'; label: string; title: string } | null {
  const launch = node.launch
  if (!node.ready || !launch) return null

  const pausedNow = runner?.connected && runner.state === 'paused'
  if (launch.reason === 'paused' || (pausedNow && (launch.reason === 'next' || launch.reason === 'waiting-for-slot'))) {
    const pause = (pausedNow ? runner?.paused : null) ?? null
    const title = pause
      ? `ready, and held by the pause: the runner was paused by ${pause.by} at ${new Date(pause.at).toLocaleString()} — resume it on the runner panel`
      : launch.reason === 'paused'
        ? launch.detail
        : 'ready, and held by the pause — resume the runner on its panel'
    return { kind: 'paused', label: 'paused', title }
  }

  if (launch.reason === 'waiting-for-slot') {
    return { kind: 'slot', label: 'waiting for a slot', title: launch.detail }
  }

  // The plan's agent cap (stoat#181): the same hold as a full runner, for every runner on the plan.
  if (launch.reason === 'agent-cap') {
    return { kind: 'slot', label: 'waiting for an agent slot', title: launch.detail }
  }

  // A session limit (stoat#197): at zero, a person is holding work on purpose.
  if (launch.reason === 'session-limit') {
    return { kind: 'paused', label: 'on hold', title: launch.detail }
  }

  // An exclusive node keeps the machine (stoat#221): every other node waits for it, and it waits for the machine to drain.
  if (launch.reason === 'exclusive') {
    return { kind: 'paused', label: 'machine reserved', title: launch.detail }
  }
  if (launch.reason === 'draining') {
    return { kind: 'slot', label: 'waiting to run alone', title: launch.detail }
  }

  // A resource the whole machine shares (stoat#191): another plan's or repository's heavy node holds it, a running gate included.
  if (launch.reason === 'machine-resource') {
    return { kind: 'slot', label: 'waiting for heavy work', title: launch.detail }
  }

  return null
}
