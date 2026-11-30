/**
 * What a done gate proved (stoat#228): the commit its runs passed on, and whether the tree was dirty. A gate whose proof is
 * dirty is never a bare ✓: the card leads with this line, and the zoom says it under the title.
 */

export interface GateProof {
  commit: string
  dirty: boolean
}

interface ProvedNode {
  kind: string
  status: string
  proof?: GateProof | null
}

/** `proven at 96b9202 · dirty`, the server's own sentence; null for anything but a done gate with a proof.
 * A stale one (stoat#256) says it in its detail already, so its card leads with the server's sentence instead. */
export function proofLine(node: ProvedNode): string | null {
  if (node.kind !== 'test-run-gate' || node.status !== 'done' || !node.proof) return null

  const { commit, dirty } = node.proof
  return `proven at ${commit.slice(0, 7)}` + (dirty ? ' · dirty' : '')
}

/** Whether the proof claims less than a ✓ does: a dirty tree. */
export function proofWarns(node: ProvedNode): boolean {
  if (proofLine(node) === null) return false
  return node.proof!.dirty
}

/** The card's detail line: the proof first, so a one-line clamp still shows it, then what the evidence said. */
export function withProof(node: ProvedNode, said: string): string {
  const line = proofLine(node)
  return line === null ? said : said ? `${line} — ${said}` : line
}
