// Seeds an isolated critterstack server with the demo the docs' screenshots show (build/screenshots/README.md).
//
//   node seed.mjs <server url> <work folder> <path to CritterStack.dll>
//
// Everything goes through critterstack's own surface: plan documents imported over REST, agents declared and claims
// taken over REST, memories and progress over MCP, Bobcat runs through the run console's ingest, and the Event Model
// through `critterstack import-event-model` and `critterstack warnings push`. Every repository, issue and package it
// names is public, every agent, host and checkout is made up, and nothing is read from this machine's own critterstack.
import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { copyFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const [base, work, serverDll] = process.argv.slice(2)
if (!base || !work || !serverDll) {
  console.error('usage: node seed.mjs <server url> <work folder> <path to CritterStack.dll>')
  process.exit(2)
}
const here = path.dirname(fileURLToPath(import.meta.url))
const by = 'maintainer'

const call = async (method, route, body, { text = false, ok = [200, 201, 202, 204] } = {}) => {
  const response = await fetch(base + route, {
    method,
    headers: body === undefined ? {} : { 'Content-Type': text ? 'text/plain' : 'application/json' },
    body: body === undefined ? undefined : text ? body : JSON.stringify(body)
  })
  if (!ok.includes(response.status)) {
    throw new Error(`${method} ${route} answered ${response.status}: ${(await response.text()).slice(0, 400)}`)
  }
  const raw = await response.text()
  try { return raw ? JSON.parse(raw) : null } catch { return raw }
}

let mcpId = 0
const mcp = async (name, args) => {
  const response = await fetch(`${base}/api/mcp`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
    body: JSON.stringify({ jsonrpc: '2.0', id: ++mcpId, method: 'tools/call', params: { name, arguments: args } })
  })
  let raw = await response.text()
  if (!raw.trimStart().startsWith('{')) raw = raw.split('\n').filter((l) => l.startsWith('data:')).map((l) => l.slice(5)).join('')
  const answer = JSON.parse(raw)
  if (answer.error || answer.result?.isError) throw new Error(`${name}: ${JSON.stringify(answer.error ?? answer.result).slice(0, 400)}`)
  const content = answer.result?.structuredContent ?? answer.result?.content?.[0]?.text
  return typeof content === 'string' ? (() => { try { return JSON.parse(content) } catch { return content } })() : content
}

const minutesAgo = (m) => new Date(Date.now() - m * 60_000).toISOString()
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

// --- Plans ----------------------------------------------------------------------------------------------------------
for (const [slug, file] of [['marten-10-docs', 'marten-docs.yaml'], ['saga-insight', 'saga-insight.yaml']]) {
  await call('PUT', `/api/plans/${slug}?by=${by}`, readFileSync(path.join(here, 'seed', file), 'utf8'), { text: true })
  console.log(`plan ${slug} imported`)
}

// --- Agents ---------------------------------------------------------------------------------------------------------
// Declared, as an agent with no Claude Code hooks would: made-up session ids, host and checkouts.
const agents = {
  marten: { session: 'demo-7c1e2a40', agent: 'marten-schema', cwd: '/code/marten', repository: 'JasperFx/marten',
    branch: 'gh-6273-schema-check', intent: 'Skip the runtime schema check after an eager apply' },
  polling: { session: 'demo-3b9d5f12', agent: 'polling-fix', cwd: '/code/wolverine', repository: 'JasperFx/wolverine',
    branch: 'gh-6441-one-poll', intent: 'One scheduled-job poll per node' },
  gate: { session: 'demo-91a0c6e8', agent: 'saga-gate', cwd: '/code/wolverine-gate', repository: 'JasperFx/wolverine',
    branch: 'main', intent: 'Prove the saga suites green' }
}
for (const a of Object.values(agents)) {
  await call('POST', `/api/agents/${a.session}/declare`, {
    agent: a.agent, host: 'build-box', cwd: a.cwd, repository: a.repository, branch: a.branch, intent: a.intent,
    activity: 'working', leaseMinutes: 240
  })
}
console.log('agents declared')

