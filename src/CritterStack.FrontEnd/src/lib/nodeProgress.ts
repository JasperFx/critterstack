import type { Progress } from '@/lib/progress'

/**
 * What a node's card shows of the progress tied to it (critterstack#51): the newest running progress reported for that node of this
 * plan, by its last report. A finished one stays in the zoom's list, not on the card. Description only, as every progress is.
 */
export function progressByNode(progress: Progress[], plan: string): Map<string, Progress> {
  const byNode = new Map<string, Progress>()
  for (const item of progress) {
    if (item.plan !== plan || !item.node || item.state !== 'running') continue
    const held = byNode.get(item.node)
    if (!held || item.reportedAt > held.reportedAt) byNode.set(item.node, item)
  }
  return byNode
}

/** How often the plan page reads its progress: often while some of it runs, rarely otherwise. */
export const PROGRESS_POLL_RUNNING_MS = 10_000
export const PROGRESS_POLL_QUIET_MS = 30_000
