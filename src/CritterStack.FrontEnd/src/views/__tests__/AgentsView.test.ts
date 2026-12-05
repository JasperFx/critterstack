import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { useChatStore } from '@/stores/chat-store'
import AgentsView from '../AgentsView.vue'
import { drawn, untipped } from './indicators'

/**
 * The agent roster over GET /api/agents (issue #11): the live sessions and what each holds with
 * its claim health, the ended ones folded away and ejectable per viewer, the claims no session
 * correlates, and the worktrees worth a look. The payload is the roster's wire shape
 * (AgentRoster.For); what is pinned is what the screen does with it.
 */
enableAutoUnmount(afterEach)

const routerLinkStub = { template: '<a class="router-link" :data-to="JSON.stringify(to)"><slot /></a>', props: ['to'] }

function claim(plan: string, node: string, overrides: Record<string, unknown> = {}) {
  return {
    plan, node, agent: 'claude', claimedAt: '2026-10-14T09:00:00Z', expiresAt: '2026-10-14T09:30:00Z', note: null,
    health: 'held', reason: null, sessionId: 'sess-running-0001', link: 'session', steps: null, run: null, ...overrides,
  }
}

function session(sessionId: string, overrides: Record<string, unknown> = {}) {
  return {
    sessionId, name: null, cwd: '/Users/me/code/critterstack', project: 'critterstack', branch: 'main', pid: 4242, state: 'running',
    stopCause: null, startedAt: '2026-10-14T08:00:00Z', lastActivityAt: '2026-10-14T09:10:00Z', claims: [],
    provenance: 'observed', repository: 'JasperFx/critterstack', declaration: null, ...overrides,
  }
}

function step(id: string, state: string) {
  return { id, title: id, state, note: null, exitCode: null, gate: null, evidence: null, startedAt: null, updatedAt: null, stalled: false }
}

let roster: unknown
let progressList: unknown[] = []
let summaries: unknown[]
let statuses: Record<string, unknown>
let reachable: boolean
let requests: string[]
let posts: { url: string; body: unknown }[]

/** Answers the page's reads by route, the way production does: the roster, the plans and each plan's status. */
function stubFetch() {
  requests = []
  posts = []
  vi.stubGlobal('fetch', (url: string, init?: { method?: string; body?: string }) => {
    requests.push(url)
    if (!reachable) return Promise.reject(new Error('offline'))
    const ok = (value: unknown) => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(value) } as Response)
    if (init?.method && init.method !== 'GET') {
      posts.push({ url, body: init.body ? JSON.parse(init.body) : null })
      return ok({})
    }
    if (url === '/api/agents') return ok(roster)
    if (url === '/api/plans') return ok(summaries)
    if (url === '/api/progress') return ok(progressList)
    const status = /^\/api\/plans\/([^/]+)\/status$/.exec(url)
    if (status && statuses[decodeURIComponent(status[1]!)]) return ok(statuses[decodeURIComponent(status[1]!)])
    return Promise.resolve({ ok: false, status: 404, json: () => Promise.resolve({}) } as Response)
  })
}

const zoomStub = { template: '<div class="zoom-stub" :data-slug="slug" :data-node="nodeId" />', props: ['slug', 'nodeId', 'open'] }

async function render() {
  const wrapper = mount(AgentsView, { global: { stubs: { RouterLink: routerLinkStub, NodeDetailDialog: zoomStub } } })
  await flushPromises()
  return wrapper
}

function agent(page: Awaited<ReturnType<typeof render>>, name: string) {
  const found = page.findAll('.bm-agent').find((a) => a.find('.bm-agent-name').text() === name)
  if (!found) throw new Error(`no agent named ${name}`)
  return found
}

