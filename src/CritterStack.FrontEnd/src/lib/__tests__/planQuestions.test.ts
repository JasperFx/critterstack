import { describe, expect, it } from 'vitest'
import { answerQuestion, clearLead, leadLabel, questionPrompt, questionTitle } from '@/lib/planQuestions'

/** A person answers what an agent asked from inside its run. */
describe('plan questions', () => {
  it('posts the answer to the question it answers, saying who', async () => {
    const calls: { url: string; body: unknown }[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, body: JSON.parse(String(init!.body)) })
      return new Response('{}', { status: 200 })
    }

    expect(await answerQuestion('outbox', 'pass-safety', 'q1', '15 minutes', 'jeremy', send as typeof fetch)).toEqual({ ok: true })
    expect(calls).toEqual([{ url: '/api/plans/outbox/nodes/pass-safety/questions/q1/answer', body: { answer: '15 minutes', by: 'jeremy' } }])
  })

  it('says why an answer was refused', async () => {
    const send = async () => new Response(JSON.stringify({ errors: ['the claim it was asked under is gone, and the question with it'] }), { status: 409 })
    expect(await answerQuestion('outbox', 'x', 'q1', 'a', 'jeremy', send as typeof fetch))
      .toEqual({ ok: false, reason: 'the claim it was asked under is gone, and the question with it' })
  })

  it('shows the agent\'s options under its question', () => {
    const question = { id: 'q1', text: 'Which default?', options: ['5 minutes', '15 minutes'], agent: 'claude', session: null, askedAt: 'x' }
    expect(questionPrompt(question)).toBe('Which default?\n\nOptions: 5 minutes · 15 minutes')
    expect(questionPrompt({ ...question, options: [] })).toBe('Which default?')
  })

  /** The plan's lead agent, and where a question waits. */
  it('says on the card when a question is with the lead, and who handed one on to the person', () => {
    const question = { id: 'q1', text: 'Retry?', options: [], agent: 'claude', session: null, askedAt: 'x' }
    expect(questionTitle(question, 'lead')).toContain("With the plan's lead agent; you can still answer it.")
    expect(questionTitle({ ...question, escalatedBy: 'lead', escalationReason: 'it changes the API' }, 'person'))
      .toBe('claude asks: Retry?\n\nHanded to you by lead: it changes the API')
    expect(questionTitle(question, 'person')).toBe('claude asks: Retry?')
  })

  it('names a lead whose session is gone as gone', () => {
    const lead = { session: 's', agent: 'lead', since: 'x', live: true, state: 'running' }
    expect(leadLabel(lead)).toBe('lead: lead')
    expect(leadLabel({ ...lead, live: false })).toBe('lead: lead (gone)')
  })

  it('clears the lead as the person at the page', async () => {
    const calls: { url: string; method?: string; person?: string }[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method, person: (init?.headers as Record<string, string> | undefined)?.['X-CritterStack-Person'] })
      return new Response('{}', { status: 200 })
    }
    expect(await clearLead('outbox', 'jeremy', send as typeof fetch)).toEqual({ ok: true })
    // A person's decision, so it carries the page's person header (critterstack#91).
    expect(calls).toEqual([{ url: '/api/plans/outbox/lead?by=jeremy', method: 'DELETE', person: 'critterstack' }])
  })
})
