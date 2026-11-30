import { describe, expect, it } from 'vitest'
import {
  fetchRunnerStart,
  holdLine,
  PERSON_HEADER,
  runnerStartQuery,
  startLine,
  startRunner,
  startStillComingUp,
  type RunnerStartView,
} from '../planRunners'

/** stoat#245: a person's Start on a repository's band launches its runner on the server's machine. */
function view(overrides: Partial<RunnerStartView> = {}): RunnerStartView {
  return {
    launchId: 'l1', pid: 4242, log: '/home/.stoat/runners/net11-JasperFx-wolverine-20261112-093005.log', command: 'stoat run-plan …',
    by: 'jeremy', startedAt: '2026-11-12T09:30:05Z', lines: [], registered: false, exited: false, ...overrides,
  }
}

describe('runner start', () => {
  it('asks the preview for only what the person changed, so the rest is the repository’s', () => {
    expect(runnerStartQuery('JasperFx/wolverine')).toBe('repository=JasperFx%2Fwolverine')
    expect(runnerStartQuery('JasperFx/wolverine', { checkout: ' /code/wolverine ', launcher: '', parallel: 4, agentArgs: '' }))
      .toBe('repository=JasperFx%2Fwolverine&checkout=%2Fcode%2Fwolverine&parallel=4&agentArgs=')
  })

  it('sends the page’s own header with a Start, which no other web page can send', async () => {
    const sent: { url: string; init?: RequestInit }[] = []
    const fetchImpl = ((url: string, init?: RequestInit) => {
      sent.push({ url, init })
      return Promise.resolve({ ok: true, status: 202, json: () => Promise.resolve({ preview: { latest: view() } }) } as Response)
    }) as typeof fetch

    const answer = await startRunner('net11', 'JasperFx/wolverine',
      { checkout: '/code/wolverine', launcher: 'claude', parallel: 3, agentArgs: '--dangerously-skip-permissions' }, 'jeremy', fetchImpl)

    expect(answer).toEqual({ ok: true, started: view() })
    expect(sent[0]!.url).toBe('/api/plans/net11/runner-start')
    expect((sent[0]!.init!.headers as Record<string, string>)[PERSON_HEADER]).toBe('1')
    expect(JSON.parse(sent[0]!.init!.body as string)).toEqual({
      repository: 'JasperFx/wolverine', checkout: '/code/wolverine', launcher: 'claude', parallel: 3, agentArgs: '--dangerously-skip-permissions', by: 'jeremy',
    })
  })

  it('says every reason a Start was refused, as the server said it', async () => {
    const fetchImpl = (() => Promise.resolve({
      ok: false, status: 400, json: () => Promise.resolve({ errors: ['.stoat-stop is present in /code/wolverine', 'no launcher profile \'x\''] }),
    } as Response)) as typeof fetch

    expect(await startRunner('net11', 'JasperFx/wolverine', { checkout: '/code/wolverine', launcher: 'x', parallel: 1, agentArgs: '' }, 'jeremy', fetchImpl))
      .toEqual({ ok: false, reasons: ['.stoat-stop is present in /code/wolverine', 'no launcher profile \'x\''] })
    expect(await fetchRunnerStart('net11', 'JasperFx/wolverine', {}, (() => Promise.resolve({
      ok: false, status: 404, json: () => Promise.resolve({ errors: ['no active plan \'net11\''] }),
    } as Response)) as typeof fetch)).toEqual({ ok: false, reason: 'no active plan \'net11\'' })
  })

  it('follows a started runner until it registers or exits, saying its last line meanwhile', () => {
    expect(startStillComingUp(null)).toBe(false)
    expect(startStillComingUp(view())).toBe(true)
    expect(startStillComingUp(view({ registered: true }))).toBe(false)
    expect(startStillComingUp(view({ exited: true }))).toBe(false)

    expect(startLine(view({ lines: ['Running plan \'net11\'', '  registered as plan runner \'net11-ab12\'', ''] })))
      .toBe('starting (pid 4242): registered as plan runner \'net11-ab12\'')
    expect(startLine(view({ exited: true, lines: ['Not starting: runner \'x\' already works'] })))
      .toBe('the runner exited before it registered: Not starting: runner \'x\' already works')
    expect(startLine(view({ registered: true }))).toBeNull()
  })

  it('says who holds a repository and since when', () => {
    const at = new Date(2026, 10, 12, 9, 5)
    expect(holdLine({ by: 'jeremy', at: at.toISOString() }, new Date(2026, 10, 12, 11, 0))).toBe('held by jeremy since 09:05')
    expect(holdLine({ by: 'jeremy', at: at.toISOString() }, new Date(2026, 10, 13, 8, 0))).toBe('held by jeremy since 2026-11-12 09:05')
    expect(holdLine({ by: 'jeremy', at: 'whenever' })).toBe('held by jeremy')
  })
})
