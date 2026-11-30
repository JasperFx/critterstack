import type { NodeStatus } from '@/stores/plans-store'
import type { RunState } from '@/stores/runs-store'
import { gateProgress, type GateProgress } from '@/lib/gateProgress'
import { failureChip, runningRun, stepTally, type StepTally } from '@/lib/gateSteps'
import { shownDetail } from '@/lib/cardMotion'
import { proofWarns, withProof } from '@/lib/gateProof'
import { skewLine, withSkew } from '@/lib/versionSkew'
import { brokeBaseLine, brokeBaseTitle, withBrokeBase } from '@/lib/brokeBase'
import { mergeAfterLine, withMergeAfter } from '@/lib/mergeOrder'
import { withBlockers } from '@/lib/stances'

/**
 * The card's progress parts (stoat#273, #246's "one card, two pages"): what NodeCardBody.vue draws from a `NodeStatus`
 * alone, so the plan board and the Agents page read one answer. Nothing here is page state and nothing derives a status:
 * every word is the server's `NodeStatus`, the run store's live count, or a sentence built from them.
 */

/**
 * A running gate's live count (stoat#99): the run store's, which SignalR keeps current, else the snapshot the status
 * carried. The gate's own run when it declares no steps; the running step's run when it does (stoat#157). Null for
 * anything not running a Bobcat run. `runById` is the run store's lookup.
 */
export function liveProgress(node: NodeStatus, runById: (runId: string) => RunState | undefined): GateProgress | null {
  if (node.kind !== 'test-run-gate' || node.status !== 'running') return null
  if (node.runId) return gateProgress(runById(node.runId), node.progress)
  const running = runningRun(node.steps)
  return running ? gateProgress(runById(running.runId), running.progress) : null
}

/** A gate's steps tallied (stoat#157): the card's "3 of 12 steps, 1 failed" while one runs, the compact tally otherwise. */
export function gateTally(node: NodeStatus): StepTally | null {
  return node.kind === 'test-run-gate' ? stepTally(node.steps) : null
}

/** The live bar's fill. */
export function progressWidth(progress: GateProgress): string {
  return progress.total ? `${Math.min(100, Math.round((progress.done / progress.total) * 100))}%` : '0%'
}

/**
 * Whether a gate card needs its extra row: declared steps, a live count, or a gate with no steps saying what kind of red
 * it is (stoat#269). The row takes a line from the detail (`is-short`), so the card's arithmetic height never changes.
 */
export function gateRow(node: NodeStatus, progress: GateProgress | null): boolean {
  return node.kind === 'test-run-gate' && (!!node.steps?.length || progress !== null || failureChip(node) !== null)
}

/**
 * Only the two claim states worth interrupting someone over get a badge. "held" is the normal case and "unlinked" is what
 * every claim looked like before the session poller existed: neither is news.
 */
export function claimAlarm(node: NodeStatus): string | null {
  return node.claimHealth === 'stalled' || node.claimHealth === 'orphaned' ? node.claimHealth : null
}

/** A moment as the page's lines say it: "Nov 12, 09:30". */
export function historyWhen(at: string): string {
  return new Date(at).toLocaleString(undefined, {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit',
  })
}

/** The detail line as the card shows it: the broke-base attribution, the merge order, the skew, the proof and the blockers, then the detail. */
export function detailText(node: NodeStatus): string {
  return withBrokeBase(node, withMergeAfter(node, withSkew(node, withProof(node, withBlockers(node, shownDetail(node))))))
}

/** The detail line's tooltip: the broke-base sentence on its own line, then the rest. */
export function detailTitle(node: NodeStatus): string {
  return [brokeBaseTitle(node), withMergeAfter(node, withSkew(node, withProof(node, withBlockers(node, shownDetail(node)))))].filter(Boolean).join('\n')
}

/** Whether the detail line reads amber: a dirty or behind proof, a skewed pin, a red base this merged, or a merge that should wait. */
export function detailWarns(node: NodeStatus): boolean {
  return proofWarns(node) || skewLine(node) !== null || brokeBaseLine(node) !== null || mergeAfterLine(node) !== null
}
