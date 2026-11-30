import { describe, expect, it } from 'vitest'
import { agentBoard, missingPlans, quietWords, resumeOf, stepLine, type AgentRoster, type RosterClaim, type RosterSession } from '../agentBoard'
import type { PlanRunner, RunnerWorker } from '@/lib/planRunners'
import type { GateStepView, NodeStatus, PlanStatus } from '@/stores/plans-store'

/**
 * The Agents page's rows (stoat#274), pure: every live agent once, each card the plans store's own node status. The tests are
 * named for the answer each refuses, as #246's design lists them.
 */
const NOW = Date.parse('2026-11-12T12:00:00Z')
const ago = (ms: number) => new Date(NOW - ms).toISOString()
const MIN = 60_000

function node(plan: string, id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'issue', title: id, status: 'open', ready: false, ref: null, detail: null, observedTitle: null, assignees: null,
    openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null, claimedBy: null, note: null, claimHealth: null,
    claimHealthReason: null, claimSession: null, plan, color: '#0ea5e9', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

function plan(slug: string, nodes: NodeStatus[], overrides: Partial<PlanStatus> = {}): PlanStatus {
  return { slug, title: slug, color: '#0ea5e9', nodes, ready: [], borrowed: [], ...overrides }
}

function claim(plan: string, node: string, overrides: Partial<RosterClaim> = {}): RosterClaim {
  return {
    plan, node, agent: 'claude', claimedAt: ago(30 * MIN), expiresAt: ago(-20 * MIN), note: null, health: 'held', reason: null,
    sessionId: null, link: 'session', steps: null, run: null, ...overrides,
  }
}

function session(sessionId: string, overrides: Partial<RosterSession> = {}): RosterSession {
  return {
    sessionId, name: sessionId, cwd: `/code/${sessionId}`, project: 'marten', branch: 'main', pid: 4242, state: 'running',
    stopCause: null, startedAt: ago(60 * MIN), lastActivityAt: ago(5 * MIN), activeAt: ago(20_000), claims: [],
    provenance: 'observed', repository: 'JasperFx/marten', declaration: null, ...overrides,
  }
}

function worker(node: string, overrides: Partial<RunnerWorker> = {}): RunnerWorker {
  return { node, session: null, worktree: `/code/wt/${node}`, attempt: 1, maxAttempts: 2, kind: 'launch', startedAt: ago(41 * MIN), model: 'sonnet', ...overrides }
}

function runner(plan: string, overrides: Partial<PlanRunner> = {}): PlanRunner {
  return {
    runnerId: `r-${plan}`, plan, projectDir: '/code/marten', repository: 'JasperFx/marten', host: 'mbp', pid: 4411, state: 'running',
    connected: true, registeredAt: ago(120 * MIN), lastSeenAt: ago(0), running: [], callouts: [], detail: null, commands: [],
    parallel: 4, workers: [], ...overrides,
  }
}

function roster(sessions: RosterSession[], unlinkedClaims: RosterClaim[] = []): AgentRoster {
  return { sessions, trees: [], unlinkedClaims }
}

function step(id: string, state: string, overrides: Partial<GateStepView> = {}): GateStepView {
  return { id, title: null, run: null, state, exitCode: null, at: null, ...overrides }
}

function allSessionIds(board: ReturnType<typeof agentBoard>): string[] {
  return [
    ...board.runners.flatMap((r) => r.cards.map((c) => c.strip.session)),
    ...board.leads.map((l) => l.sessionId),
    ...[...board.working, ...board.idle, ...board.ended].map((r) => r.session.sessionId),
  ].filter((x): x is string => !!x)
}

describe('agentBoard', () => {
  it("a runner's worker is never listed again among the sessions", () => {
    const statuses = { net11: plan('net11', [node('net11', 'marten-tfm'), node('net11', 'marten-gate')]) }
    const board = agentBoard(
      roster([
        session('w-1', { claims: [claim('net11', 'marten-tfm', { sessionId: 'w-1' })] }),
        session('w-2', { claims: [claim('net11', 'marten-gate', { sessionId: 'w-2' })] }),
        session('person', {}),
      ]),
      [runner('net11', { running: ['marten-tfm', 'marten-gate'], workers: [worker('marten-tfm', { session: 'w-1' }), worker('marten-gate', { session: 'w-2', attempt: 2 })] })],
      statuses,
      NOW,
    )

    expect(board.runners).toHaveLength(1)
    expect(board.runners[0]!.cards.map((c) => c.node)).toEqual(['marten-tfm', 'marten-gate'])
    expect(board.runners[0]!.slots).toBe('2 of 4 slots')
    expect(board.runners[0]!.where).toBe('mbp pid 4411')
    expect(board.working).toEqual([])
    expect(board.idle.map((r) => r.session.sessionId)).toEqual(['person'])
    // Every session exactly once.
    const ids = allSessionIds(board)
    expect(ids.sort()).toEqual(['person', 'w-1', 'w-2'])
    expect(new Set(ids).size).toBe(ids.length)
  })

  it('a lead holding claims is one row, with its cards', () => {
    const tfm = node('net11', 'docs')
    const statuses = {
      net11: plan('net11', [tfm], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(170 * MIN), live: true, state: 'running' } }),
      other: plan('other', [], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(10 * MIN), live: true, state: 'running' } }),
    }
    const board = agentBoard(roster([session('lead-1', { claims: [claim('net11', 'docs', { sessionId: 'lead-1' })] })]), [], statuses, NOW)

    expect(board.leads).toHaveLength(1)
    expect(board.leads[0]!.plans.map((p) => p.plan)).toEqual(['net11', 'other'])
    expect(board.leads[0]!.cards.map((c) => c.node)).toEqual(['docs'])
    expect(board.leads[0]!.cards[0]!.status).toBe(tfm)
    expect(board.working).toEqual([])
    expect(board.idle).toEqual([])
  })

  it('a session with no claim never renders an empty card', () => {
    const board = agentBoard(roster([session('quiet-one'), session('done-one', { state: 'stopped', stopCause: 'exited' })]), [], {}, NOW)

    expect(board.idle.map((r) => r.session.sessionId)).toEqual(['quiet-one'])
    expect(board.idle[0]!.cards).toEqual([])
    expect(board.ended[0]!.cards).toEqual([])
    expect(board.working).toEqual([])
  })

  it('a stalled agent is never offered a resume command', () => {
    const stalled = session('idle-1', { state: 'idle', claims: [claim('p', 'n', { sessionId: 'idle-1', health: 'stalled' })] })
    const board = agentBoard(roster([stalled]), [], { p: plan('p', [node('p', 'n')]) }, NOW)

    expect(board.working[0]!.cards[0]!.strip.resume).toBeNull()
    expect(resumeOf(stalled, { session: 'idle-1', worktree: '/w', command: 'cd /w && claude --resume idle-1' })).toBeNull()
    expect(resumeOf(session('wait', { state: 'awaiting-input' }), null)).toBeNull()
  })

  it("a running step's time is counted from the step's start, never the claim's", () => {
    const gate = node('p', 'gate', {
      kind: 'test-run-gate', status: 'running',
      steps: [step('build', 'passed', { at: ago(150 * MIN) }), step('http', 'running', { at: ago(134 * MIN), runId: 'run-1' })],
    })
    const board = agentBoard(
      roster([session('s', { claims: [claim('p', 'gate', { sessionId: 's', claimedAt: ago(151 * MIN) })] })]),
      [],
      { p: plan('p', [gate]) },
      NOW,
    )

    expect(board.working[0]!.cards[0]!.strip.step).toEqual({ step: 'http', text: 'in step http 2h 14m', progress: 'bar', detail: null })
  })

  it('an exec-only step never shows a progress bar it does not have', () => {
    const exec = node('p', 'gate', { kind: 'test-run-gate', status: 'running', steps: [step('jfx', 'running', { at: ago(13 * MIN), evidence: 'exec' })] })
    expect(stepLine(exec, NOW)).toEqual({ step: 'jfx', text: 'in step jfx 13m', progress: 'exit-code-only', detail: 'no progress reported, exit code only' })

    const units = node('p', 'gate', {
      kind: 'test-run-gate', status: 'running',
      steps: [step('unit', 'running', {
        at: ago(5 * MIN),
        units: ['a', 'b', 'c'].map((name, i) => ({ name, runId: `r${i}`, suite: name, state: i === 2 ? 'running' : 'passed', exitCode: null, at: null })),
      })],
    })
    expect(stepLine(units, NOW)?.detail).toBe('units 2 of 3 finished')
    expect(stepLine(units, NOW)?.progress).toBe('units')
  })

  it("a card on the Agents page is the plan store's own node status", () => {
    const status = node('p', 'n', { stance: 'moving' })
    const statuses = { p: plan('p', [status]) }
    const board = agentBoard(roster([session('s', { claims: [claim('p', 'n', { sessionId: 's' })] })], [claim('p', 'u')]), [], statuses, NOW)

    expect(board.working[0]!.cards[0]!.status).toBe(statuses.p.nodes[0])
    // Not in the store yet: no status of its own is made up; the page fetches the plan.
    expect(board.unlinkedClaims[0]!.status).toBeNull()
  })

  it("an older runner's running nodes are placed by their claims", () => {
    const board = agentBoard(
      roster([session('w-old', { claims: [claim('p', 'n', { sessionId: 'w-old' })] })]),
      [runner('p', { running: ['n'], workers: undefined })],
      { p: plan('p', [node('p', 'n')]) },
      NOW,
    )

    const placed = board.runners[0]!.cards[0]!
    expect(placed.node).toBe('n')
    expect(placed.strip.session).toBe('w-old')
    expect(placed.strip.olderRunner).toBe(true)
    expect(placed.strip.attempt).toBeNull()
    expect(board.working).toEqual([])
  })

  it('an ended session still holding a claim is never folded away while its lease holds', () => {
    const gone = session('gone-1', { state: 'stopped', stopCause: 'killed-mid-turn', claims: [claim('p', 'n', { sessionId: 'gone-1', health: 'orphaned' })] })
    const board = agentBoard(roster([gone, session('quit', { state: 'stopped' })]), [], { p: plan('p', [node('p', 'n')]) }, NOW)

    expect(board.working.map((r) => r.session.sessionId)).toEqual(['gone-1'])
    expect(board.working[0]!.goneHolding).toBe(true)
    expect(board.ended.map((r) => r.session.sessionId)).toEqual(['quit'])
    // Gone, so the way back into its context is offered.
    expect(board.working[0]!.cards[0]!.strip.resume?.command).toBe('cd /code/gone-1 && claude --resume gone-1')
  })

  it('puts the rows worth a look first, then the most recently active', () => {
    const statuses = { p: plan('p', [node('p', 'a'), node('p', 'b', { stance: 'you' }), node('p', 'c')]) }
    const board = agentBoard(
      roster([
        session('fresh', { activeAt: ago(5_000), claims: [claim('p', 'a', { sessionId: 'fresh' })] }),
        session('needs-you', { activeAt: ago(30 * MIN), claims: [claim('p', 'b', { sessionId: 'needs-you' })] }),
        session('older', { activeAt: ago(2 * MIN), claims: [claim('p', 'c', { sessionId: 'older' })] }),
      ]),
      [],
      statuses,
      NOW,
    )
    expect(board.working.map((r) => r.session.sessionId)).toEqual(['needs-you', 'fresh', 'older'])
  })

  it('groups runner rows by plan, then by the plan’s repository order', () => {
    const statuses = { net11: plan('net11', [], { repositoryOrder: ['JasperFx/jasperfx', 'JasperFx/marten', 'JasperFx/wolverine'] }) }
    const board = agentBoard(roster([]), [
      runner('net11', { runnerId: 'w', repository: 'JasperFx/wolverine' }),
      runner('alpha', { runnerId: 'a' }),
      runner('net11', { runnerId: 'j', repository: 'jasperfx/JasperFx' }),
      runner('net11', { runnerId: 'm', repository: 'JasperFx/marten' }),
    ], statuses, NOW)

    expect(board.runners.map((r) => r.runner.runnerId)).toEqual(['a', 'j', 'm', 'w'])
  })

  it("lists a runner's nodes waiting on a person as lines, never as cards", () => {
    const board = agentBoard(roster([]), [
      runner('p', {
        workers: [worker('n')],
        callouts: [
          { kind: 'give-up', node: 'perf', detail: 'gave up after 2 attempts', at: ago(0) },
          { kind: 'question', node: 'deps', detail: 'which version?', at: ago(0) },
          { kind: 'go-ahead', node: 'later', detail: 'needs a go-ahead', at: ago(0) },
          { kind: 'fix', node: 'n', detail: 'its own worker', at: ago(0) },
        ],
      }),
    ], {}, NOW)

    expect(board.runners[0]!.cards.map((c) => c.node)).toEqual(['n'])
    expect(board.runners[0]!.waiting.map((w) => `${w.icon} ${w.kind} ${w.node}`)).toEqual(['✋ give-up perf', '? question deps'])
  })

  it('offers restart only on a connected runner’s own worker', () => {
    const statuses = { p: plan('p', [node('p', 'n'), node('p', 'm')]) }
    const roster1 = roster([session('s', { claims: [claim('p', 'm', { sessionId: 's' })] })])
    const connected = agentBoard(roster1, [runner('p', { workers: [worker('n')] })], statuses, NOW)
    expect(connected.runners[0]!.cards[0]!.strip.restart).toBe(true)
    expect(connected.working[0]!.cards[0]!.strip.restart).toBe(false)

    const gone = agentBoard(roster1, [runner('p', { connected: false, state: 'gone', workers: [] })], statuses, NOW)
    expect(gone.runners[0]!.cards).toEqual([])
    expect(gone.runners[0]!.canPause).toBe(false)
    expect(gone.runners[0]!.state).toBe('gone')
  })

  it('says what the runner is doing with a worker in its own words', () => {
    const board = agentBoard(
      roster([session('w', { activeAt: ago(20_000) })]),
      [runner('p', { workers: [worker('n', { session: 'w', kind: 'rebase', fixAttempt: 1, maxFixAttempts: 2, log: '/logs/n.log' })] })],
      { p: plan('p', [node('p', 'n')]) },
      NOW,
    )
    const strip = board.runners[0]!.cards[0]!.strip
    expect([strip.kind, strip.attempt, strip.model, strip.running, strip.active, strip.log]).toEqual(['rebase 1/2', 'attempt 1/2', 'sonnet', '41m', 'active 20s ago', '/logs/n.log'])
    expect(strip.resume).toBeNull()
  })
})

