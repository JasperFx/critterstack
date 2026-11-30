import type { NodeStatus } from '@/stores/plans-store'

/**
 * A band's "approve all" (stoat#235, a column's in stoat#127): one go-ahead per card in a set that can take one. Which cards can
 * is the server's call — `approvable` on each node, stamped by the status derivation next to `approvedForAgents` — so this page
 * never keeps a second copy of the rule. Only the plan's OWN cards: a borrowed card's go-ahead is its own plan's to give.
 */
export interface CardApprovals {
  /** Cards a person could approve now: bound issues, not done, with no go-ahead yet. */
  approvable: string[]
  /** Cards with a go-ahead that is still doing something (not done): what "withdraw all" takes back. */
  approved: string[]
}

export interface PlacedCard {
  id: string
  col: number
  row: number
}

/** The cards' go-aheads, in board order (column, then row). */
export function cardApprovals(placed: PlacedCard[], nodeById: Map<string, NodeStatus>, slug: string): CardApprovals {
  const result: CardApprovals = { approvable: [], approved: [] }
  for (const card of [...placed].sort((a, b) => a.col - b.col || a.row - b.row)) {
    const node = nodeById.get(card.id)
    if (!node || node.plan !== slug) continue
    if (node.approvable) result.approvable.push(node.id)
    else if (node.approvedForAgents && node.kind === 'issue' && node.status !== 'done') result.approved.push(node.id)
  }
  return result
}

/** "Approve 7 cards for agents: results-json, cell-converters, …?" — the go-ahead is a decision about each
 * issue's scope, so the person sees every card it covers. */
export function approvalPrompt(ids: string[]): string {
  return `Approve ${ids.length} ${ids.length === 1 ? 'card' : 'cards'} for agents: ${ids.join(', ')}?`
}

export function withdrawalPrompt(ids: string[]): string {
  return `Withdraw the go-ahead from ${ids.length} ${ids.length === 1 ? 'card' : 'cards'}: ${ids.join(', ')}? An agent already on one is not stopped.`
}

/** What the batch endpoint said it left alone, as one sentence, or null when it approved everything asked. */
export function skippedMessage(skipped: { node: string; reason: string }[] | undefined): string | null {
  if (!skipped?.length) return null
  return `Not approved: ${skipped.map((x) => `${x.node} (${x.reason})`).join(', ')}`
}
