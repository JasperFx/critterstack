import { shownTitle } from '@/lib/nodeTitle'
import { failedCheckLabels } from '@/lib/prLine'
import type { NodeStatus, PlanStatus, PullRequest } from '@/stores/plans-store'
import { externalLink } from '@/lib/nodeLinks'
import { mergeAfterLine, mergeRank } from '@/lib/mergeOrder'

/**
 * The work waiting on a PERSON rather than an agent, for the strip at the top of the
 * ready board. Pure, like the board itself: derived from the pushed plan statuses and the agent
 * roster, never stored.
 *
 * The reasons, most urgent first:
 * - an agent is blocked on a permission prompt (awaiting-input): it is doing nothing at all until
 *   someone answers;
 * - an agent parked in ask_person on a question for a person;
 * - a claim is stalled: the agent is alive and idle while holding a node, the wait-trap;
 * - a PR is open under manual review, or a review's or a red gate's findings wait to be decided:
 *   the review is the human's ready work. A merge-on-green PR is not here;
 * - a node a person does, once it is ready: no agent will ever take it;
 * - partial work to accept or send back.
 */
export type NeedsHumanReason = 'prompt' | 'question' | 'stalled' | 'review' | 'person' | 'partial'

export interface NeedsHumanItem {
  reason: NeedsHumanReason
  key: string
  title: string
  /** Why it is here, in words. */
  why: string
  /** An external page (the PR on GitHub), or null when the target is in critterstack. */
  href: string | null
  /** A route in CritterStack: the agent page or the plan. */
  to: { name: string; params: Record<string, string> } | null
  plan: string | null
  /** The node the row is about, when it is about one: what a question's chat opens on. */
  node?: string | null
  /** A merge's place in its plan's merge order, the server's: the strip lists a plan's merges upstream first. */
  order?: number
  /** The PR's own number and title, on a merge row: a PR closing several issues leads with them (critterstack#61). */
  prNumber?: number
  prTitle?: string | null
  color: string | null
}

/** The slice of a roster session this reads. */
export interface RosterSession {
  sessionId: string
  name: string | null
  cwd: string
  project: string | null
  repository?: string | null
  state: string
}

const ORDER: Record<NeedsHumanReason, number> = {
  prompt: 0,
  question: 1,
  stalled: 2,
  review: 3,
  person: 4,
  partial: 5,
}

export function buildNeedsHuman(statuses: Record<string, PlanStatus>, sessions: RosterSession[]): NeedsHumanItem[] {
  const items: NeedsHumanItem[] = []

  for (const session of sessions) {
    if (session.state !== 'awaiting-input') continue
    items.push({
      reason: 'prompt',
      key: `prompt/${session.sessionId}`,
      title: session.name ?? session.repository ?? session.project ?? session.cwd,
      why: 'waiting on a permission prompt',
      href: null,
      to: { name: 'agent', params: { sessionId: session.sessionId } },
      plan: null,
      color: null,
    })
  }

  // A plan's own nodes only: a borrowed node is the other plan's, and appears under it.
  for (const status of Object.values(statuses)) {
    for (const node of status.nodes) {
      if (node.claimHealth === 'stalled') items.push(stalled(status, node))
      if (node.status === 'partial') {
        items.push({
          reason: 'partial',
          key: `partial/${status.slug}/${node.id}`,
          title: shownTitle(node),
          why: node.detail ?? 'partial work to accept or send back',
          href: externalLink(node),
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
        })
      }
      if (node.forPerson && node.ready && node.status !== 'done') {
        items.push({
          reason: 'person',
          key: `person/${status.slug}/${node.id}`,
          title: shownTitle(node),
          why: node.unblocks ? `ready for you · unblocks ${node.unblocks} step${node.unblocks === 1 ? '' : 's'}` : 'ready for you',
          href: externalLink(node),
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
        })
      }
      // A review's findings wait on a person, and so do a red gate's: the plan page is where each is decided.
      if ((node.kind === 'review' || node.kind === 'test-run-gate') && node.status === 'findings') {
        items.push({
          reason: 'review',
          key: `findings/${status.slug}/${node.id}`,
          title: shownTitle(node),
          why: node.detail ?? 'findings to accept or reject',
          href: null,
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          color: status.color,
        })
      }
      // An agent parked in ask_person: alive and waiting, and the page is where it is answered.
      // One with the plan's live lead agent is not waiting on a person; the moment the lead is gone it is.
      if (node.question && node.questionRoute !== 'lead') {
        items.push({
          reason: 'question',
          key: `question/${status.slug}/${node.id}/${node.question.id}`,
          title: shownTitle(node),
          why: `${node.question.agent} asks: ${node.question.text}`,
          href: null,
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
        })
      }
      items.push(...reviews(status, node))
    }
  }

  return onePerPullRequest(items).sort(
    (a, b) =>
      ORDER[a.reason] - ORDER[b.reason] ||
      (a.plan ?? '').localeCompare(b.plan ?? '') ||
      (a.order ?? Number.MAX_SAFE_INTEGER) - (b.order ?? Number.MAX_SAFE_INTEGER) ||
      a.key.localeCompare(b.key),
  )
}

