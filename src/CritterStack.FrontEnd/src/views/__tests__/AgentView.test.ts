import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import AgentView from '../AgentView.vue'
import { drawn, untipped } from './indicators'

/**
 * Issue #11 — the deep-link route. What is worth testing here is precisely what an INTERNAL
 * link can never produce: this view is opened by another application (Perch) with a session id
 * critterstack may or may not recognise, on a cold page with nothing fetched.
 */
const routerLinkStub = { template: '<a><slot /></a>', props: ['to'] }

function session(overrides: Record<string, unknown> = {}) {
  return {
    sessionId: 'abc-123',
    name: 'critterstack',
    cwd: '/Users/x/code/critterstack',
    tree: '/Users/x/code/critterstack',
    project: 'critterstack',
    branch: 'main',
    pid: 4242,
    version: '2.0.0',
    entrypoint: 'cli',
    state: 'running',
    stopCause: null,
    startedAt: '2026-09-21T10:00:00Z',
    lastActivityAt: '2026-09-21T10:05:00Z',
    observedAt: '2026-09-21T10:05:00Z',
    subAgents: [],
    claims: [],
    provenance: 'observed',
    declaration: null,
    ...overrides,
  }
}

function roster(trees: unknown[] = []) {
  return { sessions: [], trees, unlinkedClaims: [] }
}

/** Answers /api/agents/{id} and /api/agents independently, the way the component asks. */
function stubFetch(one: { status: number; body?: unknown }, board: unknown = roster(), runs: unknown[] = [], journal: unknown[] = []) {
  return vi.fn(async (url: string) => {
    if (url.endsWith('/journal')) {
      return { ok: journal.length > 0, status: journal.length > 0 ? 200 : 404, json: async () => ({ sessionId: 'abc-123', lines: journal }) } as unknown as Response
    }
    if (url.endsWith('/runs')) {
      return { ok: true, status: 200, json: async () => runs } as unknown as Response
    }
    if (url.startsWith('/api/agents/')) {
      return {
        ok: one.status === 200,
        status: one.status,
        json: async () => one.body,
      } as unknown as Response
    }
    return { ok: true, status: 200, json: async () => board } as unknown as Response
  })
}

function mountView(sessionId = 'abc-123') {
  return mount(AgentView, {
    props: { sessionId },
    global: {
      stubs: { 'router-link': routerLinkStub, 'el-empty': { template: '<div>{{ description }}</div>', props: ['description'] } },
    },
  })
}

