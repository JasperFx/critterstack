/**
 * A fact a supervisor asserted before a monitor saw it (critterstack#8): it merged the PR a minute ago, the package is pushed.
 * While it is pending it counts, so the card reads as if the monitor had seen it, and says whose word that is. When a sweep
 * reads the subject and does not see it, it is contradicted: it stops counting, and the card says what the sweep saw, for a day.
 */
export interface AssertedObservation {
  kind: 'pr-merged' | 'issue-closed' | 'package-published' | string
  subject: string
  version?: string | null
  by: string
  at: string
  state: 'pending' | 'contradicted' | string
  detail?: string | null
  judgedAt?: string | null
  note?: string | null
  session?: string | null
}

const facts: Record<string, string> = {
  'pr-merged': 'merged',
  'issue-closed': 'closed',
  'package-published': 'published',
}

/** "#5475 merged", "Bobcat.Ui 1.2.0 published": the fact in a few words. */
export function assertedFact(assertion: AssertedObservation): string {
  const what = facts[assertion.kind] ?? assertion.kind
  if (assertion.kind === 'package-published') {
    const subject = assertion.subject.split('/').pop()?.split('@')[0] ?? assertion.subject
    return `${subject} ${assertion.version ?? ''} ${what}`.replace(/\s+/g, ' ').trim()
  }
  const number = assertion.subject.split('#')[1]
  return number ? `#${number} ${what}` : `${assertion.subject} ${what}`
}

/** The chip's text. */
export function assertedLabel(assertion: AssertedObservation): string {
  return assertion.state === 'contradicted' ? `✗ ${assertedFact(assertion)}?` : `≈ ${assertedFact(assertion)}`
}

/** The chip's tooltip: whose word it is, and, once a sweep contradicted it, what the sweep saw. */
export function assertedTitle(assertion: AssertedObservation, when: (at: string) => string = (at) => at): string {
  const said = `${assertion.by} said ${assertedFact(assertion)} at ${when(assertion.at)}${assertion.note ? `: ${assertion.note}` : ''}`
  return assertion.state === 'contradicted'
    ? `${said}. Contradicted${assertion.judgedAt ? ` at ${when(assertion.judgedAt)}` : ''}: ${assertion.detail ?? 'the sweep did not see it'}. It no longer counts.`
    : `${said}. Asserted, not yet observed: it counts until the next sweep confirms or contradicts it.`
}
