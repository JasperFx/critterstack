/**
 * GENERATED FILE — do not edit by hand.
 *
 * TypeScript types of Bobcat.Ui's wire records (Bobcat.Ui.Contracts.MonitorEvent, from the
 * pinned Bobcat.Ui package), emitted by src/Stoat.Tests/Contracts/TypeScriptContracts.cs
 * (NJsonSchema over the package's records, through the serializer settings the wire uses).
 * Regenerate after moving the Bobcat.Ui pin with:
 *
 *   CRITTERSTACK_WRITE_CONTRACTS=1 dotnet test --project src/Stoat.Tests/ -f net10.0 --filter-class "*TypeScriptContractTests"
 *
 * TypeScriptContractTests fails the build when this file drifts from the C# source, so a
 * new or changed record shows up here by regenerating, never by hand-editing. The envelope
 * `type` strings are Wolverine's snake_case message type names, which the C# side pins as
 * the JSON type discriminators too — one spelling everywhere.
 */

/** The {type, data} frame relayToStore switches on — the transport's shape, not a contract record. */
export interface MonitorEnvelope {
  type: string
  data: unknown
}

/** Every envelope `type` the monitor relays — the [JsonDerivedType] discriminators on MonitorEvent. */
export type MonitorEventType =
  | 'run_started'
  | 'run_heartbeat'
  | 'run_finished'
  | 'scenario_started'
  | 'scenario_finished'
  | 'retry_scheduled'
  | 'step_started'
  | 'step_finished'
  | 'step_progress'
  | 'lane_started'
  | 'lane_finished'
  | 'resource_recycled'
  | 'worker_faulted'
  | 'worker_started'
  | 'test_stalled'
  | 'test_started'
  | 'test_finished'
  | 'run_progress'
  | 'track_healed'

export interface MonitorEvent {
  runId: string
  /** The STJ discriminator — already dispatched on by relayToStore, so handlers never need it. */
  type?: MonitorEventType
}

/** A suite run announced itself. Repository is the root repository path — the dashboard's grouping key when several suites run in parallel on one box. Mode distinguishes an in-process BobcatRunner from a supervised multi-worker run. */
/** Envelope type: 'run_started' */
export interface RunStarted extends MonitorEvent {
  suite: string
  repository: string
  branch: string | null
  mode: string
  startedAt: string
  totalScenarios: number | null
  tag?: string | null
  session?: string | null
  command?: string | null
}

/** Periodic liveness signal. A run that stops heartbeating without a RunFinished is presumed crashed/orphaned and rendered as such rather than "still running" forever. */
/** Envelope type: 'run_heartbeat' */
export interface RunHeartbeat extends MonitorEvent {
  at: string
}

/** Envelope type: 'run_finished' */
export interface RunFinished extends MonitorEvent {
  exitCode: number
  passed: number
  failed: number
  passedOnRetry: number
  indeterminate: number
  finishedAt: string
  acceptanceFailing?: number | null
  skipped?: number | null
  droppedEvents?: number | null
}

/** Attempt is 1-based; a value above 1 marks a retry attempt. TotalSteps is how many steps this attempt will run — the plan is built before the scenario is announced, so it is a fact rather than an estimate; null from a publisher that predates it. For a projected test with no marker comments the publisher falls back to the plan's count (stoat#59). */
/** Envelope type: 'scenario_started' */
export interface ScenarioStarted extends MonitorEvent {
  uid: string
  feature: string
  scenario: string
  attempt: number
  at: string
  totalSteps?: number | null
  declaredSteps?: DeclaredStepInfo[] | null
  plannedSteps?: PlannedStepInfo[] | null
  parentSpecId?: string | null
}

/** One declared step on the wire (issue #304): a marker comment's keyword and sentence, with no status, duration or id — what ran attaches to it through StepStarted.DeclaredStepNumber. Line is the comment's source line (bobcat#810), null from an older publisher. */
export interface DeclaredStepInfo {
  keyword: string
  text: string
  line: number | null
}

/** One step a scenario plans to take, on the wire (stoat#59). Keyword is Given / When / Then, or EMPTY for a step that spells no keyword — rendered as no label, never as a default. Template is the step text with its placeholders UNRESOLVED: at plan time no argument has been evaluated, and filling them in would describe a run that did not happen. Grammar is the bound step method as Type.Method; DeclaredStepNumber is the 1-based marker comment the call sits under, or null. Line is the call site's source line (bobcat#810), null from an older publisher. */
export interface PlannedStepInfo {
  keyword: string
  template: string
  grammar: string
  declaredStepNumber: number | null
  line: number | null
}

