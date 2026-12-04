import { describe, expect, it } from 'vitest'
import { filterTimeline, loadTimeline, timelineChoices, type TimelineLine } from '@/lib/timeline'

/** The Timeline page's filters and reads (critterstack#52). */
function line(overrides: Partial<TimelineLine> = {}): TimelineLine {
  return {
    at: '2026-12-03T10:00:00Z', kind: 'claim', provenance: 'asserted', summary: 'claimed', session: 's-1', agent: 'net11-lead',
    repository: 'JasperFx/wolverine', plan: 'net11', node: 'tfm', link: null, tone: null, progress: null, run: null, ...overrides,
  }
}

describe('timeline', () => {
  it('filters by agent, repository (any case), plan and kind together', () => {
    const lines = [line(), line({ agent: 'other', kind: 'run' }), line({ repository: 'JasperFx/marten', plan: null, kind: 'journal' })]

    expect(filterTimeline(lines, { agent: 'net11-lead', repository: null, plan: null, kind: null })).toHaveLength(2)
    expect(filterTimeline(lines, { agent: null, repository: 'jasperfx/wolverine', plan: null, kind: null })).toHaveLength(2)
    expect(filterTimeline(lines, { agent: null, repository: null, plan: 'net11', kind: 'run' })).toHaveLength(1)
    expect(filterTimeline(lines, { agent: null, repository: null, plan: null, kind: null })).toHaveLength(3)
  })

  it('offers only what the lines name', () => {
    const choices = timelineChoices([line(), line({ agent: null, repository: null, plan: null })])
    expect(choices).toEqual({ agents: ['net11-lead'], repositories: ['JasperFx/wolverine'], plans: ['net11'] })
  })

  it('reads nothing but a list', async () => {
    const answer = (body: unknown) => (() => Promise.resolve({ ok: true, json: () => Promise.resolve(body) } as Response)) as unknown as typeof fetch
    expect(await loadTimeline(answer([line()]))).toHaveLength(1)
    expect(await loadTimeline(answer({}))).toBeNull()
  })
})