describe('AgentsView', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    reachable = true
    summaries = []
    statuses = {}
    roster = {
      sessions: [
        session('sess-running-0001', {
          name: 'critterstack-build',
          claims: [
            claim('train', 'bump', {
              note: 'writing the specs',
              steps: [step('red', 'done'), step('green', 'running')],
              run: { runId: 'r1', suite: 'CritterStack.Specs', finished: true, exitCode: 1, passed: 9, failed: 1, verdict: 'failed' },
            }),
            claim('train', 'docs', { health: 'stalled', reason: 'its session has been idle for 25 minutes' }),
          ],
        }),
        session('sess-waiting-0002', { name: null, state: 'awaiting-input', repository: null, project: 'pkg-table', branch: null }),
        session('decl-remote-0003', {
          name: 'codex-on-buildbox', pid: 0, cwd: '/srv/code/marten', provenance: 'declared', repository: 'JasperFx/marten',
          declaration: {
            agent: 'codex', host: 'buildbox', repository: 'JasperFx/marten', intent: 'fix marten#3300', activity: 'running the gate',
            declaredAt: '2026-10-14T09:00:00Z', lastReportedAt: '2026-10-14T09:08:00Z', expiresAt: '2026-10-14T09:18:00Z', live: true,
          },
        }),
        session('sess-gone-000004', { name: 'old-run', state: 'stopped', stopCause: 'killed-mid-turn' }),
        session('sess-quit-000005', { name: 'quit-run', state: 'stopped', stopCause: 'user-exited' }),
      ],
      trees: [
        { tree: '/Users/me/code/critterstack', project: 'critterstack', owners: ['sess-running-0001', 'sess-other'], released: [], contested: true, needsCleanup: false },
        { tree: '/Users/me/code/critterstack/.claude/worktrees/agent-9', project: 'critterstack', owners: [], released: [], contested: false, needsCleanup: true },
        { tree: '/Users/me/code/bobcat', project: 'bobcat', owners: ['sess-x'], released: [], contested: false, needsCleanup: false },
      ],
      unlinkedClaims: [claim('jasperfx', 'publish-core', { agent: 'gemini', health: 'unlinked', sessionId: null, note: 'packing' })],
    }
    progressList = []
    stubFetch()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
    localStorage.clear()
  })

  it('shows a session’s latest Bobcat runs under it, a running one with its live bar (critterstack#17)', async () => {
    const r = (runId: string, verdict: string, link: string, progress: unknown = null) => ({
      run: { runId, suite: `Suite ${runId}`, branch: 'main', verdict, failed: verdict === 'failed' ? 2 : null, startedAt: '2026-10-14T09:05:00Z', finishedAt: null },
      link, progress, tag: 'train/bump', href: `/runs/${runId}`,
    })
    ;(roster as { runs?: unknown }).runs = {
      'sess-running-0001': [r('r-live', 'running', 'session', { runId: 'r-live', done: 30, total: 120, inFlight: 2, stalled: 0, longest: null }), r('r-red', 'failed', 'claim')],
    }
    const page = await render()

    const runs = agent(page, 'critterstack-build').findAll('[data-testid="session-run"]')
    expect(runs).toHaveLength(2)
    expect(runs[0]!.find('a').attributes('href')).toBe('/runs/r-live')
    expect(runs[0]!.text()).not.toContain('started by this session')
    expect(runs[0]!.findComponent({ name: 'GateProgressBar' }).exists()).toBe(true)
    expect(runs[1]!.text()).toContain('2 failed')
    expect(runs[1]!.findComponent({ name: 'GateProgressBar' }).exists()).toBe(false)
    expect(agent(page, 'sess-waiting…').find('[data-testid="session-run"]').exists()).toBe(false)
  })

  it('folds a live session idle for more than a day into a quiet group, stripes the rows and names each run’s framework (critterstack#50)', async () => {
    const ago = (ms: number) => new Date(Date.now() - ms).toISOString()
    const sessions = (roster as { sessions: Record<string, unknown>[] }).sessions
    sessions.push(
      session('sess-stale-000006', { name: 'stale-desk', state: 'idle', lastActivityAt: ago(36 * 24 * 3600_000) }),
      session('sess-fresh-000007', { name: 'fresh-desk', state: 'idle', lastActivityAt: ago(5 * 60_000) }),
    )
    ;(roster as { runs?: unknown }).runs = {
      'sess-running-0001': [
        { run: { runId: 'a', suite: 'CritterStack.ProjectedSpecs', branch: 'main', verdict: 'passed', failed: null, startedAt: null, finishedAt: null, framework: 'net10.0' }, link: 'session', href: '/runs/a' },
        { run: { runId: 'b', suite: 'CritterStack.ProjectedSpecs', branch: 'main', verdict: 'passed', failed: null, startedAt: null, finishedAt: null, framework: 'net11.0' }, link: 'session', href: '/runs/b' },
      ],
    }
    const page = await render()

    const quiet = page.find('[data-testid="quiet-sessions"]')
    expect(quiet.find('[data-testid="quiet-toggle"]').text()).toContain('▸ 1 quiet session')
    expect(page.findAll('.bm-agent').some((a) => a.find('.bm-agent-name').text() === 'stale-desk')).toBe(false)
    expect(agent(page, 'fresh-desk').exists()).toBe(true)

    await quiet.find('[data-testid="quiet-toggle"]').trigger('click')
    expect(agent(page, 'stale-desk').classes()).toContain('is-quiet')
    expect(agent(page, 'stale-desk').text()).toContain('active 36 days ago')

    // Striped within each group, under its heading (critterstack#65).
    for (const section of page.findAll('[data-testid^="section-"]').filter((x) => x.find('h3').exists())) {
      const rows = section.findAll('[data-testid="session-row"]')
      expect(rows.map((r) => r.classes().includes('is-zebra'))).toEqual(rows.map((_, i) => i % 2 === 1))
    }
    expect(page.text()).not.toContain('no plan work')

    const runs = agent(page, 'critterstack-build').findAll('[data-testid="session-run"]')
    expect(runs.map((r) => r.find('[data-testid="run-framework"]').text())).toEqual(['net10.0', 'net11.0'])
    expect(runs.map((r) => r.find('a').attributes('href'))).toEqual(['/runs/a', '/runs/b'])
  })

  it('shows a session’s progress under it: the line, the bar and the running step’s count (critterstack#51)', async () => {
    progressList = [{
      v: 1, id: 'pg', name: 'PushGate', state: 'running', session: 'sess-running-0001', plan: null, node: null, repository: null, by: 'push-gate.sh',
      startedAt: '2026-10-14T09:00:00Z', reportedAt: '2026-10-14T09:05:00Z', finishedAt: null, message: null, stalled: false,
      counts: { total: 3, done: 1, running: 1, failed: 0, skipped: 0, queued: 1 }, current: ['explorer'],
      steps: [{ id: 'explorer', title: 'EventStoreExplorerTests', state: 'running', done: 37, total: 120 }],
    }]
    const page = await render()

    const strip = agent(page, 'critterstack-build').find('[data-testid="session-progress"]')
    expect(strip.find('[data-testid="progress-line"]').text()).toBe('PushGate 1/3 · EventStoreExplorerTests 37/120')
    expect(strip.findAll('.bm-progress-segment').map((s) => s.attributes('data-segment'))).toEqual(['done', 'running', 'queued'])
    expect(strip.find('[data-testid="progress-inner"]').exists()).toBe(true)
    expect(agent(page, 'sess-waiting…').find('[data-testid="session-progress"]').exists()).toBe(false)
  })

  it('lists the live sessions — running, idle or waiting on a prompt — and folds the ended ones away', async () => {
    const page = await render()

    const live = page.findAll('.bm-agent:not(.is-ended)')
    expect(live.map((a) => a.attributes('data-state'))).toEqual(['running', 'awaiting-input', 'running'])
    expect(page.find('.bm-agent.is-ended').exists()).toBe(false)
    expect(page.find('.bm-ended-toggle').text()).toBe('▸ 2 ended sessions')
  })

  it('names a session, links it, and places it by repository, branch, folder, pid and short id', async () => {
    const page = await render()

    const build = agent(page, 'critterstack-build')
    expect(linkTarget(build.find('.bm-agent-name'))).toEqual({ name: 'agent', params: { sessionId: 'sess-running-0001' } })
    expect(build.find('.bm-agent-project').text()).toBe('JasperFx/critterstack')
    expect(build.find('.bm-agent-branch').text()).toBe('main')
    // Where it runs is the name's tooltip, not a line of its own (critterstack#50).
    expect(build.find('.bm-agent-cwd').exists()).toBe(false)
    expect(build.find('[data-testid="session-name"]').element.closest('[data-tip]')!.getAttribute('data-tip')).toBe('/Users/me/code/critterstack · pid 4242 · sess-running…')

    // No name: the short id stands in. No git remote: the folder name, and the tooltip says so.
    const waiting = agent(page, 'sess-waiting…')
    expect(waiting.find('.bm-agent-project').text()).toBe('pkg-table')
    expect(waiting.find('.bm-agent-project').attributes('title')).toContain('no git remote could be read')
    expect(waiting.find('.bm-agent-branch').exists()).toBe(false)
  })

  it('shows each claim with its health, the reason behind it, the agent’s note, its run and its steps', async () => {
    const page = await render()

    const claims = agent(page, 'critterstack-build').findAll('.bm-agent-claim')
    expect(claims.map((c) => c.find('.bm-agent-claim-node').text())).toEqual(['train/bump', 'train/docs'])
    expect(linkTarget(claims[0].find('.bm-agent-claim-node'))).toEqual({ name: 'plan', params: { slug: 'train' } })

    expect(claims[0].find('.bm-claim-health').classes()).toContain('is-held')
    expect(claims[0].text()).toContain('writing the specs')
    expect(claims[0].find('[data-testid="claim-run"]').text()).toBe('run failed')
    expect(claims[0].find('[data-testid="steps-summary"]').text()).toContain('1 of 2 steps done')

    const stalled = claims[1].find('.bm-claim-health')
    expect(stalled.text()).toBe('stalled')
    expect(stalled.classes()).toContain('is-stalled')
    expect(stalled.element.closest('[data-tip]')!.getAttribute('data-tip')).toContain('its session has been idle for 25 minutes')
    expect(claims[1].find('[data-testid="claim-steps"]').exists()).toBe(false)
  })

  it('reads a declared agent by its host, never by a pid this box could not probe, and quotes its activity', async () => {
    const page = await render()

    const remote = agent(page, 'codex-on-buildbox')
    expect(remote.find('[data-testid="declared-badge"]').text()).toBe('declared · buildbox')
    expect(remote.find('.bm-agent-name').element.closest('[data-tip]')!.getAttribute('data-tip')).toBe('/srv/code/marten · on buildbox · decl-remote-…')
    expect(remote.find('[data-tip]').attributes('data-tip')).not.toContain('pid')
    expect(remote.find('[data-testid="declared-activity"]').text()).toBe('“running the gate”')
    expect(agent(page, 'critterstack-build').find('[data-testid="declared-badge"]').exists()).toBe(false)
  })

  it('shows the ended sessions with how each stopped once unfolded', async () => {
    const page = await render()

    await page.find('.bm-ended-toggle').trigger('click')

    expect(page.find('.bm-ended-toggle').text()).toBe('▾ 2 ended sessions')
    const ended = page.findAll('.bm-agent.is-ended')
    expect(ended.map((a) => a.find('.bm-agent-stop').text())).toEqual(['killed-mid-turn', 'user-exited'])
  })

  it('ejects an ended session from this viewer’s roster only, remembers it, and restores it', async () => {
    const page = await render()
    await page.find('.bm-ended-toggle').trigger('click')

    await agent(page, 'old-run').find('.bm-agent-eject').trigger('click')

    expect(page.findAll('.bm-agent.is-ended').map((a) => a.find('.bm-agent-name').text())).toEqual(['quit-run'])
    expect(page.find('.bm-dismissed-note').text()).toContain('1 session hidden on this device.')
    expect(JSON.parse(localStorage.getItem('critterstack.dismissedAgents')!)).toEqual(['sess-gone-000004'])
    // Per viewer: nothing is asked of the server, which only observes.
    expect(posts).toEqual([])

    await page.find('.bm-dismissed-note .bm-link-button').trigger('click')

    expect(page.findAll('.bm-agent.is-ended')).toHaveLength(2)
    expect(page.find('.bm-dismissed-note').exists()).toBe(false)
    expect(localStorage.getItem('critterstack.dismissedAgents')).toBeNull()
  })

  it('offers no eject on a live session', async () => {
    const page = await render()
    expect(page.findAll('.bm-agent:not(.is-ended) .bm-agent-eject')).toHaveLength(0)
  })

  it('keeps a session ejected earlier hidden when the roster loads', async () => {
    localStorage.setItem('critterstack.dismissedAgents', JSON.stringify(['sess-gone-000004', 'sess-quit-000005']))
    const page = await render()

    expect(page.find('.bm-ended-toggle').exists()).toBe(false)
    expect(page.find('.bm-dismissed-note').text()).toContain('2 sessions hidden on this device.')
  })

  it('lists the claims no session on this box correlates, by the agent’s own name', async () => {
    const page = await render()

    const section = page.findAll('.bm-agent-section').find((s) => s.text().includes('Claims with no correlated session'))!
    const row = section.find('.bm-agent-claim')
    expect(row.find('.bm-agent-claim-node').text()).toBe('jasperfx/publish-core')
    expect(row.text()).toContain('gemini')
    expect(row.text()).toContain('packing')
  })

  it('gives each group of live sessions a heading with its count, and each row its time once (critterstack#65)', async () => {
    const page = await render()
    const sections = page.findAll('[data-testid^="section-"]').filter((x) => x.find('h3').exists())
    expect(sections.length).toBeGreaterThan(0)
    for (const section of sections) {
      expect(['Holding claims', 'Live, holding nothing'].some((t) => section.find('h3').text().startsWith(t))).toBe(true)
      expect(section.find('[data-testid="section-count"]').text()).toBe(String(section.findAll('[data-testid="session-row"]').length))
    }
    const row = page.findAll('[data-testid="session-row"]').find((r) => r.find('[data-testid="session-active"]').exists())!
    expect(row.find('.bm-agent-when').exists()).toBe(false)
    expect(row.find('[data-testid="session-active"]').element.parentElement!.getAttribute('data-tip')).toMatch(/\d/)
  })

  it('says under a row what the agent last said, text only, with the whole line in its tip (critterstack#66)', async () => {
    ;((roster as { sessions: Record<string, unknown>[] }).sessions)[0]!.lastSaid = { text: '<b>Batch 8</b> is pushed (8a33dcc..27c3e56).', at: new Date().toISOString() }
    const page = await render()
    const said = agent(page, 'critterstack-build').find('[data-testid="last-said"]')
    expect(said.text()).toMatch(/^said .+: <b>Batch 8<\/b> is pushed/)
    expect(said.find('b').exists()).toBe(false)
    expect(said.attributes('title')).toBe('<b>Batch 8</b> is pushed (8a33dcc..27c3e56).')
  })

  it('says it is loading until the roster answers, never that no session was observed (critterstack#74)', async () => {
    let answer: (value: Response) => void = () => {}
    vi.stubGlobal('fetch', (url: string) => url === '/api/agents'
      ? new Promise<Response>((resolve) => (answer = resolve))
      : Promise.resolve({ ok: true, json: () => Promise.resolve([]) } as Response))
    const page = mount(AgentsView, { global: { stubs: { RouterLink: routerLinkStub, NodeDetailDialog: zoomStub } } })
    await flushPromises()
    expect(page.find('[data-testid="page-loading"]').exists()).toBe(true)
    expect(page.text()).not.toContain('No agent sessions observed')

    answer({ ok: true, json: () => Promise.resolve({ sessions: [], trees: [], unlinkedClaims: [] }) } as Response)
    await flushPromises()
    expect(page.find('[data-testid="page-loading"]').exists()).toBe(false)
    expect(page.text()).toContain('No agent sessions observed')
  })

  it('gives every status indicator a tip (critterstack#68)', async () => {
    const page = await render()
    const indicators = ['.bm-agent-state', '.bm-claim-health', '.bm-agent-quiet', '.bm-agent-gone-holding', '.bm-agent-provenance',
      '.bm-agent-run-verdict', '.bm-step-evidence', '.bm-step-glyph', '.bm-step-stalled', '.bm-strip-quiet', '.bm-lead-glyph', '.bm-agent-stop']
    expect(drawn(page, indicators)).toBeGreaterThan(0)
    expect(untipped(page, indicators)).toEqual([])
  })

  it('flags a contested worktree and one left to clean up, and no healthy tree', async () => {
    const page = await render()

    const section = page.findAll('.bm-agent-section').find((s) => s.text().includes('Worktrees needing a look'))!
    const rows = section.findAll('.bm-agent-claim')
    expect(rows).toHaveLength(2)
    expect(rows[0].find('.bm-claim-health').text()).toBe('contested')
    // Each session by its name, linked to its page (critterstack#65); one the roster does not list keeps its short id.
    expect(rows[0].find('[data-testid="tree-owners"]').text()).toBe('critterstack-build, sess-other')
    expect(rows[1].find('.bm-claim-health').text()).toBe('needs cleanup')
    expect(rows[1].text()).toContain('/Users/me/code/critterstack/.claude/worktrees/agent-9')
    expect(section.text()).not.toContain('/Users/me/code/bobcat')
  })

  it('says when nothing is active, and how many ended sessions are below', async () => {
    roster = {
      sessions: [session('sess-gone-000004', { state: 'stopped', stopCause: 'ended-idle' })],
      trees: [],
      unlinkedClaims: [],
    }
    const page = await render()

    expect(page.find('.bm-none-active').text()).toBe('No active sessions right now — 1 ended below.')
    expect(page.find('.bm-ended-toggle').text()).toBe('▸ 1 ended session')
    expect(page.findAll('.bm-agent-section')).toHaveLength(1)
  })

  it('says no session is observed when the roster is empty', async () => {
    roster = { sessions: [], trees: [], unlinkedClaims: [] }
    const page = await render()

    expect(page.text()).toContain('No agent sessions observed on this box')
    expect(page.find('.bm-agent').exists()).toBe(false)
  })

  it('shows the empty roster, not an error, when critterstack cannot be reached', async () => {
    reachable = false
    const page = await render()

    expect(page.text()).toContain('No agent sessions observed on this box')
  })

  it('polls the roster, so a session that starts shows up without a reload', async () => {
    vi.useFakeTimers()
    roster = { sessions: [], trees: [], unlinkedClaims: [] }
    const page = await render()

    roster = { sessions: [session('sess-new-000009', { name: 'late-arrival' })], trees: [], unlinkedClaims: [] }
    await vi.advanceTimersByTimeAsync(10_000)
    await flushPromises()

    expect(requests.filter((url) => url === '/api/agents')).toHaveLength(2)
    expect(page.find('.bm-agent-name').text()).toBe('late-arrival')
  })
})

