import type { BrokeBase } from '@/stores/plans-store'

/**
 * A node whose own merge turned its repository's default branch red (stoat#259, design #248 case 3.2): bobcat#819 moved Bobcat to
 * net11.0, main went red with NETSDK1045, and the card that did it read a calm done. The card leads its detail line with the server's
 * attribution in amber, the way a version diamond does (lib/versionSkew.ts), so the card's arithmetic height never moves.
 */

export interface BrokeNode {
  brokeBase?: BrokeBase | null
}

/** `merged #819 · main red since 7c438f1 (NETSDK1045, build)`, or null when the node broke nothing (or the server predates it). */
export function brokeBaseLine(node: BrokeNode): string | null {
  const broke = node.brokeBase
  if (!broke) return null

  const failing = [...new Set([...broke.tests, ...broke.checks])].slice(0, 3)
  return `merged #${broke.pr} · ${broke.branch} red since ${broke.commit.slice(0, 7)}${failing.length ? ` (${failing.join(', ')})` : ''}`
}

/** The card's detail line: the attribution first, then what came before it. */
export function withBrokeBase(node: BrokeNode, said: string): string {
  const line = brokeBaseLine(node)
  return line === null ? said : said ? `${line} — ${said}` : line
}

/** The tooltip: the line, and whether a fix node exists yet. */
export function brokeBaseTitle(node: BrokeNode): string | null {
  const broke = node.brokeBase
  const line = brokeBaseLine(node)
  if (!broke || line === null) return null

  return broke.fixNode
    ? `${line}. Its fix is ${broke.fixNode}.`
    : `${line}. Nothing fixes it yet: fix ${broke.branch} in a new PR, or add the node that will.`
}

/** What a runner row says about a repository, as far as the base fix's button needs it. */
interface RunnerRowLike {
  repository: string | null
  runner: { connected: boolean } | null
}

/**
 * The `fix-base` need's button (stoat#260): a person adds the fix node only while no runner is up in that repository. A runner there
 * adds the same node on its own within a poll, so the button would only race it.
 */
export function offersBaseFix(node: BrokeNode, runners: RunnerRowLike[] | null | undefined): boolean {
  const broke = node.brokeBase
  if (!broke || broke.fixNode) return false
  const repo = broke.repo.toLowerCase()
  return !(runners ?? []).some((row) => row.repository?.toLowerCase() === repo && row.runner?.connected)
}

/** The button's words. */
export const baseFixLabel = 'add the fix node'

/** The button's tooltip: what the node is, and that it still waits for a go-ahead. */
export function baseFixTitle(node: BrokeNode): string {
  const broke = node.brokeBase
  if (!broke) return ''
  return `No runner is up in ${broke.repo}, so nothing has proposed a fix. This adds the node a runner would: an unbound issue to fix ` +
    `${broke.branch} in a new PR (never a revert), ahead of the PRs the red holds. It still waits for your go-ahead.`
}

export type BaseFixSent = { ok: true; node: string; added: boolean } | { ok: false; reason: string }

/** Add the fix node as a person (`POST .../nodes/{id}/base-fix`); the server answers the existing fix when there is one already. */
export async function addBaseFix(plan: string, node: string, by: string, fetchImpl: typeof fetch = fetch): Promise<BaseFixSent> {
  const response = await fetchImpl(`/api/plans/${encodeURIComponent(plan)}/nodes/${encodeURIComponent(node)}/base-fix`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ by }),
  })
  const body = (await response.json().catch(() => null)) as { node?: string; added?: boolean; errors?: string[] } | null
  if (!response.ok) return { ok: false, reason: body?.errors?.join(' ') ?? `failed (${response.status})` }
  return { ok: true, node: body?.node ?? '', added: body?.added ?? false }
}
