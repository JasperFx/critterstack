import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import PlanBandHeader from '../PlanBandHeader.vue'
import type { PlanRunnerRow, RunnerStartPreview } from '@/lib/planRunners'
import type { SessionLimit } from '@/stores/plans-store'

/** stoat#245: Start a runner for one repository from its band, and Release a hold where the band says who holds it. */
const noRunner: PlanRunnerRow = {
  repository: 'JasperFx/wolverine', state: 'no-runner', detail: '2 ready here, and no runner', ready: 2, awaitingGoAhead: 0, working: [], runner: null,
}

function preview(overrides: Partial<RunnerStartPreview> = {}): RunnerStartPreview {
  return {
    plan: 'net11', repository: 'JasperFx/wolverine',
    settings: { checkout: '/code/wolverine', launcher: 'claude', parallel: 3, agentArgs: '--dangerously-skip-permissions', source: 'repository' },
    arguments: [], command: '/tools/stoat run-plan net11 /code/wolverine --watch --url http://localhost:5526 --parallel 3 --launcher claude --agent-args --dangerously-skip-permissions',
    refusals: [], launchers: ['claude', 'codex', 'gemini'], latest: null, ...overrides,
  }
}

function render(props: { row?: PlanRunnerRow; limit?: SessionLimit | null } = {}) {
  return mount(PlanBandHeader, {
    props: {
      plan: 'net11', repository: 'JasperFx/wolverine', row: props.row ?? noRunner, runner: null, done: 1, total: 4, ready: 2,
      approvals: { approvable: [], approved: [] }, limit: props.limit ?? null, borrowedOnly: false,
    },
    global: { stubs: { teleport: true } },
  })
}

type Call = { url: string; init?: RequestInit }

function stubFetch(answer: (url: string, init?: RequestInit) => { status: number; body: unknown }): Call[] {
  const calls: Call[] = []
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
    calls.push({ url, init })
    const { status, body } = answer(url, init)
    return Promise.resolve({ ok: status < 300, status, json: () => Promise.resolve(body) } as Response)
  })
  return calls
}

describe('PlanBandHeader', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('asks nothing of the server until a person presses Start', () => {
    const calls = stubFetch(() => ({ status: 200, body: preview() }))
    const band = render()

    expect(band.get('[data-test="row-launch"]').text()).toBe('Start…')
    expect(calls).toEqual([])
  })

  it('shows exactly the command it will run, then starts it with the page’s own header', async () => {
    const calls = stubFetch((url, init) => init?.method === 'POST'
      ? { status: 202, body: { preview: preview({ latest: { launchId: 'l', pid: 4242, log: '/l.log', command: 'x', by: 'jeremy', startedAt: '', lines: ['Running plan'], registered: false, exited: false } }) } }
      : { status: 200, body: preview() })
    const band = render()

    await band.get('[data-test="row-launch"]').trigger('click')
    await flushPromises()

    expect(band.get('[data-test="start-command"]').text()).toContain('run-plan net11 /code/wolverine --watch')
    expect((band.get('[data-test="start-checkout"]').element as unknown as { value: string }).value).toBe('/code/wolverine')

    await band.get('[data-test="start-confirm"]').trigger('click')
    await flushPromises()

    const post = calls.find((c) => c.init?.method === 'POST')!
    expect(post.url).toBe('/api/plans/net11/runner-start')
    expect((post.init!.headers as Record<string, string>)['X-Stoat-Person']).toBe('1')
    expect(band.get('[data-test="start-log"]').text()).toBe('Running plan')
    expect(band.get('[data-test="band-starting"]').text()).toBe('starting (pid 4242): Running plan')
  })

  it('never offers to start a runner the server would refuse, and says why', async () => {
    stubFetch(() => ({ status: 200, body: preview({ refusals: ['.stoat-stop is present in /code/wolverine: a runner started there would stop on its first poll'] }) }))
    const band = render()

    await band.get('[data-test="row-launch"]').trigger('click')
    await flushPromises()

    expect(band.get('[data-test="start-refusals"]').text()).toContain('.stoat-stop is present in /code/wolverine')
    expect(band.get('[data-test="start-confirm"]').attributes('disabled')).toBeDefined()
  })

  it('says who holds the repository and since when, and releases it', async () => {
    const calls = stubFetch(() => ({ status: 200, body: {} }))
    const at = new Date()
    at.setHours(9, 5, 0, 0)
    const band = render({
      limit: { scope: 'JasperFx/wolverine', limit: 0, inUse: 1, by: 'jeremy', at: at.toISOString(), previous: 2, full: true, sentence: 'Held: JasperFx/wolverine is on hold, set by jeremy' },
    })

    expect(band.get('[data-test="band-held"]').text()).toBe('held by jeremy since 09:05')
    expect(band.find('[data-test="row-hold"]').exists()).toBe(false)

    await band.get('[data-test="row-release"]').trigger('click')
    await flushPromises()

    expect(calls[0]!.url).toBe('/api/plans/limits')
    expect(JSON.parse(calls[0]!.init!.body as string)).toMatchObject({ repository: 'JasperFx/wolverine', release: true })
  })
})