const node = (plan, id) => `/api/plans/${plan}/nodes/${id}`
const claim = (plan, id, a) => call('POST', `${node(plan, id)}/claim`, { agent: a.agent, leaseMinutes: 240, session: a.session })

// marten-schema: working its issue, with a checklist part done.
await claim('saga-insight', 'marten-schema-check', agents.marten)
await call('POST', `${node('saga-insight', 'marten-schema-check')}/steps`, {
  agent: agents.marten.agent,
  steps: [
    { id: 'repro', title: 'Reproduce the second schema check' },
    { id: 'fix', title: 'Skip it after an eager apply' },
    { id: 'gate', title: 'Marten CommitGate', gate: 'CommitGate' }
  ]
})
await call('POST', `${node('saga-insight', 'marten-schema-check')}/steps/repro`, { agent: agents.marten.agent, state: 'done', note: 'reproduced with ApplyAllConfiguredChangesToDatabaseAsync' })
await call('POST', `${node('saga-insight', 'marten-schema-check')}/steps/fix`, { agent: agents.marten.agent, state: 'running' })
await call('POST', `${node('saga-insight', 'marten-schema-check')}/report`, {
  agent: agents.marten.agent, note: 'Reproduced: QueueSqlCommand checks StorageFeatures again after an eager apply. The fix is a flag on the store options.'
})

// polling-fix: parked on a question for a person.
await claim('saga-insight', 'polling-twice', agents.polling)
await call('POST', `${node('saga-insight', 'polling-twice')}/report`, {
  agent: agents.polling.agent, note: 'Reproduced with two durability agents on one store: each node polls twice a cycle.'
})
await call('POST', `${node('saga-insight', 'polling-twice')}/questions`, {
  agent: agents.polling.agent,
  text: 'Both the node-wide fan-out and the durability agent start the scheduled-job poll. Which one should own it?',
  options: ['the durability agent', 'the node-wide fan-out'],
  recommended: 'the durability agent',
  needs: 'person',
  session: agents.polling.session
})
console.log('claims taken, question asked')

// --- The saga gate: three steps run, one red ------------------------------------------------------------------------
await claim('saga-insight', 'saga-gate', agents.gate)
const gateSteps = {
  build: { command: 'dotnet build wolverine.slnx -c Release -f net10.0', exit: 0, seconds: 94, ago: 41 },
  core: { command: 'dotnet test --project src/Testing/CoreTests -f net10.0', exit: 0, seconds: 612, ago: 39 },
  postgres: { command: 'dotnet test --project src/Persistence/PostgresqlTests -f net10.0', exit: 1, seconds: 845, ago: 28,
    tail: 'Failed saga_count_is_published_from_the_durability_sweep [2 s]\n  Expected count to be 3 but was 0\nFailed!  - Failed: 2, Passed: 1416, Skipped: 0, Total: 1418' }
}
for (const [step, s] of Object.entries(gateSteps)) {
  const runId = randomUUID()
  await call('POST', `${node('saga-insight', 'saga-gate')}/gate-runs`, {
    runId, step, command: s.command, commit: '9c4be27', dirty: false, host: 'build-box'
  })
  await call('POST', `${node('saga-insight', 'saga-gate')}/gate-runs/${runId}/finish`, {
    exitCode: s.exit, durationSeconds: s.seconds, outputTail: s.tail ?? null
  })
}
console.log('gate runs recorded')

