import type { CiOff } from '@/lib/ciMode'
import type { PullRequest, LocalGate } from '@/stores/plans-store'
import { ciShort } from '@/lib/ciCounts'

/** How a piece of a PR line reads at a glance: green, red, amber, or plain. */
export type PrTone = 'passed' | 'failed' | 'running' | 'muted' | null

export interface PrPart {
  text: string
  tone: PrTone
  /** The longer form, for a tooltip. */
  title?: string
}

/**
 * One pull request as the card's PR line: `⇄ #587  open · CI ✓ 6/6 · review: approved`. The number is the
 * link; each part is a word or two with its own tone. Pure, so the card, the strip and a test all read it the same way.
 *
 * Mergeability comes before CI on purpose: a PR that conflicts with its base cannot merge however green it is, and
 * that is what a person scanning a column needs first.
 */
export function prLine(pr: PullRequest, now: Date = new Date(), ciOff: CiOff | null = null, brief = false): PrPart[] {
  const parts: PrPart[] = [stateOf(pr, now)]
  if (pr.state === 'merged' || pr.state === 'closed') return parts

  if (pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')) {
    parts.push({ text: `conflicts with ${pr.base ?? 'its base'}`, tone: 'failed' })
  } else if (pr.behind ?? pr.mergeState === 'behind') {
    parts.push({ text: `behind ${pr.base ?? 'its base'}`, tone: 'running' })
  }

  // Red because main is: said as main's, so nobody restarts an agent that cannot fix it.
  // CI off on purpose: said as such, so a PR with no checks never reads as one waiting for them. A conflict resolution
  // under CI off says it in that place, since it is what the merge waits for: the commit gate on that head.
  const untested = resolvedPart(pr, ciOff)
  const ci = pr.redOnBase && pr.baseRed ? mainRedPart(pr) : ciPart(pr, brief) ?? untested ?? (ciOff ? { text: 'CI off', tone: 'muted' as const, title: ciOff.sentence } : null)
  if (ci) parts.push(ci)
  if (untested && ci !== untested) parts.push(untested)

  if (pr.review) {
    parts.push({
      text: `review: ${pr.review.replace(/_/g, ' ')}`,
      tone: pr.review === 'approved' ? 'passed' : pr.review === 'changes_requested' ? 'failed' : 'running',
    })
  }

  return parts
}

/** An open PR as the next action on a card: the link, and whose move it is. */
export interface PrAction {
  label: string
  href: string
  move: string
  tone: PrTone
}

/**
 * The open pull request a card leads with, or null when none is open: a merged or closed one stays on the quiet PR
 * line. Whose move it is comes first because that is what a person scanning a board needs. A PR under `merge-on-green`
 * needs no person's review, so it never reads as waiting for one.
 */
export function prAction(prs: PullRequest[] | null | undefined, merge?: string | null, gates?: LocalGate[] | null): PrAction | null {
  const pr = prs?.find((x) => x.state === 'open' || x.state === 'draft')
  if (!pr) return null

  return { label: `Open PR #${pr.number}`, href: pr.url, ...moveOf(pr, merge, gates?.filter((x) => x.standsIn) ?? []) }
}

/** A gate a person trusts stands in for CI: a PR with no CI is not ready until it passed on this head. */
function gateMove(gates: LocalGate[]): { move: string; tone: PrTone } | null {
  const red = gates.find((x) => x.state === 'failed' || x.state === 'mismatch')
  if (red) return { move: `${red.name} failed`, tone: 'failed' }
  const running = gates.find((x) => x.state === 'running')
  if (running) return { move: `${running.name} running`, tone: 'running' }
  const unproven = gates.find((x) => x.state !== 'passed')
  return unproven ? { move: `${unproven.name} not run on this head`, tone: 'running' } : null
}

