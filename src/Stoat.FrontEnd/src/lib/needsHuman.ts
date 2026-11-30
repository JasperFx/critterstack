import type { NodeStatus, PlanStatus, PullRequest } from '@/stores/plans-store'
import { resumeFor, type AgentResume, type PlanRunner } from '@/lib/planRunners'
import { externalLink } from '@/lib/nodeLinks'
import { mergeAfterLine, mergeRank } from '@/lib/mergeOrder'

/**
 * The work waiting on a PERSON rather than an agent (stoat#66), for the strip at the top of the
 * ready board. Pure, like the board itself: derived from the pushed plan statuses and the agent
 * roster, never stored.
 *
 * Three reasons, most urgent first:
 * - an agent is blocked on a permission prompt (awaiting-input, from the hook sidecars): it is
 *   doing nothing at all until someone answers;
 * - a launched agent left a question for a person in its final message (stoat#115): the runner holds
 *   its node until someone answers, and the row carries the way back into that agent;
 * - a claim is stalled: the agent is alive and idle while holding a node, the wait-trap;
 * - a PR is open under manual review: the review is the human's ready work. A merge-on-green PR
 *   is not here, because the plan runner merges it itself (through the API, never GitHub's native
 *   auto-merge) once its CI is green; when it cannot, the runner's `merge` callout puts it here with
 *   the reason;
 * - an agent's PR that is red or conflicting and that the runner could not get its agent to fix
 *   (stoat#129, #132): the runner's `fix` callout;
 * - a node a person does (stoat#199), once it is ready: no agent will ever take it.
 */
export type NeedsHumanReason =
  | 'prompt'
  | 'question'
  | 'stalled'
  | 'give-up'
  | 'fix'
  | 'conflict'
  | 'drift'
  | 'merge'
  | 'limit'
  | 'go-ahead'
  | 'cloud'
  | 'review'
  | 'person'
  | 'partial'

export interface NeedsHumanItem {
  reason: NeedsHumanReason
  key: string
  title: string
  /** Why it is here, in words. */
  why: string
  /** An external page (the PR on GitHub), or null when the target is in Stoat. */
  href: string | null
  /** A route in Stoat: the agent page or the plan. */
  to: { name: string; params: Record<string, string> } | null
  plan: string | null
  /** The node the row is about, when it is about one: what a question's chat opens on (stoat#141). */
  node?: string | null
  /** A merge's place in its plan's merge order (stoat#267), the server's: the strip lists a plan's merges upstream first. */
  order?: number
  /** Information, not an ask (stoat#144): agents stopped on a usage limit the runner resumes itself. Shown, never counted. */
  info?: boolean
  color: string | null
  /** How to answer the agent that ran it in its own context (stoat#113): a runner's callout, or a
   * review of a PR the runner's agent opened. Null when no agent of a connected runner ran it. */
  resume: AgentResume | null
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
  'give-up': 3,
  fix: 4,
  conflict: 5,
  drift: 6,
  merge: 7,
  limit: 8,
  'go-ahead': 9,
  cloud: 10,
  review: 11,
  person: 12,
  partial: 13,
}

/** A plan runner's callout kinds (stoat#102), as the strip names them. Its `review` is left out:
 * the strip already reads PR reviews off the plan statuses, and twice is noise. */
const RUNNER_REASON: Record<string, NeedsHumanReason> = {
  'give-up': 'give-up',
  // What a launched agent left for a person in its final message (stoat#115).
  question: 'question',
  unmergeable: 'conflict',
  // The plan's base moved in a way its integration branch would conflict with (stoat#118).
  drift: 'drift',
  // A merge-on-green PR the runner could not merge on its own: failing or no CI, conflicts, two PRs, a refusal.
  merge: 'merge',
  // An agent's PR still red or conflicting after the runner resumed its agent (stoat#129, #132).
  fix: 'fix',
  // The default branch is red, holding every PR cut from it (stoat#143): one fix on main, a person's.
  'main-red': 'fix',
  limit: 'limit',
  'go-ahead': 'go-ahead',
  // Agents stopped by the account's usage limit (stoat#144): the runner resumes them at the reset, so it is information.
  'usage-limit': 'limit',
  // A ready node kept for a cloud agent that nothing here will launch (stoat#140): a person or the lead launches one.
  cloud: 'cloud',
}