// --- Bobcat runs, through the run console's ingest -----------------------------------------------------------------
const run = async ({ suite, repository, branch, tag, session, ago, tests, failing = [] }) => {
  const runId = randomUUID()
  const startedAt = new Date(Date.now() - ago * 60_000)
  const events = [{ type: 'run_started', runId, suite, repository, branch, mode: 'supervised', startedAt, totalScenarios: tests.length, tag, session }]
  let at = startedAt.getTime()
  let passed = 0
  let failed = 0
  tests.forEach((name, i) => {
    at += 900 + (i % 7) * 350
    const fails = failing.includes(name)
    if (fails) failed++; else passed++
    events.push({
      type: 'test_finished', runId, uid: `${suite}.${name}`, displayName: name, state: fails ? 'Failed' : 'Passed',
      durationMs: 900 + (i % 7) * 350, lane: i % 4, at: new Date(at),
      errorMessage: fails ? 'Shouldly.ShouldAssertException: count\n    should be\n3\n    but was\n0' : null
    })
  })
  events.push({ type: 'run_finished', runId, exitCode: failed ? 1 : 0, passed, failed, passedOnRetry: 0, indeterminate: 0, finishedAt: new Date(at + 1500) })
  await call('POST', '/api/ingest', { events })
  return runId
}

const sagaTests = [
  'saga_count_is_zero_with_no_open_sagas', 'saga_count_counts_each_open_saga_once', 'saga_count_skips_completed_sagas',
  'saga_count_is_published_from_the_durability_sweep', 'saga_history_reads_an_event_sourced_saga_stream',
  'saga_id_type_falls_back_to_the_saga_identity_member', 'saga_id_type_reads_a_strong_typed_id',
  'open_saga_tables_are_created_with_the_schema', 'open_saga_count_logs_nothing_when_schema_creation_is_off',
  'saga_descriptor_names_every_message_it_handles', 'saga_storage_reports_event_stream_history',
  'timeout_message_is_not_counted_as_a_saga_message'
]
await run({ suite: 'CoreTests', repository: '/code/wolverine-gate', branch: 'main', tag: 'saga-insight/saga-gate/core',
  session: agents.gate.session, ago: 38, tests: sagaTests })
await run({ suite: 'PostgresqlTests', repository: '/code/wolverine-gate', branch: 'main', tag: 'saga-insight/saga-gate/postgres',
  session: agents.gate.session, ago: 27, tests: sagaTests,
  failing: ['saga_count_is_published_from_the_durability_sweep', 'open_saga_tables_are_created_with_the_schema'] })
await run({ suite: 'DocumentDbTests', repository: '/code/marten', branch: 'gh-6273-schema-check', session: agents.marten.session, ago: 12,
  tests: ['eager_apply_skips_the_runtime_schema_check', 'lazy_store_still_checks_the_schema_once', 'queue_sql_command_applies_nothing_twice',
    'storage_features_are_checked_once_per_store', 'schema_check_survives_a_tenant_database_added_later'] })
await run({ suite: 'EventSourcingTests', repository: '/code/marten', branch: 'gh-6273-schema-check', session: agents.marten.session, ago: 6,
  tests: ['append_after_eager_apply', 'fetch_for_writing_after_eager_apply', 'projection_rebuild_after_eager_apply'] })
console.log('runs ingested')

// --- Progress, as a gate script reports it --------------------------------------------------------------------------
const progress = await mcp('start_progress', {
  name: 'saga gate', id: 'saga-gate-run', session: agents.gate.session, plan: 'saga-insight', node: 'saga-gate',
  repository: 'JasperFx/wolverine', by: agents.gate.agent,
  steps: [{ id: 'build' }, { id: 'core', title: 'CoreTests' }, { id: 'postgres', title: 'PostgresqlTests' }, { id: 'sqlserver', title: 'SqlServerTests' }]
})
for (const [step, state, exitCode] of [['build', 'done', 0], ['core', 'done', 0], ['postgres', 'failed', 1]]) {
  await mcp('report_progress', { id: 'saga-gate-run', step, state, exitCode })
}
await mcp('report_progress', { id: 'saga-gate-run', step: 'sqlserver', state: 'running', done: 37, total: 120, unit: 'tests' })
void progress
console.log('progress reported')

