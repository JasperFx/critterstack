import type { NeedsHumanItem } from '@/lib/needsHuman'
import { answerable } from '@/lib/personAlerts'

/**
 * Working through what waits on a person (stoat#223), one item at a time, over the ⚑'s own list (`alertItems`), so the queue can
 * never disagree with the badge. What is on the list is live: items clear as they are answered, approved or marked done, and new
 * ones arrive. So the cursor is an item's KEY, never an index: an item arriving ahead of the one a person is reading must never
 * move them off it. Pure; the dialog is a thin shell over it.
 */

/** What the queue walks: what waits on a person. Information (a usage limit the runner resumes itself) is not an ask. */
export function queueItems(items: NeedsHumanItem[]): NeedsHumanItem[] {
  return items.filter((x) => !x.info)
}

/** Where the cursor stands: the item, its 1-based position and the count. Null when the key is not (or no longer) on the list. */
export function position(items: NeedsHumanItem[], key: string | null): { item: NeedsHumanItem; index: number; count: number } | null {
  if (key === null) return null
  const index = items.findIndex((x) => x.key === key)
  return index < 0 ? null : { item: items[index]!, index: index + 1, count: items.length }
}

/** Previous or Next: moves without clearing anything, and stops at either end. */
export function step(items: NeedsHumanItem[], key: string | null, direction: 1 | -1): string | null {
  if (items.length === 0) return null
  const index = key === null ? -1 : items.findIndex((x) => x.key === key)
  if (index < 0) return items[0]!.key
  return items[Math.min(items.length - 1, Math.max(0, index + direction))]!.key
}

/**
 * Where the cursor goes when the list changes. While its item is still there it stays put, whatever arrived or left around it.
 * Once its item has cleared, it moves to the next one: the first item that stood after it before and is still waiting, else the
 * first one left (a person who cleared the last item goes back round to what they skipped), else nothing.
 */
export function follow(before: NeedsHumanItem[], after: NeedsHumanItem[], key: string | null): { key: string | null; cleared: boolean } {
  if (key === null) return { key: after[0]?.key ?? null, cleared: false }
  if (after.some((x) => x.key === key)) return { key, cleared: false }

  const waiting = new Set(after.map((x) => x.key))
  const at = before.findIndex((x) => x.key === key)
  const next = (at < 0 ? [] : before.slice(at + 1)).find((x) => waiting.has(x.key))
  return { key: next?.key ?? after[0]?.key ?? null, cleared: true }
}

/** What a person can do about an item in place (stoat#223), or `open` for one handled on its own page. */
export type QueueAction = 'answer' | 'approve' | 'mark-done' | 'open'

export function actionOf(item: NeedsHumanItem): QueueAction {
  if (answerable(item)) return 'answer'
  if (item.reason === 'go-ahead' && item.plan && item.node) return 'approve'
  if (item.reason === 'person' && item.plan && item.node) return 'mark-done'
  return 'open'
}

/** The header's first word: "Question 1 of 7". */
export function headline(item: NeedsHumanItem, index: number, count: number): string {
  const word: Record<string, string> = {
    question: 'Question', prompt: 'Prompt', 'go-ahead': 'Go-ahead', fix: 'Fix', merge: 'Merge', review: 'Review', stalled: 'Stalled',
    'give-up': 'Give-up', conflict: 'Conflict', drift: 'Drift', cloud: 'Cloud', limit: 'Limit', person: 'Yours to do', partial: 'Partial',
  }
  return `${word[item.reason] ?? item.reason} ${index} of ${count}`
}