export function buildNeedsHuman(
  statuses: Record<string, PlanStatus>,
  sessions: RosterSession[],
  runners: PlanRunner[] = [],
): NeedsHumanItem[] {
  const items: NeedsHumanItem[] = []

  // What an unattended run is parked on (stoat#102): only a runner that is still there, because a
  // stopped one's callouts describe a loop nobody is running.
  for (const runner of runners) {
    if (!runner.connected) continue
    for (const callout of runner.callouts) {
      const reason = RUNNER_REASON[callout.kind]
      if (!reason) continue
      const node = callout.node ? statuses[runner.plan]?.nodes.find((n) => n.id === callout.node) : undefined
      items.push({
        reason,
        key: `runner/${runner.runnerId}/${callout.kind}/${callout.node ?? ''}`,
        title: node?.title ?? callout.node ?? runner.plan,
        why: callout.detail,
        href: null,
        to: { name: 'plan', params: { slug: runner.plan } },
        plan: runner.plan,
        node: callout.node ?? null,
        color: statuses[runner.plan]?.color ?? null,
        resume: callout.resume ?? null,
        info: callout.kind === 'usage-limit',
      })
    }
  }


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
      // Never a resume: this agent is alive, and a second process on one session is two writers.
      resume: null,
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
          title: node.title,
          why: node.detail ?? 'partial work to accept or send back',
          href: externalLink(node),
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
          resume: null,
        })
      }
      if (node.forPerson && node.ready && node.status !== 'done') {
        items.push({
          reason: 'person',
          key: `person/${status.slug}/${node.id}`,
          title: node.title,
          why: node.unblocks ? `ready for you. Unblocks ${node.unblocks} node${node.unblocks === 1 ? '' : 's'}` : 'ready for you',
          href: externalLink(node),
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
          resume: null,
        })
      }
      // A review's findings wait on a person (stoat#125), and so do a red gate's (stoat#270): the plan page is where each is decided.
      if ((node.kind === 'review' || node.kind === 'test-run-gate') && node.status === 'findings') {
        items.push({
          reason: 'review',
          key: `findings/${status.slug}/${node.id}`,
          title: node.title,
          why: node.detail ?? 'findings to accept or reject',
          href: null,
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          color: status.color,
          resume: null,
        })
      }
      // An agent parked in ask_person (stoat#114): alive and waiting, so no resume — the page is where it is answered.
      // One with the plan's live lead agent is not waiting on a person (stoat#120); the moment the lead is gone it is.
      if (node.question && node.questionRoute !== 'lead') {
        items.push({
          reason: 'question',
          key: `question/${status.slug}/${node.id}/${node.question.id}`,
          title: node.title,
          // An exited agent's words kept on the plan (stoat#230) were recorded by the runner, whose name says nothing to a person.
          why:
            node.questionSource === 'runner'
              ? `${node.questionAsked === false ? 'its agent stopped with' : 'its agent asked, then exited'}: ${node.question.text}`
              : `${node.question.agent} asks: ${node.question.text}`,
          href: null,
          to: { name: 'plan', params: { slug: status.slug } },
          plan: status.slug,
          node: node.id,
          color: status.color,
          resume: null,
        })
      }
      // The runner's `review` callout is left out above; its agent's resume rides on the review here.
      const runner = runners.find((r) => r.connected && r.plan === status.slug) ?? null
      items.push(...reviews(status, node).map((item) => ({ ...item, resume: resumeFor(runner, node.id) })))
    }
  }

  return items.sort(
    (a, b) =>
      ORDER[a.reason] - ORDER[b.reason] ||
      (a.plan ?? '').localeCompare(b.plan ?? '') ||
      (a.order ?? Number.MAX_SAFE_INTEGER) - (b.order ?? Number.MAX_SAFE_INTEGER) ||
      a.key.localeCompare(b.key),
  )
}

