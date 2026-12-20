import { describe, expect, it } from 'vitest'
import { acceptFinding, proposedFixId, rejectFinding, reviewLabel, signOffReview, type ReviewRecord } from '@/lib/reviews'

/** A person's decisions on a review's findings, and the card's word on a review. */
describe('reviews', () => {
  const capture = () => {
    const calls: { url: string; body: unknown }[] = []
    const people: (string | undefined)[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, body: init?.body ? JSON.parse(String(init.body)) : undefined })
      people.push((init?.headers as Record<string, string> | undefined)?.['X-CritterStack-Person'])
      return new Response('{}', { status: 200 })
    }
    return { calls, people, send: send as typeof fetch }
  }

  it('accepts with only the edits a person made, rejects with a reason, and signs off as the person', async () => {
    const { calls, people, send } = capture()

    await acceptFinding('outbox', 'review', 'f1', { id: 'inline-send', title: '', brief: '  ' }, 'jeremy', send)
    await acceptFinding('outbox', 'review', 'f2', { id: '', title: '', brief: '' }, 'jeremy', send)
    await rejectFinding('outbox', 'review', 'f3', 'taste', 'jeremy', send)
    await signOffReview('outbox', 'review', 'jeremy', send)

    expect(calls).toEqual([
      { url: '/api/plans/outbox/nodes/review/findings/f1/accept', body: { node: { id: 'inline-send' }, by: 'jeremy' } },
      { url: '/api/plans/outbox/nodes/review/findings/f2/accept', body: { node: null, by: 'jeremy' } },
      { url: '/api/plans/outbox/nodes/review/findings/f3/reject', body: { reason: 'taste', by: 'jeremy' } },
      { url: '/api/plans/outbox/nodes/review/review/sign-off?by=jeremy', body: undefined },
    ])
    // Every review decision is a person's, so each carries the page's person header (critterstack#91).
    expect(people).toEqual(['critterstack', 'critterstack', 'critterstack', 'critterstack'])
    expect(proposedFixId('review', 'f1')).toBe('review-f1')
  })

  it('says what a submitted review waits on, and nothing before it is submitted', () => {
    const finding = (decision: 'accepted' | 'rejected' | null) => ({
      id: 'f', title: 't', brief: 'b', severity: null, steps: null, decision, nodeId: null, reason: null, by: null,
    })
    const review = (findings: ReturnType<typeof finding>[], signedOffBy: string | null = null): ReviewRecord =>
      ({ submitted: true, agent: 'claude', summary: null, findings, signedOffBy })

    expect(reviewLabel(null)).toBeNull()
    expect(reviewLabel({ ...review([]), submitted: false })).toBeNull()
    expect(reviewLabel(review([finding(null), finding(null), finding('rejected')]))).toBe('2 findings to decide')
    expect(reviewLabel(review([]))).toBe('nothing found — sign off')
    expect(reviewLabel(review([], 'jeremy'))).toBe('found nothing')
    expect(reviewLabel(review([finding('accepted'), finding('rejected')]))).toBe('2 decided')
  })
})