/**
 * One review row per pull request in a plan, however many of its nodes the PR closes (critterstack#46: one PR closing six issues read as
 * six merges). The row keeps its most urgent node's place and words, and names the rest: `closes a, b, +4`.
 */
export function onePerPullRequest(items: NeedsHumanItem[]): NeedsHumanItem[] {
  const groups = new Map<string, NeedsHumanItem[]>()
  const out: NeedsHumanItem[] = []
  for (const item of items) {
    if (item.reason !== 'review' || !item.href || !item.plan) {
      out.push(item)
      continue
    }
    const key = `${item.plan}|${item.href.toLowerCase()}`
    const group = groups.get(key)
    if (group) group.push(item)
    else {
      groups.set(key, [item])
      out.push(item)
    }
  }

  return out.map((item) => {
    const group = item.reason === 'review' && item.href && item.plan ? groups.get(`${item.plan}|${item.href.toLowerCase()}`) : undefined
    if (!group || group.length === 1) return item
    const sorted = [...group].sort((a, b) => (a.order ?? Number.MAX_SAFE_INTEGER) - (b.order ?? Number.MAX_SAFE_INTEGER))
    const first = sorted[0]!
    const key = `review/${first.plan}/pr/${first.href}`
    // The PR's own title leads, then how many issues it closes (critterstack#61): "closes" and one issue's title read as that issue.
    if (first.prTitle && first.prNumber !== undefined) {
      const rest = first.why.replace(/^PR #\d+ closes this issue, /, '')
      return { ...first, key, title: `PR #${first.prNumber}: ${first.prTitle}`, why: `closes ${sorted.length} issues, ${rest}` }
    }
    const named = sorted.slice(0, 2).map((x) => x.title).join(', ') + (sorted.length > 2 ? `, +${sorted.length - 2}` : '')
    return { ...first, key, title: `closes ${named}` }
  })
}

function stalled(status: PlanStatus, node: NodeStatus): NeedsHumanItem {
  return {
    reason: 'stalled',
    key: `stalled/${status.slug}/${node.id}`,
    title: shownTitle(node),
    why: node.claimHealthReason ?? `${node.claimedBy ?? 'an agent'} holds it, alive and idle`,
    href: null,
    to: node.claimSession
      ? { name: 'agent', params: { sessionId: node.claimSession } }
      : { name: 'plan', params: { slug: status.slug } },
    plan: status.slug,
    color: status.color,
  }
}

function reviews(status: PlanStatus, node: NodeStatus): NeedsHumanItem[] {
  if (node.merge !== 'manual-review') return []
  // The server says what a person owes (critterstack#61): a merge only on a PR ready for review (not a draft, no conflicts, CI not
  // failing), so this strip, the cards, ⚑ and the supervisor stream agree. Before that the PR is stuck on the agent side, not here.
  if (node.needs && !node.needs.includes('merge')) return []

  // Upstream first, and a dependent says what it should follow: both the server's, on the node.
  const base = { reason: 'review' as const, title: shownTitle(node), to: null, plan: status.slug, color: status.color, order: mergeRank(node) }
  const after = mergeAfterLine(node)
  const ordered = (why: string): string => (after ? `${why} — ${after}` : why)

  // With the PRs themselves, one row per open PR saying what a reviewer would hit first: a conflict, red CI
  // with the failing check named, a review decision. A PR that cannot merge is not simply "waiting for review".
  const open = (node.prs ?? []).filter((pr) => node.needs ? readyForReview(pr) : pr.state === 'open' || pr.state === 'draft')
  // A done issue still landing its PR owes the same review: what depends on it waits for that merge.
  if (open.length > 0 && (node.kind === 'pr' ? node.status === 'open' : node.status === 'pr-open' || !!node.landing)) {
    return open.map((pr) => ({
      ...base,
      key: node.kind === 'pr' ? `review/${status.slug}/${node.id}` : `review/${status.slug}/${node.id}/${pr.number}`,
      why: ordered(`${node.kind === 'pr' ? 'PR' : `PR #${pr.number} closes this issue,`} ${prState(pr)}${node.ciOff && !pr.checks ? ' — CI off' : ''}`),
      href: pr.url,
      prNumber: pr.number,
      prTitle: pr.title ?? null,
    }))
  }

  // Counts belong to one PR, so they are only said where there is one to say them about.
  const counts = node.checkCounts && (node.kind === 'pr' || (node.openPrs ?? []).length === 1) ? node.checkCounts : null
  const checks =
    node.checks === 'failure' || node.checks === 'error'
      ? ` — checks failing${counts ? ` (${counts.failed} of ${counts.total})` : ''}`
      : counts && counts.running > 0
        ? ` — CI running (${counts.total - counts.running} of ${counts.total} done)`
        : ''

  if (node.kind === 'pr' && node.status === 'open') {
    return [{ ...base, key: `review/${status.slug}/${node.id}`, why: ordered(`PR waiting for review${checks}`), href: externalLink(node) }]
  }

  // An issue whose closing PR is open: the review is of THAT PR, so link it rather than the issue.
  if (node.kind === 'issue' && (node.status === 'pr-open' || !!node.landing) && node.ref?.includes('#')) {
    const repo = node.ref.split('#')[0]
    return (node.openPrs ?? []).map((pr) => ({
      ...base,
      key: `review/${status.slug}/${node.id}/${pr}`,
      why: ordered(`PR #${pr} closes this issue, waiting for review${checks}`),
      href: `https://github.com/${repo}/pull/${pr}`,
    }))
  }

  return []
}

/** The server's `ReadyForReview` (critterstack#61): open, not a draft, no conflicts, CI not failing. */
export function readyForReview(pr: PullRequest): boolean {
  const conflicts = pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')
  return pr.state === 'open' && !conflicts && pr.checks !== 'failure' && pr.checks !== 'error'
}

/** "waiting for review", or what stands in the way first. */
function prState(pr: PullRequest): string {
  const conflicts = pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')
  const failing = pr.checks === 'failure' || pr.checks === 'error'
  // Red because its base is: not this PR's to fix, and not a reason it cannot be reviewed.
  if (failing && !conflicts && pr.redOnBase && pr.baseRed) {
    return `waiting for review — ${pr.baseRed.branch} is red (${(pr.baseRed.tests.length ? pr.baseRed.tests : pr.baseRed.checks).slice(0, 2).join(', ')}), not this PR`
  }

  const notes = [
    conflicts ? `conflicts with ${pr.base ?? 'its base'}` : null,
    failing
      ? `checks failing${pr.failingChecks.length ? ` (${failedCheckLabels(pr).join(', ')})` : pr.checkCounts ? ` (${pr.checkCounts.failed} of ${pr.checkCounts.total})` : ''}`
      : pr.checkCounts && pr.checkCounts.running > 0
        ? `CI running (${pr.checkCounts.total - pr.checkCounts.running} of ${pr.checkCounts.total} done)`
        : null,
    pr.review === 'changes_requested' ? 'changes requested' : pr.review === 'approved' ? 'approved' : null,
    pr.state === 'draft' ? 'draft' : null,
  ].filter((x) => x !== null)

  return conflicts || failing ? `not ready for review — ${notes.join(', ')}` : `waiting for review${notes.length ? ` — ${notes.join(', ')}` : ''}`
}
