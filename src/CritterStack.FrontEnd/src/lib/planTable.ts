import type { NodeStatus } from '@/stores/plans-store'
import { isWorked } from '@/lib/cardMotion'
import { durationWords } from '@/lib/agentBoard'
import { ciShort, ciWords } from '@/lib/ciCounts'

/**
 * The plan as a table: the board's cards as rows, with what needs a person at the top. Three groups: every card
 * that needs a person or is stuck (the ✋ and ⨯ classes, a question, a need), then the cards being worked (a claim, a running
 * gate, an open PR), then the rest, each group in the board's reading order (band by band, upstream first). Within the first
 * group what needs a person comes before what is only stuck (critterstack#13). Pure.
 */
export type TableGroup = 'attention' | 'active' | 'rest'

export const TABLE_GROUPS: { key: TableGroup; label: string; title: string }[] = [
  { key: 'attention', label: 'Needs you, then stuck', title: 'What a person owes first (a merge, a partial, a bind, a question), then a failed gate, a stalled claim or a hold' },
  { key: 'active', label: 'Being worked', title: 'Claimed, running, or with a PR open' },
  { key: 'rest', label: 'Everything else', title: 'Waiting and done, in band order' },
]

type Grouped = Pick<NodeStatus, 'stance' | 'needs' | 'question' | 'status' | 'claimedBy' | 'prs' | 'openPrs' | 'claimHealth' | 'kind' | 'checks' | 'landing'>

export function tableGroupOf(node: Grouped): TableGroup {
  if (node.stance === 'you' || node.stance === 'broken' || node.stance === 'held') return 'attention'
  if ((node.needs?.length ?? 0) > 0 || node.question) return 'attention'
  if (node.stance === 'moving' || isWorked(node as NodeStatus)) return 'active'
  if (node.status === 'running' || node.status === 'claimed' || node.claimedBy) return 'active'
  // A done card still landing its PR is being worked like any open PR: what depends on it waits.
  if ((node.status !== 'done' || node.landing) && ((node.prs ?? []).some((p) => p.state === 'open' || p.state === 'draft') || (node.openPrs?.length ?? 0) > 0)) return 'active'
  return 'rest'
}

/** A card a person owes something: the ✋ class, a need, or a question waiting on a person rather than the plan's lead. */
/**
 * The first group's heading by what is in it (critterstack#74): "Needs you 2 · Stuck 1", or "Stuck 1" when nothing waits on a person,
 * where it read "Needs you, then stuck" whatever it held. Null for any other group, which keeps its label and count.
 */
export function attentionHeading(ids: string[], nodeById: Map<string, NodeStatus>): string | null {
  const you = ids.filter((id) => needsPerson(nodeById.get(id)!)).length
  const stuck = ids.length - you
  const parts = [you > 0 ? `Needs you ${you}` : null, stuck > 0 ? `Stuck ${stuck}` : null].filter((x) => x !== null)
  return parts.length > 0 ? parts.join(' · ') : null
}

export function needsPerson(node: Pick<Grouped, 'stance' | 'needs' | 'question'> & { questionRoute?: string | null }): boolean {
  if (node.stance === 'you' || (node.needs?.length ?? 0) > 0) return true
  return !!node.question && node.questionRoute !== 'lead'
}

/**
 * The rows, grouped; `order` is the board's reading order by page id. The first group puts what needs a person ahead of
 * what is only stuck, and every group otherwise keeps the reading order.
 */
export function tableRows(order: string[], nodeById: Map<string, Grouped>, keep: (id: string) => boolean = () => true): { group: TableGroup; ids: string[] }[] {
  const groups = new Map<TableGroup, string[]>(TABLE_GROUPS.map((g) => [g.key, []]))
  for (const id of order) {
    const node = nodeById.get(id)
    if (!node || !keep(id)) continue
    groups.get(tableGroupOf(node))!.push(id)
  }
  const attention = groups.get('attention')!
  groups.set('attention', [
    ...attention.filter((id) => needsPerson(nodeById.get(id)!)),
    ...attention.filter((id) => !needsPerson(nodeById.get(id)!)),
  ])
  return TABLE_GROUPS.map((g) => ({ group: g.key, ids: groups.get(g.key)! }))
}

/**
 * When a card last moved: the server's `activityAt` (its newest observation or claim activity), else what the status carries
 * (its observation, a person's note, a mark or an acceptance). Null when nothing says.
 */
export function lastActivityAt(node: Pick<NodeStatus, 'activityAt' | 'observedAt' | 'personNote' | 'markedDone' | 'partialAccepted' | 'partial'>): string | null {
  const times = [node.activityAt, node.observedAt, node.personNote?.at, node.markedDone?.at, node.partialAccepted?.at, node.partial?.at]
    .filter((x): x is string => !!x && !Number.isNaN(Date.parse(x)))
  if (times.length === 0) return null
  return times.reduce((a, b) => (Date.parse(b) > Date.parse(a) ? b : a))
}

/** "5m ago", "2h 14m ago", "3d ago": a card's last activity in the table's words. */
export function activityWords(at: string | null, now: number): string {
  if (at === null) return '—'
  const ms = now - Date.parse(at)
  if (ms < 60_000) return 'just now'
  const days = Math.floor(ms / 86_400_000)
  return days >= 1 ? `${days}d ago` : `${durationWords(ms)} ago`
}

/** The short label a need's pill reads in a row. */
export const NEED_LABELS: Record<string, string> = {
  question: '? question',
  'fix-base': 'fix base',
  merge: 'merge',
  'merge-refused': 'merge stopped',
  partial: 'partial',
  findings: 'findings',
  person: 'your step',
  publish: 'publish',
  bump: 'bump',
  align: 'align',
  bind: 'bind',
}

/**
 * The CI cell of a card with checks and no PR line of its own (an issue whose open PR the status rolled up, a pr node): GitHub's
 * verdict and its counts. A card with PRs says its CI on each PR line instead, and a card with no checks says nothing.
 */
export function ciCell(node: Pick<NodeStatus, 'checks' | 'checkCounts' | 'prs'>): { text: string; tone: 'passed' | 'failed' | 'running'; title: string } | null {
  if (!node.checks || (node.prs?.length ?? 0) > 0) return null
  const tone = node.checks === 'success' ? 'passed' : node.checks === 'failure' || node.checks === 'error' ? 'failed' : 'running'
  const glyph = tone === 'passed' ? '✓' : tone === 'failed' ? '✕' : '●'
  const counts = node.checkCounts ? ` ${ciShort(node.checkCounts)}` : ''
  return { text: `${glyph} CI${counts}`, tone, title: `CI: ${node.checks}${node.checkCounts ? ` — ${ciWords(node.checkCounts)}` : ''}` }
}