/** Outcome mirrors RunOutcome: CleanPass / PassOnRetry / Failed / Aborted. Uid is the spec identity {Feature}/{Scenario} — the Identity a design-time SpecificationDescriptor carries (issue #106), so run evidence joins the Event Model without a mapping table. TouchedTypes is the run evidence itself (issue #107): CLR types the scenario observably touched, in first-touch order, deduplicated — observed, never asserted; null from an older publisher or a scenario that recorded nothing. At stamps when the scenario finished, so a consumer can age the evidence; both are optional and additive. Reports (bobcat#408, Bobcat 0.37.0) are the scenario's own accounts of what its system did, as cell grids rather than any one step's claim, already filtered by visibility — so a passing scenario carries none unless the run was verbose. StepsMs (bobcat#477, Bobcat 0.50.0) is what the scenario's top-level steps cost, summed, next to DurationMs, which is the whole bracket; the difference is time no step owns. The projected lane sends it, and null means "not measured", never zero. ParentSpecId (bobcat#569) names the method's identity when this scenario is one row of a data-driven specification. Attachments (bobcat#571) are references to the failure evidence the scenario kept — name, media type, size, path, step — never the bytes, latched like Reports; SuppressedAttachments counts the ones past the per-scenario cap. */
/** Envelope type: 'scenario_finished' */
export interface ScenarioFinished extends MonitorEvent {
  uid: string
  outcome: string
  attempts: number
  durationMs: number
  errorMessage: string | null
  touchedTypes?: TouchedType[] | null
  at?: string | null
  reports?: ScenarioReportInfo[] | null
  stepsMs?: number | null
  parentSpecId?: string | null
  logs?: StepLogInfo[] | null
  attachments?: ScenarioAttachmentInfo[] | null
  suppressedAttachments?: number | null
  lifecycle?: string | null
}

/** A CLR type a scenario touched, on the wire (issue #107). Deliberately the same three fields as JasperFx's TypeDescriptor — FullName is the join key against the resolved types a design-time SpecificationDescriptor carries — but mirrored here rather than referenced, because this file is a dependency-free copy of the wire contract. */
export interface TouchedType {
  name: string
  fullName: string
  assemblyName: string
}

/** One scenario report on the wire (bobcat#408): a titled grid describing what the scenario's system actually did, as opposed to whether it matched. It carries StepCell, not a sibling cell record — one cell shape on this wire, so an informational cell arrives with Value set. Columns gives the grid its order (cells place themselves by RowIndex against it), and SuppressedRows is how many rows were dropped: zero means none, and a truncation a reader cannot see is a report that misleads. */
export interface ScenarioReportInfo {
  title: string
  columns: string[]
  cells: StepCell[]
  shortTitle: string | null
  suppressedRows: number
}

/** One value comparison a step reported — Storyteller's expected/actual cell (stoat#58). Status is the framework's own word (success / failed / error / ok), verbatim and never re-labelled by the publisher. RowIndex is -1 for a cell in an ordinary sentence and the 0-based row for one that belongs to a table. */
export interface StepCell {
  name: string
  status: string
  expected: string | null
  actual: string | null
  note: string | null
  rowIndex: number
  /** The plain text of a cell nothing JUDGED (bobcat#396, Bobcat 0.30.0): a decision
          table's input column, an echoed value. Null whenever Expected, Actual or Note says something —
          and deliberately not folded into Actual, because a cell with neither is how a report knows an
          input column earns no verdict. Missing from this mirror until Bobcat 0.30.0, so every literal
          reached the grid empty. */
  value: string | null
  /** What a judged cell compared, as one word from Bobcat's closed set
          (bobcat#384, Bobcat 0.37.0): equals, notEquals, greaterThan,
          greaterThanOrEqual, lessThan, lessThanOrEqual, contains,
          startsWith, endsWith, approximately, isNull, isNotNull,
          isEmpty, isNotEmpty. Null means equality — what every publisher said before
          the field existed. Not a fifth content field: it says how Expected and Actual RELATE. */
  comparison: string | null
}

/** The log lines one step wrote through SpecLog.Write (bobcat#547), or the scenario's own lines when StepId is null. Suppressed counts the lines past the per-step cap that were not kept, so a consumer says "…and N more" rather than truncating silently. */
export interface StepLogInfo {
  stepId: string | null
  lines: string[]
  suppressed: number
}

