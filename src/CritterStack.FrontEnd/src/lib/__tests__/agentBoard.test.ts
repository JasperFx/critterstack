import { describe, expect, it } from 'vitest'
import { agentBoard, durationWords, missingPlans, quietWords, stepLine, type AgentRoster, type RosterClaim, type RosterSession } from '../agentBoard'
import type { GateStepView, NodeStatus, PlanStatus } from '@/stores/plans-store'

/**
 * The Agents page's rows, pure: every live agent once, each card the plans store's own node status. The tests are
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

function roster(sessions: RosterSession[], unlinkedClaims: RosterClaim[] = []): AgentRoster {
  return { sessions, trees: [], unlinkedClaims }
}

function step(id: string, state: string, overrides: Partial<GateStepView> = {}): GateStepView {
  return { id, title: null, run: null, state, exitCode: null, at: null, ...overrides }
}

function allSessionIds(board: ReturnType<typeof agentBoard>): string[] {
  return [
    ...board.leads.map((l) => l.sessionId),
    ...[...board.working, ...board.idle, ...board.ended].map((r) => r.session.sessionId),
  ].filter((x): x is string => !!x)
}

describe('agentBoard', () => {
  it('every session is listed exactly once', () => {
    const statuses = {
      net11: plan('net11', [node('net11', 'marten-tfm'), node('net11', 'marten-gate')], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(170 * MIN), live: true, state: 'running' },
      }),
    }
    const board = agentBoard(
      roster([
        session('w-1', { claims: [claim('net11', 'marten-tfm', { sessionId: 'w-1' })] }),
        session('lead-1', { claims: [claim('net11', 'marten-gate', { sessionId: 'lead-1' })] }),
        session('person', {}),
      ]),
      statuses,
      NOW,
    )

    expect(board.leads.map((l) => l.sessionId)).toEqual(['lead-1'])
    expect(board.working.map((r) => r.session.sessionId)).toEqual(['w-1'])
    expect(board.idle.map((r) => r.session.sessionId)).toEqual(['person'])
    const ids = allSessionIds(board)
    expect(ids.sort()).toEqual(['lead-1', 'person', 'w-1'])
    expect(new Set(ids).size).toBe(ids.length)
  })

  it('a lead holding claims is one row, with its cards', () => {
    const tfm = node('net11', 'docs')
    const statuses = {
      net11: plan('net11', [tfm], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(170 * MIN), live: true, state: 'running' } }),
      other: plan('other', [], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(10 * MIN), live: true, state: 'running' } }),
    }
    const board = agentBoard(roster([session('lead-1', { claims: [claim('net11', 'docs', { sessionId: 'lead-1' })] })]), statuses, NOW)

    expect(board.leads).toHaveLength(1)
    expect(board.leads[0]!.plans.map((p) => p.plan)).toEqual(['net11', 'other'])
    expect(board.leads[0]!.cards.map((c) => c.node)).toEqual(['docs'])
    expect(board.leads[0]!.cards[0]!.status).toBe(tfm)
    expect(board.working).toEqual([])
    expect(board.idle).toEqual([])
  })

  it('a session with no claim never renders an empty card', () => {
    const board = agentBoard(roster([session('quiet-one'), session('done-one', { state: 'stopped', stopCause: 'exited' })]), {}, NOW)

    expect(board.idle.map((r) => r.session.sessionId)).toEqual(['quiet-one'])
    expect(board.idle[0]!.cards).toEqual([])
    expect(board.ended[0]!.cards).toEqual([])
    expect(board.working).toEqual([])
  })

  it("a running step's time is counted from the step's start, never the claim's", () => {
    const gate = node('p', 'gate', {
      kind: 'test-run-gate', status: 'running',
      steps: [step('build', 'passed', { at: ago(150 * MIN) }), step('http', 'running', { at: ago(134 * MIN), runId: 'run-1' })],
    })
    const board = agentBoard(
      roster([session('s', { claims: [claim('p', 'gate', { sessionId: 's', claimedAt: ago(151 * MIN) })] })]), { p: plan('p', [gate]) },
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
    const board = agentBoard(roster([session('s', { claims: [claim('p', 'n', { sessionId: 's' })] })], [claim('p', 'u')]), statuses, NOW)

    expect(board.working[0]!.cards[0]!.status).toBe(statuses.p.nodes[0])
    // Not in the store yet: no status of its own is made up; the page fetches the plan.
    expect(board.unlinkedClaims[0]!.status).toBeNull()
  })

  it('an ended session still holding a claim is never folded away while its lease holds', () => {
    const gone = session('gone-1', { state: 'stopped', stopCause: 'killed-mid-turn', claims: [claim('p', 'n', { sessionId: 'gone-1', health: 'orphaned' })] })
    const board = agentBoard(roster([gone, session('quit', { state: 'stopped' })]), { p: plan('p', [node('p', 'n')]) }, NOW)

    expect(board.working.map((r) => r.session.sessionId)).toEqual(['gone-1'])
    expect(board.working[0]!.goneHolding).toBe(true)
    expect(board.ended.map((r) => r.session.sessionId)).toEqual(['quit'])
  })

  it('puts the rows worth a look first, then the most recently active', () => {
    const statuses = { p: plan('p', [node('p', 'a'), node('p', 'b', { stance: 'you' }), node('p', 'c')]) }
    const board = agentBoard(
      roster([
        session('fresh', { activeAt: ago(5_000), claims: [claim('p', 'a', { sessionId: 'fresh' })] }),
        session('needs-you', { activeAt: ago(30 * MIN), claims: [claim('p', 'b', { sessionId: 'needs-you' })] }),
        session('older', { activeAt: ago(2 * MIN), claims: [claim('p', 'c', { sessionId: 'older' })] }),
      ]), statuses,
      NOW,
    )
    expect(board.working.map((r) => r.session.sessionId)).toEqual(['needs-you', 'fresh', 'older'])
  })

})

describe('durationWords', () => {
  it('says hours and minutes under a day and days past it (critterstack#50)', () => {
    expect(durationWords(23 * 3600_000 + 59 * 60_000)).toBe('23h 59m')
    expect(durationWords(24 * 3600_000)).toBe('1 day')
    expect(durationWords(874 * 3600_000 + 19 * 60_000)).toBe('36 days')
  })
})

describe('quietWords', () => {
  it('a quiet agent is labelled, never given a new health state', () => {
    const quiet = session('q', { state: 'running', activeAt: ago(47 * MIN), claims: [claim('p', 'n', { sessionId: 'q', health: 'held' })] })
    const board = agentBoard(roster([quiet]), { p: plan('p', [node('p', 'n', { claimHealth: 'held' })]) }, NOW)

    expect(board.working[0]!.quiet).toBe('quiet 47m')
    expect(board.working[0]!.cards[0]!.strip.quiet).toBe('quiet 47m')
    expect(board.working[0]!.cards[0]!.claim!.health).toBe('held')
    expect(board.working[0]!.cards[0]!.attention).toBe(false)
    // Nine minutes is not quiet, and a session that ended is gone, not quiet.
    expect(quietWords(session('x', { activeAt: ago(9 * MIN) }), NOW)).toBeNull()
    expect(quietWords(session('y', { state: 'stopped', activeAt: ago(60 * MIN) }), NOW)).toBeNull()
    // An idle session holding nothing already says it is not working: no "quiet 74h" on every forgotten terminal.
    const forgotten = agentBoard(roster([session('z', { state: 'idle', activeAt: ago(74 * 60 * MIN) })]), {}, NOW)
    expect(forgotten.quiet[0]!.quiet).toBeNull()
    expect(forgotten.quiet[0]!.active).toBe('active 3 days ago')
  })

  it('folds a live session holding nothing and idle for more than a day, never one waiting on a prompt or at work (critterstack#50)', () => {
    const board = agentBoard(roster([
      session('stale', { state: 'idle', activeAt: ago(25 * 60 * MIN) }),
      session('fresh', { state: 'idle', activeAt: ago(60 * MIN) }),
      session('asking', { state: 'awaiting-input', activeAt: ago(48 * 60 * MIN) }),
    ]), {}, NOW)

    expect(board.quiet.map((r) => r.session.sessionId)).toEqual(['stale'])
    expect(board.idle.map((r) => r.session.sessionId).sort()).toEqual(['asking', 'fresh'])
  })
})

describe('lead rows', () => {
  it('a lead whose declaration lapsed while its session lives says so', () => {
    const declaration = { agent: 'lead', host: 'mbp', repository: null, intent: 'lead net11', activity: null, declaredAt: ago(60 * MIN), lastReportedAt: ago(30 * MIN), expiresAt: ago(20 * MIN), live: false }
    const statuses = { net11: plan('net11', [], { lead: { session: 'lead-1', agent: 'net11-lead', since: ago(60 * MIN), live: true, state: 'running' } }) }
    const board = agentBoard(roster([session('lead-1', { declaration })]), statuses, NOW)
    expect(board.leads[0]!.lapsed).toBe(true)
    expect(board.leads[0]!.attention).toBe(true)

    const renewed = agentBoard(roster([session('lead-1', { declaration: { ...declaration, live: true } })]), statuses, NOW)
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
        needs: { stalled: true, headline: 'Nothing is running. To continue:', actions: [{ kind: 'go-ahead', title: 'Give a go-ahead', count: 4, items: [] }, { kind: 'bump', title: 'Bump a package', count: 3, items: [] }] },
      }),
    }
    const [lead] = agentBoard(roster([session('lead-1')]), statuses, NOW).leads
    expect(lead!.plans[0]).toMatchObject({ withLead: 2, oldest: '14m', escalated: 1, toPerson: 0, needs: '7 need you', stalled: true, live: true })
  })

  it('a gone lead reads as gone, and the questions that were its own as a person’s', () => {
    const question = { id: 'q1', text: 'which?', options: [], agent: 'w', session: null, askedAt: ago(5 * MIN), needs: 'agent' as const }
    const statuses = {
      net11: plan('net11', [node('net11', 'a', { question, questionRoute: 'person' })], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(60 * MIN), live: false, state: 'stopped' },
      }),
    }
    const [lead] = agentBoard(roster([session('lead-1', { state: 'stopped' })]), statuses, NOW).leads
    expect(lead!.gone).toBe(true)
    expect(lead!.plans[0]).toMatchObject({ withLead: 0, toPerson: 1 })
  })
})

describe('missingPlans', () => {
  it('names every claimed plan whose status the store does not hold', () => {
    expect(missingPlans(
      roster([session('s', { claims: [claim('b', 'n')] }), session('t', { claims: [claim('d', 'm')] })], [claim('c', 'u')]),
      { d: plan('d', []) },
    )).toEqual(['b', 'c'])
  })
})
