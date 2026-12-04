import { describe, expect, it } from 'vitest'
import { planNeedLine } from '../planNeedCounts'

/** critterstack#49: a Plans card says what the plan needs from you, read only from its status. */
describe('planNeedLine', () => {
  const needs = (stalled: boolean, actions: { kind: string; title: string; count: number }[]) =>
    ({ stalled, headline: stalled ? 'Nothing is running, and work is ready. To continue:' : 'Work is under way.', actions: actions.map((a) => ({ ...a, items: [] })) })

  it('counts each need group, and the broken cards, each with the lens that shows them', () => {
    const line = planNeedLine({
      needs: needs(false, [{ kind: 'merge', title: 'Merge', count: 4 }, { kind: 'person', title: 'Ready for you', count: 1 }]),
      nodes: [{ stance: 'broken' }, { stance: 'broken' }, { stance: 'you' }] as never,
    })

    expect(line.counts.map((x) => [x.label, x.lens])).toEqual([['merge 4', 'you'], ['your step 1', 'you'], ['broken 2', 'stuck']])
    expect(line.counts[0]!.tip).toContain('Merge: 4 cards owe a person this')
    expect(line.stalled).toBeNull()
  })

  it('says the stalled headline when the plan is stalled, and nothing when it owes nothing', () => {
    expect(planNeedLine({ needs: needs(true, [{ kind: 'bind', title: 'Bind an issue', count: 1 }]), nodes: [] }).stalled)
      .toBe('Nothing is running, and work is ready. To continue:')
    expect(planNeedLine({ needs: needs(false, []), nodes: [] })).toEqual({ counts: [], stalled: null })
    expect(planNeedLine(null)).toEqual({ counts: [], stalled: null })
  })
})
