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
  { key: 'attention', label: 'Needs you, then stuck', title: 'What a person owes first (a go-ahead, a merge, a partial, a question), then a failed gate, a stalled claim or a hold' },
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
 * (its observation, a go-ahead, a person's note, a mark or an acceptance). Null when nothing says.
 */
export function lastActivityAt(node: Pick<NodeStatus, 'activityAt' | 'observedAt' | 'approvedForAgents' | 'personNote' | 'markedDone' | 'partialAccepted' | 'partial'>): string | null {
  const times = [node.activityAt, node.observedAt, node.approvedForAgents?.at, node.personNote?.at, node.markedDone?.at, node.partialAccepted?.at, node.partial?.at]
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

/** A selection toggled by one row: in or out. */
export function toggled(selection: Set<string>, id: string): Set<string> {
  const next = new Set(selection)
  if (next.has(id)) next.delete(id)
  else next.add(id)
  return next
}

/** `Shift+X` and the header box: every row in view, or nothing when every row in view is already selected. */
export function toggledAll(selection: Set<string>, inView: string[]): Set<string> {
  return inView.length > 0 && inView.every((id) => selection.has(id)) ? new Set() : new Set(inView)
}

/** A selection after the rows changed: only ids still in the table stay selected, so a bulk action never reaches a card that left. */
export function stillSelected(selection: Set<string>, rows: string[]): Set<string> {
  const present = new Set(rows)
  const kept = [...selection].filter((id) => present.has(id))
  return kept.length === selection.size ? selection : new Set(kept)
}

/** The short label a need's pill reads in a row. */
export const NEED_LABELS: Record<string, string> = {
  question: '? question',
  'go-ahead': 'go-ahead',
  'fix-base': 'fix base',
  merge: 'merge',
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
