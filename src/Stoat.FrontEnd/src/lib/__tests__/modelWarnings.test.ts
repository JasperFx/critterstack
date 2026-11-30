import { describe, expect, it } from 'vitest'
import {
  bySlice,
  dismissWarning,
  evidenceLine,
  forSlice,
  open,
  restoreWarning,
  sliceBadge,
  toolLabel,
  type ModelWarning,
  type ModelWarnings,
  type ModelWarningView,
} from '@/lib/modelWarnings'

/** stoat#91: what the Event Model tools could not decide, worked through on the Event Model page and a plan's slice cards. */
describe('model warnings', () => {
  const warning = (over: Partial<ModelWarning>): ModelWarning => ({
    key: 'k', tool: 'bobcat-import', kind: 'Callout', code: 'inferred-against', slice: 'RequestHomeCheck', message: 'm',
    path: null, fix: null, aggregates: [], events: [], examples: [], chapters: [], ...over,
  })
  const view = (over: Partial<ModelWarning>, dismissed = false): ModelWarningView => ({
    warning: warning(over), source: 'bobcat-import', reportedAt: 'x',
    dismissed: dismissed ? { key: over.key ?? 'k', source: 'bobcat-import', by: 'jeremy', at: 'x', reason: null } : null,
  })
  const warnings: ModelWarnings = {
    sources: [],
    warnings: [
      view({ key: 'a', code: 'stream-start-from-unimported-chapter', message: 'Starts the HomeCheck stream?' }),
      view({ key: 'b', code: 'inferred-against', message: 'Decides against HomeCheck.' }, true),
      view({ key: 'c', slice: '', code: 'app-program-not-public', message: 'No public Program.' }),
      view({ key: 'd', slice: 'ApproveAdoption', tool: 'wolverine-scaffold', kind: 'Warning', code: 'no-aggregate' }),
    ],
  }

  it('counts a dismissed warning as worked through', () => {
    expect(open(warnings).map((x) => x.warning.key)).toEqual(['a', 'c', 'd'])
  })

  it("lists a slice's warnings with the open ones first", () => {
    expect(forSlice(warnings, 'RequestHomeCheck').map((x) => x.warning.key)).toEqual(['a', 'b'])
    expect(forSlice(warnings, null)).toEqual([])
  })

  it('groups by slice, with the project last', () => {
    expect(bySlice(warnings.warnings).map((x) => x.slice)).toEqual(['ApproveAdoption', 'RequestHomeCheck', ''])
  })

  it("puts a badge only on a slice card with an open warning, saying what it is", () => {
    const badge = sliceBadge(warnings, 'RequestHomeCheck')
    expect(badge?.count).toBe(1)
    expect(badge?.title).toContain('stream-start-from-unimported-chapter: Starts the HomeCheck stream?')
    expect(sliceBadge(warnings, 'CreditWallet')).toBeNull()
  })

  it('says the evidence in a line, naming the chapter that was not imported', () => {
    expect(evidenceLine(warning({ events: ['ApplicationReviewed'], examples: ['Requesting a home check'], chapters: ['ShelterReviewsApplication'] })))
      .toBe("from ApplicationReviewed · example 'Requesting a home check' · chapter ShelterReviewsApplication (not imported)")
    expect(evidenceLine(warning({}))).toBeNull()
  })

  it('names the tools as a person runs them', () => {
    expect(toolLabel('wolverine-scaffold')).toBe('wolverine scaffold')
    expect(toolLabel('bobcat-import')).toBe('bobcat import-event-model')
  })

  it('dismisses as the person at the page, with why, and restores', async () => {
    const calls: { url: string; method?: string; body?: unknown }[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method, body: init?.body ? JSON.parse(String(init.body)) : undefined })
      return new Response('{}', { status: 200 })
    }
    expect(await dismissWarning('a', 'jeremy', 'the inference is right', send as typeof fetch)).toEqual({ ok: true })
    expect(await restoreWarning('a', send as typeof fetch)).toEqual({ ok: true })
    expect(calls).toEqual([
      { url: '/api/event-model-warnings/dismissals', method: 'POST', body: { key: 'a', by: 'jeremy', reason: 'the inference is right' } },
      { url: '/api/event-model-warnings/dismissals/a', method: 'DELETE', body: undefined },
    ])
  })

  it('says why a dismissal was refused', async () => {
    const send = async () => new Response(JSON.stringify({ errors: ['no reported warning'] }), { status: 409 })
    expect(await dismissWarning('z', 'jeremy', null, send as typeof fetch)).toEqual({ ok: false, reason: 'no reported warning' })
  })
})
