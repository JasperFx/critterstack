import { describe, expect, it } from 'vitest'
import type { NodeStatus } from '@/stores/plans-store'
import { actionFor, issueLink, nodeActions, prLink } from '@/lib/nodeActions'

function node(overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id: 'docs', kind: 'issue', title: 'Docs', status: 'open', ready: true, ref: 'JasperFx/marten#3302', detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null, checks: null,
    claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null, approvedForAgents: null,
    merge: null, plan: 'train', color: '#0ea5e9', unblocks: 0, unblocksPlans: [],
    ...overrides,
  } as NodeStatus
}

const context = (n: NodeStatus, extra: { borrowed?: boolean; restartable?: boolean; hasMergePolicy?: boolean } = {}) =>
  nodeActions({ node: n, borrowed: false, restartable: false, hasMergePolicy: false, ...extra })

describe('a card\'s actions from the keyboard (stoat#252)', () => {
  it('a gives the go-ahead exactly where the card offers its button', () => {
    expect(actionFor(context(node()), 'approve')!.enabled).toBe(true)
    expect(actionFor(context(node()), 'withdraw')!.enabled).toBe(false)
  })

  it('never gives a go-ahead the card would not, and says why', () => {
    expect(actionFor(context(node({ kind: 'test-run-gate' })), 'approve')!.why).toBe('only an issue node takes a go-ahead')
    expect(actionFor(context(node({ status: 'done' })), 'approve')!.why).toBe('it is done')
    expect(actionFor(context(node({ forPerson: true })), 'approve')!.enabled).toBe(false)
    expect(actionFor(context(node(), { borrowed: true }), 'approve')!.why).toContain("train's card")
    expect(actionFor(context(node({ approvedForAgents: { by: 'jeremy', at: '2026-11-12T10:00:00Z' } } as never)), 'approve')!.why).toBe('jeremy already gave it')
  })

  it('withdraws only a go-ahead there is', () => {
    const approved = node({ approvedForAgents: { by: 'jeremy', at: '2026-11-12T10:00:00Z' } } as never)
    expect(actionFor(context(approved), 'withdraw')!.enabled).toBe(true)
  })

  it('c accepts partial work only on a partial card', () => {
    expect(actionFor(context(node()), 'partial')!.why).toBe('no worker reported leaving anything out')
    const partial = node({ status: 'partial', partial: { leftOut: ['docs'], by: 'w', at: 'x', label: 'partial 3/4' } })
    expect(actionFor(context(partial), 'partial')!.enabled).toBe(true)
    expect(actionFor(context(partial), 'partial')!.label).toBe('Accept partial 3/4')
  })

  it('m follows the card\'s merge pill, r its restart button, . its question', () => {
    expect(actionFor(context(node()), 'merge')!.enabled).toBe(false)
    expect(actionFor(context(node(), { hasMergePolicy: true }), 'merge')!.label).toBe('Merge on green')
    expect(actionFor(context(node({ merge: 'merge-on-green' }), { hasMergePolicy: true }), 'merge')!.label).toBe('Back to manual review')
    expect(actionFor(context(node()), 'restart')!.enabled).toBe(false)
    expect(actionFor(context(node(), { restartable: true }), 'restart')!.enabled).toBe(true)
    expect(actionFor(context(node()), 'answer')!.why).toBe('no agent is asking anything')
  })

  it('e expedites what the card lets a person expedite', () => {
    expect(actionFor(context(node({ expeditable: true })), 'expedite')!.label).toBe('Expedite')
    expect(actionFor(context(node({ expedited: { by: 'jeremy', at: 'x' } } as never)), 'expedite')!.label).toBe('Take the expedite back')
    expect(actionFor(context(node()), 'expedite')!.enabled).toBe(false)
  })

  it('p opens the open PR first, i the issue', () => {
    const withPrs = node({ prs: [{ number: 10, url: 'u10', state: 'merged' }, { number: 11, url: 'u11', state: 'open' }] as never })
    expect(prLink(withPrs)).toBe('u11')
    expect(prLink(node({ openPrs: [3303] }))).toBe('https://github.com/JasperFx/marten/pull/3303')
    expect(prLink(node())).toBeNull()
    expect(issueLink(node())).toBe('https://github.com/JasperFx/marten/issues/3302')
    expect(actionFor(context(node({ ref: null })), 'issue')!.why).toBe('it is not bound to an issue yet')
  })

  it('offers accepting a gate\'s stale pass exactly where the card does, with no key of its own (stoat#256)', () => {
    const stale = node({ kind: 'test-run-gate', status: 'stale', stalePass: 'dirty' })
    const accept = context(stale).find((a) => a.id === 'accept-stale')!
    expect(accept.enabled).toBe(true)
    expect(accept.key).toBeNull()
    expect(context(stale, { borrowed: true }).find((a) => a.id === 'accept-stale')!.enabled).toBe(false)

    const accepted = node({ kind: 'test-run-gate', status: 'done', stalePassAccepted: { by: 'jeremy', at: 'x' } })
    expect(context(accepted).map((a) => a.id)).toContain('take-back-stale')
    expect(context(accepted).map((a) => a.id)).not.toContain('accept-stale')

    // A gate a re-verify made stale is not a pass anyone can accept: it is to be run again.
    expect(context(node({ kind: 'test-run-gate', status: 'stale' })).map((a) => a.id)).not.toContain('accept-stale')
  })

  it('offers the base fix only where the card offers its button, and never on a key (stoat#260)', () => {
    expect(context(node()).map((a) => a.id)).not.toContain('base-fix')
    const offered = nodeActions({ node: node(), borrowed: false, restartable: false, hasMergePolicy: false, offersBaseFix: true })
    const fix = offered.find((a) => a.id === 'base-fix')!
    expect(fix.enabled).toBe(true)
    expect(fix.key).toBeNull()
    expect(nodeActions({ node: node(), borrowed: true, restartable: false, hasMergePolicy: false, offersBaseFix: true }).map((a) => a.id)).not.toContain('base-fix')
  })

  it('the menu has the actions with no key too, and none of the plan\'s own on a borrowed card', () => {
    expect(context(node()).map((a) => a.id)).toContain('edit')
    expect(context(node(), { borrowed: true }).map((a) => a.id)).not.toContain('edit')
  })
})
