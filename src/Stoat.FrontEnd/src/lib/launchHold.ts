/**
 * Why a ready node nobody is on is not free to be claimed: `go-ahead` (a person's go-ahead is still owed), `machine-resource`
 * (a resource the whole machine shares is full), `exclusive` (another node keeps the machine), `draining` (this exclusive node
 * waits for the machine to empty) — or `next`, when nothing holds it.
 */
export interface NodeLaunch {
  reason: 'go-ahead' | 'machine-resource' | 'exclusive' | 'draining' | 'next' | string
  detail: string
}

/**
 * The badge a ready card shows instead of "ready" when the machine holds it back, or null. Everything else the card already
 * says (its claim, its go-ahead).
 */
export function launchHold(node: { ready: boolean; launch?: NodeLaunch | null }): { kind: 'paused' | 'slot'; label: string; title: string } | null {
  const launch = node.launch
  if (!node.ready || !launch) return null

  // An exclusive node keeps the machine (stoat#221): every other node waits for it, and it waits for the machine to drain.
  if (launch.reason === 'exclusive') {
    return { kind: 'paused', label: 'machine reserved', title: launch.detail }
  }
  if (launch.reason === 'draining') {
    return { kind: 'slot', label: 'waiting to run alone', title: launch.detail }
  }

  // A resource the whole machine shares (stoat#191): another plan's or repository's heavy node holds it, a running gate included.
  if (launch.reason === 'machine-resource') {
    return { kind: 'slot', label: 'waiting for heavy work', title: launch.detail }
  }

  return null
}