function stalled(status: PlanStatus, node: NodeStatus): NeedsHumanItem {
  return {
    reason: 'stalled',
    key: `stalled/${status.slug}/${node.id}`,
    title: node.title,
    why: node.claimHealthReason ?? `${node.claimedBy ?? 'an agent'} holds it, alive and idle`,
    href: null,
    to: node.claimSession
      ? { name: 'agent', params: { sessionId: node.claimSession } }
      : { name: 'plan', params: { slug: status.slug } },
    plan: status.slug,
    color: status.color,
    // A stalled agent is alive and idle: resuming it from a second terminal would be two writers on one session.
    resume: null,
  }
}

function reviews(status: PlanStatus, node: NodeStatus): NeedsHumanItem[] {
  if (node.merge !== 'manual-review') return []

  // Upstream first, and a dependent says what it should follow (stoat#267): both the server's, on the node.
  const base = { reason: 'review' as const, title: node.title, to: null, plan: status.slug, color: status.color, resume: null, order: mergeRank(node) }
  const after = mergeAfterLine(node)
  const ordered = (why: string): string => (after ? `${why} — ${after}` : why)

  // With the PRs themselves (stoat#130), one row per open PR saying what a reviewer would hit first: a conflict, red CI
  // with the failing check named, a review decision. A PR that cannot merge is not simply "waiting for review".
  const open = (node.prs ?? []).filter((pr) => pr.state === 'open' || pr.state === 'draft')
  // A done issue still landing its PR (stoat#261) owes the same review: what depends on it waits for that merge.
  if (open.length > 0 && (node.kind === 'pr' ? node.status === 'open' : node.status === 'pr-open' || !!node.landing)) {
    return open.map((pr) => ({
      ...base,
      key: node.kind === 'pr' ? `review/${status.slug}/${node.id}` : `review/${status.slug}/${node.id}/${pr.number}`,
      why: ordered(`${node.kind === 'pr' ? 'PR' : `PR #${pr.number} closes this issue,`} ${prState(pr)}${node.ciOff && !pr.checks ? ' — CI off' : ''}`),
      href: pr.url,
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

/** "waiting for review", or what stands in the way first (stoat#130, #132). */
function prState(pr: PullRequest): string {
  const conflicts = pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')
  const failing = pr.checks === 'failure' || pr.checks === 'error'
  // Red because its base is (stoat#143): not this PR's to fix, and not a reason it cannot be reviewed.
  if (failing && !conflicts && pr.redOnBase && pr.baseRed) {
    return `waiting for review — ${pr.baseRed.branch} is red (${(pr.baseRed.tests.length ? pr.baseRed.tests : pr.baseRed.checks).slice(0, 2).join(', ')}), not this PR`
  }

  const notes = [
    conflicts ? `conflicts with ${pr.base ?? 'its base'}` : null,
    failing
      ? `checks failing${pr.failingChecks.length ? ` (${pr.failingChecks.join(', ')})` : pr.checkCounts ? ` (${pr.checkCounts.failed} of ${pr.checkCounts.total})` : ''}`
      : pr.checkCounts && pr.checkCounts.running > 0
        ? `CI running (${pr.checkCounts.total - pr.checkCounts.running} of ${pr.checkCounts.total} done)`
        : null,
    pr.review === 'changes_requested' ? 'changes requested' : pr.review === 'approved' ? 'approved' : null,
    pr.state === 'draft' ? 'draft' : null,
  ].filter((x) => x !== null)

  return conflicts || failing ? `not ready for review — ${notes.join(', ')}` : `waiting for review${notes.length ? ` — ${notes.join(', ')}` : ''}`
}
