import { describe, expect, it } from 'vitest'
import { reasonsOf, refusalOf, refusalReasons } from '../refusal'

const problem = (body: unknown, status = 400) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/problem+json' } })

describe('the one error body (critterstack#90)', () => {
  it('reads the reasons from errors first', () => {
    expect(reasonsOf({ title: 'Bad Request', status: 400, detail: 'a; b', errors: ['a', 'b'] })).toEqual(['a', 'b'])
  })

  it('falls back to the detail, then the title, for a problem with no errors', () => {
    expect(reasonsOf({ title: 'Not Found', status: 404, detail: 'no plan' })).toEqual(['no plan'])
    expect(reasonsOf({ title: 'Not Found', status: 404 })).toEqual(['Not Found'])
    expect(reasonsOf(null)).toEqual([])
  })

  it('says the status when the body says nothing', async () => {
    expect(await refusalReasons(problem(undefined, 502))).toEqual(['HTTP 502'])
    expect(await refusalOf(problem({ errors: ['held by agent-a', 'try later'] }, 409))).toBe('held by agent-a try later')
    expect(await refusalOf(problem({ errors: ['one', 'two'] }), '; ')).toBe('one; two')
  })
})