/** A reference to one attachment (bobcat#571): Path is the file beside the run's results file, null when it went to the test platform instead; StepId is the step it hangs on, null for the scenario; Omitted says why the bytes were not kept (over the size cap). */
export interface ScenarioAttachmentInfo {
  name: string
  mediaType: string
  size: number
  path: string | null
  stepId: string | null
  omitted: string | null
}

/** Disposition mirrors DispositionKind; Reason is the human-readable policy reason. */
/** Envelope type: 'retry_scheduled' */
export interface RetryScheduled extends MonitorEvent {
  uid: string
  nextAttempt: number
  disposition: string
  reason: string
}

/** Kind mirrors StepKind (Given/When/Then/...) and is free-form: "" is a step that spells no keyword (a [Step] grammar) and "And" a repeat of the previous keyword, decided by the recorder (stoat#59). StepNumber is the step's 1-based position in the attempt and TotalSteps the attempt's count, so "step 3 of 9" needs no counting of events a watcher may have missed; ScenarioElapsedMs is how far into the scenario's wall clock the step started. All three are null from an older publisher. */
/** Envelope type: 'step_started' */
export interface StepStarted extends MonitorEvent {
  uid: string
  stepId: string
  kind: string
  text: string
  stepNumber?: number | null
  totalSteps?: number | null
  scenarioElapsedMs?: number | null
  declaredStepNumber?: number | null
  plannedStepNumber?: number | null
  values?: StepValueSpan[] | null
  parentStepId?: string | null
}

/** Where one substituted input value sits in a step's rendered sentence (stoat#59). */
export interface StepValueSpan {
  start: number
  length: number
}

/** A step's own report, at the end of it — everything Storyteller put on a specification line. Status mirrors ResultStatus (ok/success/failed/error/missing/invalid). ScenarioElapsedMs is how far into the scenario's wall clock the step finished; null from an older publisher. */
/** Envelope type: 'step_finished' */
export interface StepFinished extends MonitorEvent {
  uid: string
  stepId: string
  status: string
  durationMs: number
  errorMessage: string | null
  scenarioElapsedMs?: number | null
  cells?: StepCell[] | null
  columns?: string[] | null
  logs?: string[] | null
  diagnostics?: { [key: string]: string; } | null
  exceptionType?: string | null
  stackTrace?: string | null
  stackFrames?: string[] | null
  hiddenStackFrames?: number
}

/** Interim progress from a step that is still running — the wire form of Bobcat's IExecutionObserver.StepProgress. Two shapes share one event: a [TableGrammar] ticking through its rows (Row/TotalRows set, no Message) and a [WaitFor] poll loop reporting what it last saw (Message set, no rows). ElapsedMs is time since the step started. Upserted per step by every consumer — only the latest matters. */
/** Envelope type: 'step_progress' */
export interface StepProgress extends MonitorEvent {
  uid: string
  stepId: string
  message: string | null
  row: number | null
  totalRows: number | null
  elapsedMs: number
  cells?: StepCell[] | null
}

/** A supervisor lane's worker was handed a set of tests (issue #84). Fired for the first pass and again for a same-process retry, which goes back to the lane the test ran in — so a lane can start more than once, each time with the uids it was handed. Isolated and recycled runs are not lanes: they are one-test processes and never announce one. */
/** Envelope type: 'lane_started' */
export interface LaneStarted extends MonitorEvent {
  lane: number
  uids: string[]
  at: string
}

/** The lane's worker finished the set it was given. Crashed mirrors WorkerRunResult.Crashed — the account of the crash (exit code, last standard error) travels on WorkerFaulted. Outcomes is how many results the worker reported, which matters for a foreign-framework worker (xUnit, tUnit) that streams no scenario events of its own. */
/** Envelope type: 'lane_finished' */
export interface LaneFinished extends MonitorEvent {
  lane: number
  outcomes: number
  crashed: boolean
  at: string
}

/** A supervisor-owned resource was thrown away and stood up again before a retry. */
/** Envelope type: 'resource_recycled' */
export interface ResourceRecycled extends MonitorEvent {
  resource: string
  at: string
}

/** A worker process died, with the account of it a person needs at 2am: the lane it was running (null for a one-test isolated or recycled process), the exit code when it had exited by the time the supervisor looked, and the tail of its standard error. Fault is the human-readable sentence SupervisorResults.WorkerFaults collects, so the dashboard and the report agree. */
/** Envelope type: 'worker_faulted' */
export interface WorkerFaulted extends MonitorEvent {
  lane: number | null
  fault: string
  exitCode: number | null
  standardError: string | null
  at: string
}

