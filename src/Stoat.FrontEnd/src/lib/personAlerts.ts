import type { NeedsHumanItem, NeedsHumanReason } from '@/lib/needsHuman'

/**
 * The top bar's "waiting on you" alert (stoat#141): the needs-a-human strip's own items, reachable from every page, in
 * the order a person should take them. Questions first (an agent is stopped on each), then go-aheads, fixes, merges and
 * reviews, then the rest. Pure, over `buildNeedsHuman`, so the alert and the strip can never disagree about what waits.
 */
const ALERT_ORDER: Record<NeedsHumanReason, number> = {
  question: 0,
  prompt: 1,
  'go-ahead': 2,
  fix: 3,
  merge: 4,
  review: 5,
  stalled: 6,
  'give-up': 7,
  conflict: 8,
  drift: 9,
  cloud: 10,
  limit: 11,
  person: 12,
  partial: 5,
}

export function alertItems(items: NeedsHumanItem[]): NeedsHumanItem[] {
  return [...items].sort((a, b) => ALERT_ORDER[a.reason] - ALERT_ORDER[b.reason] || (a.plan ?? '').localeCompare(b.plan ?? '') || a.key.localeCompare(b.key))
}

/** The badge's tone: urgent while an agent is stopped on a question or a prompt. Information (stoat#144) never colours it. */
export function alertTone(items: NeedsHumanItem[]): 'urgent' | 'waiting' | 'clear' {
  const asks = items.filter((x) => !x.info)
  if (asks.some((x) => x.reason === 'question' || x.reason === 'prompt')) return 'urgent'
  return asks.length > 0 ? 'waiting' : 'clear'
}

/** What the badge counts: what waits on a person, never information such as a usage limit the runner resumes itself. */
export function alertCount(items: NeedsHumanItem[]): number {
  return items.filter((x) => !x.info).length
}

/**
 * Answered in the chat with its agent: a question, or a runner's `fix` callout about a node (stoat#263), where a reply is one more
 * attempt with the person's words as its brief. A red main (`main-red`) names no node and opens its page.
 */
export function answerable(item: NeedsHumanItem): boolean {
  return (item.reason === 'question' || item.reason === 'fix') && !!item.plan && !!item.node
}

/** Where clicking an item goes: a question or a node's fix callout opens the chat with its agent; anything else, its page. */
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
