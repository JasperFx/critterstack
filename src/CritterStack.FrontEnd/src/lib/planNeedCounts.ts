import type { PlanStatus } from '@/stores/plans-store'
import { NEED_LABELS } from '@/lib/planTable'

/**
 * What a plan needs from a person, as a Plans card and row say it (critterstack#49): each need group the plan page's panel lists, as
 * a count, and how many cards are broken, each linking to the plan with the lens that shows them. Read only from what the server
 * derived on `PlanStatusView` (`needs`, each node's `stance`), so a card can never disagree with the plan page.
 */
export interface PlanNeedCount {
  /** `merge 4`: the need's short word and how many. */
  label: string
  count: number
  /** The plan page's lens that shows these cards: `you` for a person's need, `stuck` for broken. */
  lens: 'you' | 'stuck'
  /** What the count means, in a sentence: the tooltip. */
  tip: string
}

export interface PlanNeedLine {
  counts: PlanNeedCount[]
  /** The plan's stalled headline, when it is stalled: work is ready and nothing is running. */
  stalled: string | null
}

export function planNeedLine(status: Pick<PlanStatus, 'needs' | 'nodes'> | null | undefined): PlanNeedLine {
  if (!status) return { counts: [], stalled: null }

  const counts: PlanNeedCount[] = (status.needs?.actions ?? [])
    .filter((action) => action.count > 0)
    .map((action) => {
      const word = (NEED_LABELS[action.kind] ?? action.kind).replace(/^\? /, '')
      return {
        label: `${word} ${action.count}`,
        count: action.count,
        lens: 'you' as const,
        tip: `${action.title}: ${action.count} ${action.count === 1 ? 'card owes' : 'cards owe'} a person this. Opens the plan in the ✋ You lens.`,
      }
    })

  const broken = status.nodes.filter((node) => node.stance === 'broken').length
  if (broken > 0) {
    counts.push({
      label: `broken ${broken}`,
      count: broken,
      lens: 'stuck',
      tip: `${broken} ${broken === 1 ? 'card is' : 'cards are'} broken: a failed gate, red CI, a conflict, a stalled or orphaned claim. Opens the plan in the ⨯ Stuck lens.`,
    })
  }

  return { counts, stalled: status.needs?.stalled ? status.needs.headline : null }
}