// --- Memories -------------------------------------------------------------------------------------------------------
const memories = [
  { title: 'The durability agent owns the scheduled-job poll', kind: 'decision', repository: 'JasperFx/wolverine',
    tags: ['durability', 'scheduling'],
    body: 'One poll per node, from the durability agent. The node-wide fan-out only wakes it.\n\nSee JasperFx/wolverine#6441.' },
  { title: 'SQL Server compliance runs need the heavy resource', kind: 'gotcha', repository: 'JasperFx/wolverine',
    tags: ['sqlserver', 'tests'],
    body: 'Run `SqlServerTests` alone on the machine. Two at once time out on the burst specs (JasperFx/wolverine#6433).' },
  { title: 'Apply the schema eagerly in Marten test hosts', kind: 'convention', repository: 'JasperFx/marten',
    tags: ['schema', 'tests'],
    body: 'Call `ApplyAllConfiguredChangesToDatabaseAsync()` in the fixture, so no test pays for the first schema check.' },
  { title: 'Proving the saga gate', kind: 'how-to', plan: 'saga-insight', tags: ['gates'],
    body: 'Run `critterstack gate run saga-insight/saga-gate` from a Wolverine checkout with Postgres and SQL Server up (`docker compose up -d`).' }
]
// Each is filed under a repository or a plan; record_memory takes that as its scope and the scope's key.
for (const { repository, plan, ...m } of memories) {
  await mcp('record_memory', { ...m, scope: repository ? 'repository' : 'plan', scopeKey: repository ?? plan, agent: agents.gate.agent })
}
console.log('memories recorded')

// --- A person's note --------------------------------------------------------------------------------------------------
await call('POST', `/api/plans/saga-insight/notes`, { text: 'The 7.1 cut waits on the saga count. Nothing else in this plan blocks it.', by })

// --- The Event Model: four chapters of the public K9CRUSH board, as CritterCrush imports them -------------------------
// The board is JasperFx/CritterStackSamples' CritterCrush/models/K9CRUSH.emlang.v3.2026-07-31.yaml (MIT, from
// Powerworks-Global/K9DatingApp). Set CRITTERCRUSH_BOARD to its path; without it the Event Model is not seeded.
const board = process.env.CRITTERCRUSH_BOARD
if (board && existsSync(board)) {
  const em = path.join(work, 'event-model')
  mkdirSync(em, { recursive: true })
  const copy = path.join(em, path.basename(board))
  copyFileSync(board, copy)
  const out = path.join(em, 'out')
  const cli = (args, input) => execFileSync('dotnet', [serverDll, ...args], { cwd: em, input, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 })
  const report = cli(['import-event-model', copy, '-m', 'CritterCrush', '--out', out, '--strong-typed-ids',
    '--starts-stream', 'RequestHomeCheck=HomeCheck',
    '--chapter', 'TheWouldBeAdopter', 'ShelterReviewsApplication', 'VolunteeringAndHomeChecks', 'BookingAppointments',
    '--url', base, '--json'])

  // The import pushed its half with the folder it wrote to as `root`, a temporary path. Push it again as the sample's
  // repository instead, beside the application's own half (the two chapters the sample's code builds first).
  const merged = await call('GET', '/api/event-model?name=CritterCrush')
  await call('DELETE', '/api/event-model/import?name=CritterCrush')
  const where = 'repository=JasperFx/CritterStackSamples&branch=main'
  const app = { ...merged, slices: merged.slices.filter((s) => ['TheWouldBeAdopter', 'ShelterReviewsApplication'].includes(s.chapter)) }
  await call('PUT', `/api/event-model/default?${where}`, app)
  await sleep(1000)
  await call('PUT', `/api/event-model/import?${where}`, merged)

  // The warnings, with the files they name relative to the application project rather than the temporary folder.
  const relative = report.split(out).join('src/CritterCrush')
  writeFileSync(path.join(em, 'import.json'), relative)
  cli(['warnings', 'push', '--url', base], relative)
  console.log('event model pushed')
} else {
  console.log('CRITTERCRUSH_BOARD not set: the Event Model is not seeded')
}

console.log('seeded')
