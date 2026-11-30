import type { NeedsHumanItem, NeedsHumanReason } from '@/lib/needsHuman'

/**
 * The top bar's "waiting on you" alert (stoat#141): the needs-a-human strip's own items, reachable from every page, in
 * the order a person should take them. Questions first (an agent is stopped on each), then go-aheads and reviews, then the
 * rest. Pure, over `buildNeedsHuman`, so the alert and the strip can never disagree about what waits.
 */
const ALERT_ORDER: Record<NeedsHumanReason, number> = {
  question: 0,
  prompt: 1,
  'go-ahead': 2,
  review: 3,
  partial: 3,
  stalled: 4,
  person: 5,
}

export function alertItems(items: NeedsHumanItem[]): NeedsHumanItem[] {
  return [...items].sort((a, b) => ALERT_ORDER[a.reason] - ALERT_ORDER[b.reason] || (a.plan ?? '').localeCompare(b.plan ?? '') || a.key.localeCompare(b.key))
}

/** The badge's tone: urgent while an agent is stopped on a question or a prompt. */
export function alertTone(items: NeedsHumanItem[]): 'urgent' | 'waiting' | 'clear' {
  if (items.some((x) => x.reason === 'question' || x.reason === 'prompt')) return 'urgent'
  return items.length > 0 ? 'waiting' : 'clear'
}

/** What the badge counts: everything that waits on a person. */
export function alertCount(items: NeedsHumanItem[]): number {
  return items.length
}

/** Answered in the chat with its agent: a question an agent is parked on. */
export function answerable(item: NeedsHumanItem): boolean {
  return item.reason === 'question' && !!item.plan && !!item.node
}

/** Where clicking an item goes: a question opens the chat with its agent; anything else, its page. */
export function alertTarget(item: NeedsHumanItem):
  | { kind: 'chat'; plan: string; node: string }
  | { kind: 'route'; to: NonNullable<NeedsHumanItem['to']> }
  | { kind: 'link'; href: string }
  | null {
  if (answerable(item)) return { kind: 'chat', plan: item.plan!, node: item.node! }
  if (item.to) return { kind: 'route', to: item.to }
  if (item.href) return { kind: 'link', href: item.href }
  return null
}
