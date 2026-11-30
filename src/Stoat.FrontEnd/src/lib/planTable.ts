import type { NodeStatus } from '@/stores/plans-store'
import { isWorked } from '@/lib/cardMotion'

/**
 * The plan as a table (stoat#243): the board's cards as rows, with what needs a person at the top. Three groups: every card
 * that needs a person or is stuck (the ✋ and ⨯ classes, a question, a need), then the cards being worked (a claim, a running
 * gate, an open PR), then the rest, each group in the board's reading order (band by band, upstream first). Pure.
 */
export type TableGroup = 'attention' | 'active' | 'rest'

export const TABLE_GROUPS: { key: TableGroup; label: string; title: string }[] = [
  { key: 'attention', label: 'Needs you or stuck', title: 'A go-ahead, a merge, a partial, a question, a failed gate, a stalled claim or a hold' },
  { key: 'active', label: 'Being worked', title: 'Claimed, running, or with a PR open' },
  { key: 'rest', label: 'Everything else', title: 'Waiting and done, in band order' },
]

type Grouped = Pick<NodeStatus, 'stance' | 'needs' | 'question' | 'status' | 'claimedBy' | 'prs' | 'openPrs' | 'claimHealth' | 'kind' | 'checks' | 'landing'>

export function tableGroupOf(node: Grouped): TableGroup {
  if (node.stance === 'you' || node.stance === 'broken' || node.stance === 'held') return 'attention'
  if ((node.needs?.length ?? 0) > 0 || node.question) return 'attention'
  if (node.stance === 'moving' || isWorked(node as NodeStatus)) return 'active'
  if (node.status === 'running' || node.status === 'claimed' || node.claimedBy) return 'active'
  // A done card still landing its PR (stoat#261) is being worked like any open PR: what depends on it waits.
  if ((node.status !== 'done' || node.landing) && ((node.prs ?? []).some((p) => p.state === 'open' || p.state === 'draft') || (node.openPrs?.length ?? 0) > 0)) return 'active'
  return 'rest'
}

/** The rows, grouped, in reading order within each group; `order` is the board's reading order by page id. */
export function tableRows(order: string[], nodeById: Map<string, Grouped>, keep: (id: string) => boolean = () => true): { group: TableGroup; ids: string[] }[] {
  const groups = new Map<TableGroup, string[]>(TABLE_GROUPS.map((g) => [g.key, []]))
  for (const id of order) {
    const node = nodeById.get(id)
    if (!node || !keep(id)) continue
    groups.get(tableGroupOf(node))!.push(id)
  }
  return TABLE_GROUPS.map((g) => ({ group: g.key, ids: groups.get(g.key)! }))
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
