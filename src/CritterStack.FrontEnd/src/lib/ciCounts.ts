import type { CheckCounts } from '@/stores/plans-store'

/**
 * A pull request's CI counted, in the card's few characters: what passed, failed and is still
 * running, of the total. Zero counts are left out, so a green PR reads "4/4" and a busy one
 * "1✓ 1✕ 2⟳ /4". Counts come from the GitHub sweep's memory (never the store), so they lag GitHub
 * by up to a sweep.
 */
export function ciShort(counts: CheckCounts): string {
  if (counts.passed === counts.total) return `${counts.total}/${counts.total}`

  const parts = [
    counts.passed > 0 ? `${counts.passed}✓` : null,
    counts.failed > 0 ? `${counts.failed}✕` : null,
    counts.running > 0 ? `${counts.running}⟳` : null,
  ].filter((x) => x !== null)

  return `${parts.join(' ')} /${counts.total}`
}

/** The same counts in words, for a tooltip or a sentence. */
export function ciWords(counts: CheckCounts): string {
  const parts = [
    `${counts.passed} passed`,
    counts.failed > 0 ? `${counts.failed} failed` : null,
    counts.running > 0 ? `${counts.running} running` : null,
  ].filter((x) => x !== null)

  return `${parts.join(', ')} of ${counts.total} checks`
}

/** Is CI still going? Then the page is worth refreshing sooner than its slow backstop. */
export function ciRunning(node: { checks: string | null; checkCounts?: CheckCounts | null }): boolean {
  if (node.checkCounts) return node.checkCounts.running > 0
  return node.checks === 'pending' || node.checks === 'expected'
}
