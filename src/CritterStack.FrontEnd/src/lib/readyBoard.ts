import type { NodeStatus, PlanStatus, PullRequest } from '@/stores/plans-store'
import { shownTitle } from '@/lib/nodeTitle'

/**
 * The cross-plan ready board, derived client-side from every plan's pushed status — the
 * same payloads the DAG pages fold, so the board needs no endpoint of its own and stays
 * live for free. Pure and deterministic, so it is unit-testable without a DOM.
 *
 * Leverage (`unblocks`) is computed server-side across plans (PlanStatus.ForAll); the board
 * only sorts by it. "Blocked on" is the not-done, not-ready nodes with the most of it — the
 * junctions everything is waiting on, which is the thing a human opening critterstack wants to see
 * without opening any plan.
 */

export interface BoardRow {
  /** Home plan slug — what the row is coloured by. */
  plan: string
  planTitle: string
  color: string
  node: NodeStatus
}

export interface BoardPlan {
  slug: string
  title: string
  color: string
  ready: number
  /** Finished, as the Plans page counts it (critterstack#64: "14/33" read as progress and was ready over total). */
  done: number
  total: number
}

/** One open PR and the plan nodes it carries (critterstack#61): what waits on a merge, never on an agent taking it. */
export interface MergingRow {
  plan: string
  color: string
  pr: PullRequest
  /** The nodes whose open PR it is, the plan's order. */
  nodes: NodeStatus[]
  repository: string | null
}

export interface ReadyBoard {
  plans: BoardPlan[]
  /** Work an agent can take: no person's step (those are in Needs a human) and nothing waiting on a PR (Merging). */
  ready: BoardRow[]
  merging: MergingRow[]
  blocking: BoardRow[]
}

const TERMINAL = new Set(['done', 'missing'])

export function buildReadyBoard(statuses: Record<string, PlanStatus>, blockingLimit = 8): ReadyBoard {
  const all = Object.values(statuses).sort((a, b) => a.slug.localeCompare(b.slug))

  const plans: BoardPlan[] = all.map((s) => ({
    slug: s.slug,
    title: s.title,
    color: s.color,
    ready: s.nodes.filter((n) => n.ready).length,
    done: s.nodes.filter((n) => n.status === 'done').length,
    total: s.nodes.length,
  }))

  const rows: BoardRow[] = all.flatMap((s) =>
    s.nodes.map((node) => ({ plan: s.slug, planTitle: s.title, color: s.color, node })),
  )

  const ready = rows
    .filter((r) => r.node.ready && !r.node.forPerson)
    .sort((a, b) => b.node.unblocks - a.node.unblocks || a.plan.localeCompare(b.plan) || a.node.id.localeCompare(b.node.id))

  const blocking = rows
    // A done node still landing its PR is a junction too: what depends on it waits for the merge.
    .filter((r) => !r.node.ready && (!TERMINAL.has(r.node.status) || !!r.node.landing) && r.node.unblocks > 0)
    .sort((a, b) => b.node.unblocks - a.node.unblocks || a.plan.localeCompare(b.plan) || a.node.id.localeCompare(b.node.id))
    .slice(0, blockingLimit)

  return { plans, ready, merging: mergingRows(all), blocking }
}

/**
 * Every open PR an issue or pr node of a plan carries, one row per PR however many nodes it closes (critterstack#61), in the order the
 * plans' merges go: a node not done, or done and still landing it.
 */
function mergingRows(all: PlanStatus[]): MergingRow[] {
  const rows = new Map<string, MergingRow>()
  for (const status of all) {
    for (const node of status.nodes) {
      if (node.kind !== 'issue' && node.kind !== 'pr') continue
      if (node.status === 'done' && !node.landing) continue
      for (const pr of node.prs ?? []) {
        if (pr.state !== 'open' && pr.state !== 'draft') continue
        const key = `${status.slug}|${pr.url.toLowerCase()}`
        const row = rows.get(key)
        if (row) row.nodes.push(node)
        else rows.set(key, { plan: status.slug, color: status.color, pr, nodes: [node], repository: node.repository ?? null })
      }
    }
  }
  return [...rows.values()]
}

/** What a merging row says of its PR, most pressing first: `draft`, `conflicts`, `CI failing`, `CI running`, `ready for review`. */
export function mergingWords(pr: PullRequest): string[] {
  const conflicts = pr.conflicts ?? (pr.mergeable === 'conflicting' || pr.mergeState === 'dirty')
  const words: string[] = []
  if (pr.state === 'draft') words.push('draft')
  if (conflicts) words.push(`conflicts with ${pr.base ?? 'its base'}`)
  if (pr.checks === 'failure' || pr.checks === 'error') words.push(pr.redOnBase && pr.baseRed ? `CI failing (${pr.baseRed.branch} is red)` : 'CI failing')
  else if (pr.checks === 'pending') words.push('CI running')
  if (pr.review === 'changes_requested') words.push('changes requested')
  if (words.length === 0) words.push(pr.review === 'approved' ? 'approved, ready to merge' : 'ready for review')
  return words
}

/** `PR #6160: 7.0 fixes…`, else the node's title while the server has not read the PR's yet. */
export function mergingTitle(row: MergingRow): string {
  return `PR #${row.pr.number}: ${row.pr.title ?? shownTitle(row.nodes[0]!)}`
}

/** `closes wv-6153, wv-6154 and 4 more`: the issues a PR row closes, by id. A pr node's own row closes nothing. */
export function mergingCloses(row: MergingRow): string | null {
  const issues = row.nodes.filter((x) => x.kind === 'issue').map((x) => x.id)
  if (issues.length === 0) return null
  return issues.length <= 2 ? `closes ${issues.join(' and ')}` : `closes ${issues.slice(0, 2).join(', ')} and ${issues.length - 2} more`
}

/** A plan chip's words: `14 ready · 16/33 done`, each count saying what it counts. */
export function chipWords(plan: BoardPlan): string {
  return `${plan.ready} ready · ${plan.done}/${plan.total} done`
}

/** "unblocks 4 across 2 other plans" — or nothing, when a node is a leaf. */
export function leverageLabel(node: NodeStatus): string | null {
  if (node.unblocks === 0) return null
  const others = node.unblocksPlans.length
  const steps = `${node.unblocks} step${node.unblocks === 1 ? '' : 's'}`
  return others === 0 ? `unblocks ${steps}` : `unblocks ${steps} across ${others} other plan${others === 1 ? '' : 's'}`
}
