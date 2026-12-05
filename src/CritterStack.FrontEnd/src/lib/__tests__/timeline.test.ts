import { describe, expect, it } from 'vitest'
import { agentWords, filterTimeline, foldTimeline, loadTimeline, stripeTip, timelineChoices, timelinePlans, type TimelineLine } from '@/lib/timeline'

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
    expect(choices).toEqual({ agents: ['net11-lead'], repositories: ['JasperFx/wolverine'] })
  })

  it('filters a plan by the plans a line is tied to, its own plan standing in on an older server (critterstack#76)', () => {
    const lines = [line(), line({ plan: null, node: null, plans: ['net11', 'docs'] }), line({ plan: null, node: null, plans: null }), line({ plan: 'docs', plans: ['docs'] })]
    expect(filterTimeline(lines, { agent: null, repository: null, plan: 'net11', kind: null })).toEqual([lines[0], lines[1]])
    expect(filterTimeline(lines, { agent: null, repository: null, plan: 'docs', kind: null })).toEqual([lines[1], lines[3]])
  })

  it('offers every valid plan by title with its colour, and names the plan and the node on the stripe (critterstack#76)', () => {
    const plans = timelinePlans([
      { slug: 'net11', title: 'Train', color: '#da6109', valid: true },
      { slug: 'bad', title: 'Bad', color: '#000000', valid: false },
      { slug: 'docs', title: 'Docs', color: '#3b82f6', valid: true },
    ])
    expect(plans).toEqual([{ slug: 'docs', title: 'Docs', color: '#3b82f6' }, { slug: 'net11', title: 'Train', color: '#da6109' }])
    expect(stripeTip(line(), plans)).toBe('Train: node tfm')
    expect(stripeTip(line({ plan: null, node: null, plans: ['docs'] }), plans)).toBe('Docs: its agent works this plan')
    expect(stripeTip(line({ plan: null, node: null, plans: ['docs', 'net11'] }), plans)).toBe('Plans its agent works: Docs, Train')
  })

  it('reads nothing but a list', async () => {
    const answer = (body: unknown) => (() => Promise.resolve({ ok: true, json: () => Promise.resolve(body) } as Response)) as unknown as typeof fetch
    expect(await loadTimeline(answer([line()]))).toHaveLength(1)
    expect(await loadTimeline(answer({}))).toBeNull()
  })
})

describe('the Timeline folds a session’s runs (critterstack#67)', () => {
  const run = (suite: string, tone: string, overrides: Partial<TimelineLine> = {}) =>
    line({ kind: 'run', provenance: 'observed', summary: `${suite} ${tone}`, suite, tone, session: 's-1', agent: 'CritterWatch Work', repository: 'JasperFx/critterwatch', run: suite, ...overrides })

  it('folds runs that follow one another in one session and repository, naming what failed', () => {
    const rows = foldTimeline([run('Core', 'passed'), run('McpTests', 'failed'), run('Http', 'passed'), line({ kind: 'claim', summary: 'claimed' }), run('Alone', 'passed')])
    expect(rows.map((x) => x.folded)).toEqual([true, false, false])
    const folded = rows[0]!
    if (!folded.folded) throw new Error('expected a fold')
    expect(folded.summary).toBe('ran 3 suites: 2 passed, McpTests failed')
    expect(folded.tone).toBe('failed')
    expect(folded.runs).toHaveLength(3)
  })

  it('keeps a running run, and a run from another session, on a line of its own', () => {
    const rows = foldTimeline([run('Core', 'running'), run('Http', 'passed'), run('Docs', 'passed', { session: 's-2' })])
    expect(rows.every((x) => !x.folded)).toBe(true)
  })

  it('says unknown session for a session critterstack never saw', () => {
    expect(agentWords({ agent: null, session: 'd31c6a07' })).toBe('unknown session')
    expect(agentWords({ agent: 'net11-lead', session: 's-1' })).toBe('net11-lead')
    expect(agentWords({ agent: null, session: null })).toBeNull()
  })
})
