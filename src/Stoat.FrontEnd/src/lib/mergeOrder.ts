import type { MergeOrder } from '@/stores/plans-store'

/**
 * A dependent's merge says what it should follow (stoat#267, design #248 case 1.5): weasel#792 merged ahead of weasel#790, which it depends on, and
 * made the TFM move conflict. The server decides the order and the words (`NodeStatusView.MergeOrder`); this only renders them, leading the card's
 * detail line the way a version diamond does (lib/versionSkew.ts), so the card's arithmetic height never moves.
 */

interface OrderedNode {
  mergeOrder?: MergeOrder | null
}

/** `after #790 (weasel-tfm): this depends on it`, or null when nothing upstream is open (or the server predates it). */
export function mergeAfterLine(node: OrderedNode): string | null {
  return node.mergeOrder?.words ?? null
}

/** The card's detail line: what the merge should follow first, then what came before it. */
export function withMergeAfter(node: OrderedNode, said: string): string {
  const line = mergeAfterLine(node)
  return line === null ? said : said ? `${line} — ${said}` : line
}

/** Where a merge stands in its plan's order, for sorting; a node with none sorts after every ranked one. */
export function mergeRank(node: OrderedNode): number {
  return node.mergeOrder?.rank ?? Number.MAX_SAFE_INTEGER
}