describe('quietWords', () => {
  it('a quiet agent is labelled, never given a new health state', () => {
    const quiet = session('q', { state: 'running', activeAt: ago(47 * MIN), claims: [claim('p', 'n', { sessionId: 'q', health: 'held' })] })
    const board = agentBoard(roster([quiet]), [], { p: plan('p', [node('p', 'n', { claimHealth: 'held' })]) }, NOW)

    expect(board.working[0]!.quiet).toBe('quiet 47m')
    expect(board.working[0]!.cards[0]!.strip.quiet).toBe('quiet 47m')
    expect(board.working[0]!.cards[0]!.claim!.health).toBe('held')
    expect(board.working[0]!.cards[0]!.attention).toBe(false)
    // Nine minutes is not quiet, and a session that ended is gone, not quiet.
    expect(quietWords(session('x', { activeAt: ago(9 * MIN) }), NOW)).toBeNull()
    expect(quietWords(session('y', { state: 'stopped', activeAt: ago(60 * MIN) }), NOW)).toBeNull()
    // An idle session holding nothing already says it is not working: no "quiet 74h" on every forgotten terminal.
    const forgotten = agentBoard(roster([session('z', { state: 'idle', activeAt: ago(74 * 60 * MIN) })]), [], {}, NOW)
    expect(forgotten.idle[0]!.quiet).toBeNull()
  })
})