function moveOf(pr: PullRequest, merge: string | null | undefined, gates: LocalGate[]): { move: string; tone: PrTone } {
  if (pr.state === 'draft') return { move: 'Draft: not ready yet', tone: 'muted' }
  if (pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')) return { move: 'Conflicts: needs a rebase', tone: 'failed' }
  if (pr.redOnBase && pr.baseRed) return { move: `Held: ${pr.base ?? 'the base'} is red`, tone: 'failed' }
  if (pr.resolvedUntested && pr.resolvedAt) return { move: 'Resolution not tested', tone: 'running' }

  if (gates.length > 0) {
    const gate = gateMove(gates)
    if (gate) return gate
  } else {
    // A PR whose only failed checks may be cancelled (critterstack#44) reads by its verdict, not by the failed count.
    const failing = pr.checks === 'failure' || pr.checks === 'error' || (!pr.observedChecks && (pr.checkCounts?.failed ?? 0) > 0)
    if (failing) return { move: 'CI failing', tone: 'failed' }
    if (pr.checks === 'pending' || pr.checks === 'expected' || (pr.checkCounts?.running ?? 0) > 0) return { move: 'CI running', tone: 'running' }
  }

  if (pr.review === 'changes_requested') return { move: 'Changes requested', tone: 'failed' }
  if (pr.behind ?? pr.mergeState === 'behind') return { move: `Behind ${pr.base ?? 'its base'}`, tone: 'running' }

  return merge === 'merge-on-green'
    ? { move: 'Merges on green', tone: 'muted' }
    : { move: 'Needs your merge', tone: null }
}

/**
 * Whose move it is, as one more part of the open PR's line (critterstack#64: the card said the PR three times). Only what the line does
 * not already say: `your merge`, `merges on green`, a gate standing in for CI, a resolution not tested. CI, conflicts, a draft, a red base,
 * a review and being behind are the line's own parts.
 */
export function movePart(pr: PullRequest, merge?: string | null, gates?: LocalGate[] | null): PrPart | null {
  const action = prAction([pr], merge, gates)
  if (!action) return null
  if (/^(CI |Conflicts|Draft|Held|Behind|Changes requested)/.test(action.move)) return null
  return { text: action.move === 'Needs your merge' ? 'your merge' : action.move.charAt(0).toLowerCase() + action.move.slice(1), tone: action.tone }
}

/** The whole line as text, for a tooltip or a test. */
export function prLineText(pr: PullRequest, now: Date = new Date(), ciOff: CiOff | null = null): string {
  return `⇄ #${pr.number}  ${prLine(pr, now, ciOff)
    .map((x) => x.text)
    .join(' · ')}`
}

function stateOf(pr: PullRequest, now: Date): PrPart {
  if (pr.state === 'merged') return { text: pr.mergedAt ? `merged ${when(pr.mergedAt, now)}` : 'merged', tone: 'passed' }
  // Closed without merging is the abandoned case, worth seeing in red.
  if (pr.state === 'closed') return { text: 'closed unmerged', tone: 'failed' }
  if (pr.state === 'draft') return { text: 'draft', tone: 'muted' }
  return { text: 'open', tone: null }
}

/** `brief` (the plan's Table, critterstack#64): the failing checks by name only, `CI ✕ 1 failed (CISqlite)`; the tests stay in the title. */
function ciPart(pr: PullRequest, brief = false): PrPart | null {
  if (!pr.checks && !pr.checkCounts) return null

  // A PR whose only failed checks may be cancelled (critterstack#44) reads by its verdict, not by the failed count.
  const failing = pr.checks === 'failure' || pr.checks === 'error' || (!pr.observedChecks && (pr.checkCounts?.failed ?? 0) > 0)
  const running = !failing && (pr.checks === 'pending' || pr.checks === 'expected' || (pr.checkCounts?.running ?? 0) > 0)
  const glyph = failing ? '✕' : running ? '●' : '✓'
  const counts = pr.checkCounts

  // The failing check's name is what tells a person where to look: "CI ✕ 1 failed (test)".
  // The failing test, when the check names it: "test" alone sends a person into a 2,000-line log.
  const tests = !brief && pr.failingTests?.length ? `: ${names(pr.failingTests)}` : ''
  // A check that did not end in a plain failure says how it ended (critterstack#38): "long-suite cancelled" is a job cut off
  // at its time cap, which a person reads apart from a test failure.
  const checks = failedCheckLabels(pr)
  const allowed = mayCancelLabels(pr)
  const mayFail = mayFailLabels(pr)
  const tolerated = [allowed.length ? `${names(allowed)}, may cancel` : '', mayFail.length ? `${names(mayFail)}, may fail` : ''].filter(Boolean)
  const text = failing
    ? `CI ✕ ${counts ? `${counts.failed} failed` : 'failing'}${checks.length ? ` (${names(checks)}${tests})` : tests ? ` (${tests.slice(2)})` : ''}`
    : `CI ${glyph}${counts ? ` ${ciShort(counts)}` : ''}${tolerated.length ? ` (${tolerated.join('; ')})` : ''}`

  return {
    text,
    tone: failing ? 'failed' : running ? 'running' : 'passed',
    title: checks.length
      ? `failing: ${failedCheckTitles(pr).join(', ')}${pr.failingTests?.length ? `\ntests: ${pr.failingTests.join(', ')}` : ''}`
      : pr.failingTests?.length ? `tests: ${pr.failingTests.join(', ')}` : undefined,
  }
}

/** The failed checks the repository lets end cancelled or timed out, with how each ended: `CIRabbitMQ cancelled` (critterstack#44). */
export function mayCancelLabels(pr: Pick<PullRequest, 'mayCancel'>): string[] {
  return (pr.mayCancel ?? []).map((x) => `${x.name} ${x.conclusion.replace(/_/g, ' ')}`)
}

/** The failed checks the repository lets fail with any ending, with how each ended: `ready-to-run (runtime-async watch) failure` (critterstack#88). */
export function mayFailLabels(pr: Pick<PullRequest, 'mayFail'>): string[] {
  return (pr.mayFail ?? []).map((x) => `${x.name} ${x.conclusion.replace(/_/g, ' ')}`)
}

/** Each failing check's name, with how it ended when that was not a plain failure: `long-suite cancelled`. */
export function failedCheckLabels(pr: Pick<PullRequest, 'failingChecks' | 'failedChecks'>): string[] {
  return pr.failedChecks?.length
    ? pr.failedChecks.map((x) => (x.conclusion === 'failure' ? x.name : `${x.name} ${x.conclusion.replace(/_/g, ' ')}`))
    : pr.failingChecks
}

/** Each failing check with how it ended, every one: `test (failure)`, for the tooltip. */
function failedCheckTitles(pr: PullRequest): string[] {
  return pr.failedChecks?.length ? pr.failedChecks.map((x) => `${x.name} (${x.conclusion.replace(/_/g, ' ')})`) : pr.failingChecks
}

/** "resolved at 1a2b3c4, not tested": its head resolved a conflict, CI is off, and the commit gate has not passed on it. */
function resolvedPart(pr: PullRequest, ciOff: CiOff | null): PrPart | null {
  if (!pr.resolvedUntested || !pr.resolvedAt) return null
  return {
    text: `resolved at ${pr.resolvedAt.slice(0, 7)}, not tested`,
    tone: 'running',
    title: `This head resolved a conflict.${ciOff ? ` ${ciOff.sentence}.` : ''} Merge-on-green waits for the commit gate to pass on it (a scoped run counts).`,
  }
}

function mainRedPart(pr: PullRequest): PrPart {
  const red = pr.baseRed!
  const what = (red.tests.length ? red.tests : red.checks).slice(0, 2).join(', ')
  return {
    text: `${red.branch} is red${what ? ` (${what})` : ''}, not this PR`,
    tone: 'running',
    title: `${red.branch} is red since ${red.since?.slice(0, 7) ?? 'its last commit'}${red.sinceHeadline ? ` '${red.sinceHeadline}'` : ''}: every check failing here fails there too. The fix belongs on ${red.branch}.`,
  }
}

function names(checks: string[]): string {
  return checks.length > 2 ? `${checks.slice(0, 2).join(', ')}, +${checks.length - 2}` : checks.join(', ')
}

/** "16:28" today, else the date: the card has room for a few characters. */
function when(at: string, now: Date): string {
  const date = new Date(at)
  if (Number.isNaN(date.getTime())) return ''
  const sameDay = date.toDateString() === now.toDateString()
  return sameDay
    ? date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })
    : date.toLocaleDateString([], { month: 'short', day: 'numeric' })
}