describe('AgentView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.useFakeTimers()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  // — an agent on another box is on the roster because it declared itself.
  const declaration = {
    agent: 'codex',
    host: 'buildbox',
    repository: 'JasperFx/critterstack',
    intent: 'build ',
    activity: 'running the gate',
    declaredAt: '2026-09-21T10:00:00Z',
    lastReportedAt: '2026-09-21T10:04:00Z',
    expiresAt: '2026-09-21T10:14:00Z',
    live: true,
  }

  it('shows a declared agent by its host, never by a pid this box could not probe', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session({ provenance: 'declared', pid: 0, declaration }) }))

    const view = mountView()
    await flushPromises()

    expect(view.find('[data-testid="declared-on"]').text()).toBe('declared · on buildbox')
    expect(view.text()).not.toContain('pid 0')
    expect(view.find('[data-testid="declaration"]').text()).toContain('running the gate')
    expect(view.find('[data-testid="declaration"]').text()).toContain('build ')
  })

  it('labels a declaration on an observed session as the agent’s word, with the state still the box’s', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session({ declaration }) }))

    const view = mountView()
    await flushPromises()

    expect(view.text()).toContain('pid 4242')
    expect(view.find('[data-testid="declaration"]').text()).toContain("its state above is the box's, not the declaration's")
  })

  it('names the repository by its git remote, not by the folder the worktree sits in', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session({ project: 'pkg-table', repository: 'JasperFx/bobcat' }) }))

    const view = mountView()
    await flushPromises()

    expect(view.find('[data-testid="session-repository"]').text()).toBe('JasperFx/bobcat')
  })

  it('renders the session it was deep-linked to', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session() }))

    const view = mountView()
    await flushPromises()

    expect(view.text()).toContain('critterstack')
    expect(view.text()).toContain('abc-123')
    expect(view.text()).toContain('running')
  })

  /**
   * ⚠️ The case that only exists because the link comes from outside. A launcher can hold an id
   * for a session that ran on another machine, or one whose files have aged out of ~/.claude —
   * and the endpoint answers 404 rather than failing. Showing an empty page there reads as a
   * broken link; the view has to say which id it could not find.
   */
  it('says so plainly when the box has never observed that session', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 404 }))

    const view = mountView('never-seen')
    await flushPromises()

    expect(view.text()).toContain('No session with this id has been observed')
    expect(view.text()).toContain('never-seen')
  })

  /** A 404 is an answer; an unreachable host is not, and they must not read alike. */
  it('distinguishes an unreachable critterstack from an unknown session', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => { throw new Error('offline') }))

    const view = mountView()
    await flushPromises()

    expect(view.text()).toContain('Could not reach critterstack')
    expect(view.text()).not.toContain('has been observed')
  })

  /**
   * Tree ownership is a property of the roster, not of one session — "who else is in here"
   * cannot be answered by the session endpoint alone — so it is joined from /api/agents.
   */
  it('names the other live sessions when the tree is contested', async () => {
    vi.stubGlobal(
      'fetch',
      stubFetch(
        { status: 200, body: session() },
        roster([
          {
            tree: '/Users/x/code/critterstack',
            project: 'critterstack',
            owners: ['abc-123', 'other-session'],
            released: [],
            contested: true,
            needsCleanup: false,
          },
        ]),
      ),
    )

    const view = mountView()
    await flushPromises()

    expect(view.text()).toContain('Contested')
    expect(view.text()).toContain('other-session')
    // Not itself: the neighbour list is everyone else, or the count is a lie.
    expect(view.text()).toContain('1 other live session')
  })

  it('refetches when a launcher navigates straight to another session', async () => {
    const fetchSpy = stubFetch({ status: 200, body: session() })
    vi.stubGlobal('fetch', fetchSpy)

    const view = mountView()
    await flushPromises()
    fetchSpy.mockClear()

    await view.setProps({ sessionId: 'second-session' })
    await flushPromises()

    expect(fetchSpy).toHaveBeenCalledWith('/api/agents/second-session')
  })

  // — the agent's runs, each saying how it was tied to the agent.
  it('lists the runs tied to the agent, and says which link tied each one', async () => {
    const run = (runId: string, suite: string, verdict: string) =>
      ({ runId, suite, branch: 'main', verdict, failed: verdict === 'failed' ? 2 : null, startedAt: '2026-09-21T10:00:00Z', finishedAt: '2026-09-21T10:01:00Z' })
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session() }, roster(), [
      { run: run('r1', 'CritterStack.Specs', 'failed'), link: 'session' },
      { run: run('r2', 'Bobcat.Tests', 'passed'), link: 'inferred' },
    ]))

    const view = mountView()
    await flushPromises()

    const rows = view.find('[data-testid="runs"]').findAll('.bm-agent-run').map((r) => r.text())
    expect(rows[0]).toContain('CritterStack.Specs')
    expect(rows[0]).toContain('2 failed')
    // A run this session started says nothing about it (critterstack#65); one tied to it another way says how.
    expect(rows[0]).not.toContain('started by this session')
    expect(rows[1]).toContain('inferred from its checkout')
  })

  // — what the session did, and where each line came from.
  it('shows the journal oldest first, an external PR as a link out, and whose word each line is', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session() }, roster(), [], [
      { kind: 'started', at: '2026-10-02T10:00:00Z', title: 'started (resume)', detail: null, link: null, source: 'hook' },
      { kind: 'memory', at: '2026-10-02T10:05:00Z', title: 'Chose SSE', detail: 'decision', link: '/memories/chose-sse', source: 'memory' },
      { kind: 'pull-request', at: '2026-10-02T10:20:00Z', title: 'opened JasperFx/critterstack#86', detail: null, link: 'https://github.com/JasperFx/critterstack/pull/86', source: 'hook' },
    ]))

    const view = mountView()
    await flushPromises()

    const lines = view.find('[data-testid="journal"]').findAll('.bm-journal-line')
    expect(lines.map((l) => l.attributes('data-kind'))).toEqual(['started', 'memory', 'pull-request'])
    expect(lines[1].text()).toContain('it recorded this')
    expect(lines[2].find('a[target="_blank"]').attributes('href')).toBe('https://github.com/JasperFx/critterstack/pull/86')
  })

  it('shows no journal for a session nothing was recorded about', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session() }))
    const view = mountView()
    await flushPromises()
    expect(view.find('[data-testid="journal"]').exists()).toBe(false)
  })

  // its claims are the plan board's cards, over the plans store's own statuses, fetched when no plan page was opened.
  it('shows its claims as the plan board’s cards, with the worker strip', async () => {
    const claim = {
      plan: 'net11', node: 'marten-tfm', agent: 'claude', claimedAt: '2026-09-21T10:00:00Z', expiresAt: '2099-09-21T10:30:00Z',
      note: null, health: 'held', reason: null, sessionId: 'abc-123', link: 'session', steps: null, run: null,
    }
    const node = {
      id: 'marten-tfm', kind: 'issue', title: 'Marten on net10;net11', status: 'pr-open', ready: false, ref: null, detail: null,
      observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null,
      claimedBy: 'claude', note: null, claimHealth: 'held', claimHealthReason: null, claimSession: 'abc-123', plan: 'net11',
      color: '#0ea5e9', unblocks: 0, unblocksPlans: [],
    }
    const requested: string[] = []
    const inner = stubFetch({ status: 200, body: session({ claims: [claim] }) })
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      requested.push(url)
      if (url === '/api/plans/net11/status') {
        return { ok: true, status: 200, json: async () => ({ slug: 'net11', title: 'net11', color: '#0ea5e9', nodes: [node], ready: [], borrowed: [] }) } as unknown as Response
      }
      return inner(url)
    }))

    const view = mountView()
    await flushPromises()

    expect(requested).toContain('/api/plans/net11/status')
    const card = view.get('[data-testid="claim-cards"] .bm-agent-card')
    expect(card.get('.bm-node-title').text()).toBe('Marten on net10;net11')
    expect(card.get('[data-testid="worker-strip"]').text()).toContain('net11 / marten-tfm')
    // On its own page, the strip does not link back to it.
    expect(card.find('.bm-strip-session').exists()).toBe(false)
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    vi.stubGlobal('fetch', stubFetch({ status: 200, body: session({ provenance: 'declared', pid: 0, declaration }) }))
    const view = mountView()
    await flushPromises()
    const indicators = ['.bm-agent-state', '.bm-agent-stop', '.bm-agent-run-verdict', '.bm-step-evidence', '.bm-claim-health']
    expect(drawn(view, indicators)).toBeGreaterThan(0)
    expect(untipped(view, indicators)).toEqual([])
  })
})
