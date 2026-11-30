import { describe, expect, it } from 'vitest'
import { alertCount, alertItems, alertTarget, alertTone } from '@/lib/personAlerts'
import type { NeedsHumanItem, NeedsHumanReason } from '@/lib/needsHuman'

/** stoat#141: the top bar's "waiting on you", in the order a person should take it. */
const item = (reason: NeedsHumanReason, overrides: Partial<NeedsHumanItem> = {}): NeedsHumanItem => ({
  reason, key: `${reason}/${overrides.node ?? 'x'}`, title: reason, why: '', href: null,
  to: { name: 'plan', params: { slug: 'outbox' } }, plan: 'outbox', color: null, ...overrides,
})

describe('the alert', () => {
  it('puts questions first, then go-aheads and reviews, then the rest', () => {
    const sorted = alertItems([item('person'), item('review'), item('stalled'), item('go-ahead'), item('prompt'), item('question')])
    expect(sorted.map((x) => x.reason)).toEqual(['question', 'prompt', 'go-ahead', 'review', 'stalled', 'person'])
  })

  it('is urgent while an agent is stopped on a question or a prompt, and clear with nothing waiting', () => {
    expect(alertTone([item('question')])).toBe('urgent')
    expect(alertTone([item('prompt')])).toBe('urgent')
    expect(alertTone([item('review')])).toBe('waiting')
    expect(alertTone([])).toBe('clear')
  })

  it('opens a chat on a question about a node, and a page for everything else', () => {
    expect(alertTarget(item('question', { node: 'pass-safety' }))).toEqual({ kind: 'chat', plan: 'outbox', node: 'pass-safety' })
    expect(alertTarget(item('review', { node: 'pass-safety' }))).toEqual({ kind: 'route', to: { name: 'plan', params: { slug: 'outbox' } } })
    expect(alertTarget(item('review', { to: null, href: 'https://github.com/x/y/pull/1' }))).toEqual({ kind: 'link', href: 'https://github.com/x/y/pull/1' })
  })

  it('counts everything that waits on a person', () => {
    expect(alertCount([])).toBe(0)
    expect(alertCount([item('go-ahead'), item('review')])).toBe(2)
  })
})