describe('lead rows', () => {
  it('a lead whose declaration lapsed while its session lives says so', () => {
    const declaration = { agent: 'lead', host: 'mbp', repository: null, intent: 'lead net11', activity: null, declaredAt: ago(60 * MIN), lastReportedAt: ago(30 * MIN), expiresAt: ago(20 * MIN), live: false }
    const statuses = { net11: plan('net11', [], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(60 * MIN), live: true, state: 'running' } }) }
    const board = agentBoard(roster([session('lead-1', { declaration })]), [], statuses, NOW)
    expect(board.leads[0]!.lapsed).toBe(true)
    expect(board.leads[0]!.attention).toBe(true)

    const renewed = agentBoard(roster([session('lead-1', { declaration: { ...declaration, live: true } })]), [], statuses, NOW)
    expect(renewed.leads[0]!.lapsed).toBe(false)
  })

  it('counts the questions with the lead, the oldest one’s age and the escalated ones, and the plan’s needs', () => {
    const question = (id: string, askedAt: string, extra = {}) => ({ id, text: id, options: [], agent: 'w', session: null, askedAt, needs: 'agent' as const, ...extra })
    const statuses = {
      net11: plan('net11', [
        node('net11', 'a', { question: question('q1', ago(14 * MIN)), questionRoute: 'lead' }),
        node('net11', 'b', { question: question('q2', ago(3 * MIN)), questionRoute: 'lead' }),
        node('net11', 'c', { question: question('q3', ago(3 * MIN), { needs: 'person', escalatedBy: 'net11-lead' }), questionRoute: 'person' }),
      ], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(60 * MIN), live: true, state: 'running' },
        needs: { stalled: true, headline: 'Nothing is running. To continue:', actions: [{ kind: 'start-runner', title: 'Start a runner', count: 4, items: [] }, { kind: 'bump', title: 'Bump a package', count: 3, items: [] }] },
      }),
    }
    const [lead] = agentBoard(roster([session('lead-1')]), [], statuses, NOW).leads
    expect(lead!.plans[0]).toMatchObject({ withLead: 2, oldest: '14m', escalated: 1, toPerson: 0, needs: '7 need you', stalled: true, live: true })
  })

  it('a gone lead reads as gone, and the questions that were its own as a person’s', () => {
    const question = { id: 'q1', text: 'which?', options: [], agent: 'w', session: null, askedAt: ago(5 * MIN), needs: 'agent' as const }
    const statuses = {
      net11: plan('net11', [node('net11', 'a', { question, questionRoute: 'person' })], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(60 * MIN), live: false, state: 'stopped' },
      }),
    }
    const [lead] = agentBoard(roster([session('lead-1', { state: 'stopped' })]), [], statuses, NOW).leads
    expect(lead!.gone).toBe(true)
    expect(lead!.plans[0]).toMatchObject({ withLead: 0, toPerson: 1 })
  })
})

describe('missingPlans', () => {
  it('names every claimed or runner plan whose status the store does not hold', () => {
    expect(missingPlans(
      roster([session('s', { claims: [claim('b', 'n')] })], [claim('c', 'u')]),
      [runner('a'), runner('d')],
      { d: plan('d', []) },
    )).toEqual(['a', 'b', 'c'])
  })
})