function linkTarget(link: { attributes: (name: string) => string | undefined }) {
  return JSON.parse(link.attributes('data-to') ?? 'null')
}

/** #246: the board's lead rows and cards, over the plans store's own statuses. */
describe('AgentsView, the board', () => {
  const NOW = Date.now()
  const ago = (ms: number) => new Date(NOW - ms).toISOString()

  function nodeStatus(plan: string, id: string, overrides: Record<string, unknown> = {}) {
    return {
      id, kind: 'issue', title: `Title of ${id}`, status: 'open', ready: false, ref: null, detail: null, observedTitle: null,
      assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null, claimedBy: null, note: null,
      claimHealth: null, claimHealthReason: null, claimSession: null, plan, color: '#0ea5e9', unblocks: 0, unblocksPlans: [], ...overrides,
    }
  }

  function planStatus(slug: string, nodes: unknown[], overrides: Record<string, unknown> = {}) {
    return { slug, title: `The ${slug} plan`, color: '#0ea5e9', nodes, ready: [], borrowed: [], ...overrides }
  }

  function planSummary(slug: string) {
    return { slug, title: `The ${slug} plan`, color: '#0ea5e9', source: 'store', sourcePath: null, valid: true, nodes: 1, errors: [], loadedAt: ago(0) }
  }

  beforeEach(() => {
    setActivePinia(createPinia())
    reachable = true
    summaries = []
    statuses = {}
    roster = { sessions: [], trees: [], unlinkedClaims: [] }
    stubFetch()
  })

  afterEach(() => {
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
    localStorage.clear()
  })

  it('the Agents page has its cards even when no plan page was opened first', async () => {
    roster = {
      sessions: [
        session('worker-1', { name: 'worker', activeAt: ago(20_000), claims: [claim('net11', 'marten-tfm', { sessionId: 'worker-1' })] }),
        session('person-1', { name: 'person' }),
      ],
      trees: [],
      unlinkedClaims: [],
    }
    summaries = [planSummary('net11')]
    statuses = { net11: planStatus('net11', [nodeStatus('net11', 'marten-tfm', { title: 'Marten on net10;net11', status: 'pr-open', claimedBy: 'claude', claimSession: 'worker-1', claimHealth: 'held' })]) }

    const page = await render()

    expect(requests).toContain('/api/plans/net11/status')
    const card = page.get('.bm-agent-card')
    expect(card.get('.bm-node-title').text()).toBe('Marten on net10;net11')
    expect(card.get('.bm-node-status').text()).toBe('pr-open')
    expect(card.get('[data-testid="strip-active"]').text()).toMatch(/^active \d+s ago$/)
    expect(page.findAll('.bm-agent').map((a) => a.find('.bm-agent-name').text())).toEqual(['worker', 'person'])
  })

  it('opens a card’s node in place, and its question in the chat', async () => {
    roster = { sessions: [session('s-1', { claims: [claim('p', 'n', { sessionId: 's-1' })] })], trees: [], unlinkedClaims: [] }
    const question = { id: 'q1', text: 'Which schema?', options: [], agent: 'claude', session: 's-1', askedAt: ago(60_000) }
    statuses = { p: planStatus('p', [nodeStatus('p', 'n', { claimedBy: 'claude', claimSession: 's-1', question, questionRoute: 'person' })]) }
    const page = await render()

    await page.get('.bm-agent-card .bm-node-title').trigger('click')
    expect(page.get('.zoom-stub').attributes()).toMatchObject({ 'data-slug': 'p', 'data-node': 'n' })

    await page.get('.bm-agent-card .bm-node-question').trigger('click')
    expect(useChatStore().target).toEqual({ plan: 'p', node: 'n' })
  })

  it('a gone lead reads as gone and its questions as routed to a person', async () => {
    roster = { sessions: [session('lead-1', { name: 'net11-lead', state: 'stopped', stopCause: 'killed-mid-turn' })], trees: [], unlinkedClaims: [] }
    const question = { id: 'q1', text: 'which?', options: [], agent: 'w', session: null, askedAt: ago(5 * 60_000), needs: 'agent' }
    summaries = [planSummary('net11')]
    statuses = {
      net11: planStatus('net11', [nodeStatus('net11', 'a', { question, questionRoute: 'person' })], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(3_600_000), live: false, state: 'stopped' },
      }),
    }
    const page = await render()

    const lead = page.get('[data-testid="leads"] .bm-lead')
    expect(lead.get('[data-testid="lead-state"]').text()).toBe('gone')
    expect(lead.text()).toContain('lead of')
    expect(lead.text()).toContain('The net11 plan')
    expect(lead.get('[data-testid="lead-plan"]').text()).toContain('routed to a person: 1')
    // A lead is its own row, never a second one among the ended sessions.
    expect(page.find('.bm-ended-toggle').exists()).toBe(false)
  })

  // lead rows and quiet agents.
  describe('lead rows and quiet agents', () => {
    const declaration = (live: boolean) => ({
      agent: 'net11-lead', host: 'mbp', repository: null, intent: 'lead net11', activity: null, declaredAt: ago(3_600_000),
      lastReportedAt: ago(1_800_000), expiresAt: live ? ago(-600_000) : ago(1_200_000), live,
    })

    function leadPlan(extra: Record<string, unknown> = {}) {
      const question = (id: string, askedAt: string, more = {}) => ({ id, text: id, options: [], agent: 'w', session: null, askedAt, needs: 'agent', ...more })
      return planStatus('net11', [
        nodeStatus('net11', 'a', { question: question('q1', ago(14 * 60_000)), questionRoute: 'lead' }),
        nodeStatus('net11', 'b', { question: question('q2', ago(2 * 60_000)), questionRoute: 'lead' }),
        nodeStatus('net11', 'c', { question: question('q3', ago(60_000), { needs: 'person', escalatedBy: 'net11-lead' }), questionRoute: 'person' }),
      ], {
        lead: { session: 'lead-1', agent: 'net11-lead', since: ago(3_600_000), live: true, state: 'running' },
        needs: { stalled: true, headline: 'Nothing is running. To continue:', actions: [{ kind: 'go-ahead', title: 'Give a go-ahead', count: 4, items: [] }, { kind: 'bump', title: 'Bump a package', count: 3, items: [] }] },
        ...extra,
      })
    }

    it('a lead whose declaration lapsed while its session lives says so', async () => {
      roster = { sessions: [session('lead-1', { name: 'net11-lead', activeAt: ago(30_000), declaration: declaration(false) })], trees: [], unlinkedClaims: [] }
      summaries = [planSummary('net11')]
      statuses = { net11: leadPlan() }
      const page = await render()

      const lead = page.get('[data-testid="leads"] .bm-lead')
      expect(lead.get('[data-testid="lead-lapsed"]').text()).toBe('declaration lapsed: report_activity will be refused')
      expect(lead.get('[data-testid="lead-state"]').text()).toBe('running')
    })

    it('says nothing about a declaration a live lead keeps renewing', async () => {
      roster = { sessions: [session('lead-1', { name: 'net11-lead', activeAt: ago(30_000), declaration: declaration(true) })], trees: [], unlinkedClaims: [] }
      summaries = [planSummary('net11')]
      statuses = { net11: leadPlan() }
      const page = await render()

      expect(page.find('[data-testid="lead-lapsed"]').exists()).toBe(false)
    })

    it('counts the questions with the lead and the oldest one’s age, the escalated ones, and the plan’s needs', async () => {
      roster = { sessions: [session('lead-1', { name: 'net11-lead', activeAt: ago(30_000) })], trees: [], unlinkedClaims: [] }
      summaries = [planSummary('net11')]
      statuses = { net11: leadPlan() }
      const page = await render()

      const line = page.get('[data-testid="lead-plan"]')
      expect(line.get('[data-testid="lead-questions"]').text()).toBe('questions with the lead: 2 (oldest 14m)')
      expect(line.get('[data-testid="lead-escalated"]').text()).toBe('· escalated to a person: 1')
      expect(line.get('[data-testid="lead-needs"]').text()).toBe('· plan: 7 need you, nothing running')
    })

    it('a quiet agent is labelled, never given a new health state', async () => {
      roster = {
        sessions: [session('s-1', { name: 'busy', activeAt: ago(47 * 60_000), claims: [claim('p', 'n', { sessionId: 's-1', health: 'held' })] })],
        trees: [],
        unlinkedClaims: [],
      }
      statuses = { p: planStatus('p', [nodeStatus('p', 'n', { claimedBy: 'claude', claimSession: 's-1', claimHealth: 'held' })]) }
      const page = await render()

      const row = page.get('.bm-agent')
      expect(row.attributes('data-state')).toBe('running')
      expect(row.get('[data-testid="session-quiet"]').text()).toBe('quiet 47m')
      expect(row.get('[data-testid="strip-quiet"]').text()).toBe('quiet 47m')
      // The card's health is the probe's: no stalled badge, no new state.
      expect(row.find('.bm-agent-card .bm-claim-health').exists()).toBe(false)
      expect(row.get('.bm-agent-card').attributes('data-status')).toBe('open')
    })

    it('offers no resume command for any session: critterstack starts none (critterstack#42)', async () => {
      roster = {
        sessions: [
          session('idle-1', { name: 'idle', state: 'idle', claims: [claim('p', 'n', { sessionId: 'idle-1', health: 'stalled' })] }),
          session('gone-1', { name: 'gone', state: 'stopped', stopCause: 'killed-mid-turn', cwd: '/code/wt/m', claims: [claim('p', 'm', { sessionId: 'gone-1', health: 'orphaned' })] }),
        ],
        trees: [],
        unlinkedClaims: [],
      }
      statuses = {
        p: planStatus('p', [
          nodeStatus('p', 'n', { claimedBy: 'claude', claimSession: 'idle-1', claimHealth: 'stalled', claimHealthReason: 'the session holding this claim is idle' }),
          nodeStatus('p', 'm', { claimedBy: 'claude', claimSession: 'gone-1', claimHealth: 'orphaned', claimHealthReason: 'the session holding this claim died with work in flight' }),
        ]),
      }
      const page = await render()

      const idle = agent(page, 'idle')
      expect(idle.get('.bm-agent-card .bm-claim-health').text()).toBe('stalled')
      expect(idle.find('[data-testid="strip-resume"]').exists()).toBe(false)

      // Gone and still holding: lifted out of the folded list, with no command to start it again.
      const gone = agent(page, 'gone')
      expect(gone.classes()).not.toContain('is-ended')
      expect(gone.get('[data-testid="gone-holding"]').text()).toBe('gone, still holding')
      expect(gone.find('[data-testid="strip-resume"]').exists()).toBe(false)
      expect(page.find('.bm-ended-toggle').exists()).toBe(false)
    })
  })

})