/** A worker process was launched (issue #146): its purpose (Lane / Isolated / Recycled — a discovery worker is never announced, because it launches before the run bracket opens and run_started stays the stream's first event), the lane when it is one (null otherwise, same rule as WorkerFaulted), and its OS pid when the client drives a separate process. This is where lane-to-pid correlation starts — the fact an external diagnostic (a dump, an RSS sampler) must be pointed at, which consumers previously had to guess from /proc. */
/** Envelope type: 'worker_started' */
export interface WorkerStarted extends MonitorEvent {
  lane: number | null
  purpose: string
  processId: number | null
  at: string
}

/** A test crossed its stall threshold (issue #145) — in flight longer than its budget allows. Fired once per attempt; the run_progress stream's longest-running clause is the continuous view. The name is the value: a hung batch's log cannot say which test wedged, and the CI cap that eventually fires takes the answer with it. InFlightMs is how long the test had been running at detection. */
/** Envelope type: 'test_stalled' */
export interface TestStalled extends MonitorEvent {
  uid: string
  displayName: string
  inFlightMs: number
  lane: number | null
  processId: number | null
  at: string
}

/** One foreign test started (issue #195) — the supervisor's forwarding of a worker's live testing/testUpdates/tests stream, which is the only per-test progress a run whose worker is not itself a Bobcat runner ever produces. A Bobcat worker publishes its own richer scenario/step stream, and the console's fold lets that stream win for any uid it touches, so the two never fight over the same test. */
/** Envelope type: 'test_started' */
export interface TestStarted extends MonitorEvent {
  uid: string
  displayName: string
  lane: number | null
  at: string
  specId?: string | null
}

/** One foreign test reached a verdict (issue #195). State is the framework's own word — Passed / Failed / Error / Skipped / Timeout / Cancelled — deliberately NOT re-labelled into Bobcat's RunOutcome vocabulary by the publisher: two enums meaning the same thing is how a vocabulary drifts, and the console does the mapping in one documented place per side. Indeterminate never travels here: silence is not a verdict, and a padded outcome is not a live one. */
/** Envelope type: 'test_finished' */
export interface TestFinished extends MonitorEvent {
  uid: string
  displayName: string
  state: string
  /** How long the test was in flight, measured from its own in-progress update. Null when the
supervisor never saw that update (it attached mid-test, or the worker never sent one) —
unmeasured is never zero. */
  durationMs: number | null
  lane: number | null
  at: string
  specId?: string | null
  errorMessage?: string | null
  stackTrace?: string | null
}

/** The supervisor's live progress (issue #148, bobcat#767) — distinct from run_heartbeat, which is a bare liveness ping. Posted at a bounded cadence while the run is going (at most once a second as the counts change, immediately when the failed count changes) and on every opt-in HeartbeatInterval beat. For a foreign-framework worker (xUnit, tUnit) that streams no scenario events, this is the only live progress a run has. The longest-running trio is null when nothing is in flight; PeakWorkerRssBytes is the highest worker RSS seen so far when memory sampling (issue #149) is on, and null otherwise — unmeasured is never zero. */
/** Envelope type: 'run_progress' */
export interface RunProgress extends MonitorEvent {
  elapsedMs: number
  completed: number
  total: number
  inFlight: number
  longestRunningUid: string | null
  longestRunningDisplayName: string | null
  longestRunningMs: number | null
  peakWorkerRssBytes: number | null
  at: string
  passed?: number | null
  failed?: number | null
  retried?: number | null
  workersBusy?: number | null
}

/** A gate track's service was healed after the supervised run degraded (bobcat#824) — the run was slow against its known durations (or a test stalled), the supervisor paused it, the track's heal hook recreated the service, and the run resumed on fresh workers. One event per track per heal, posted once the pace after the heal is known or at the run's end, so it carries both sides. Paces are mean milliseconds per test — before the heal, after it, and what those tests are known to take — each null where nothing measured it. Cause mirrors Bobcat's DegradationCause (SlowTests / Stall); null from a publisher that predates it. */
/** Envelope type: 'track_healed' */
export interface TrackHealed extends MonitorEvent {
  track: string
  reason: string
  heal: number
  paceBeforeMs: number | null
  paceAfterMs: number | null
  at: string
  cause?: string | null
  knownPaceMs?: number | null
}

export interface BatchedWebSocketPayload {
  items: BatchedWebSocketItem[]
}

export interface BatchedWebSocketItem {
  type: string
  data: any
}
