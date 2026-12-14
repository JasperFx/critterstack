import { describe, expect, it } from 'vitest'
import {
  diffStat, fetchNodeDetail, fetchNodeGitHub, leaseWords, liveNode, neighbourName, nodeControl, nodeRunLabel, opensZoom,
  pullRequestFacts, visibleComments, type GitHubPullRequestText,
} from '@/lib/nodeDetail'
import type { NodeStatus, PlanStatus } from '@/stores/plans-store'

/** The node modal's reads, its controls, and the small decisions it makes about what to show. */
function respond(status: number, body: unknown) {
  return Promise.resolve({ ok: status >= 200 && status < 300, status, json: () => Promise.resolve(body) } as Response)
}

function pr(overrides: Partial<GitHubPullRequestText> = {}): GitHubPullRequestText {
  return {
    number: 5044, title: 'Send inline', body: null, url: 'https://github.com/o/r/pull/5044', state: 'open', review: null,
    mergeable: null, mergeState: null, additions: 120, deletions: 14, changedFiles: 6, base: 'main', head: 'inline',
    checks: [], commentCount: 0, comments: [], ...overrides,
  }
}

describe('nodeDetail', () => {
  it('reads the detail and the GitHub text from the node routes, escaping both parts', async () => {
    const urls: string[] = []
    const fetchImpl = ((url: string) => {
      urls.push(url)
      return respond(200, { readiness: 'ready' })
    }) as unknown as typeof fetch

    expect(await fetchNodeDetail('outbox', 'a b', fetchImpl)).toEqual({ ok: true, value: { readiness: 'ready' } })
    await fetchNodeGitHub('outbox', 'fix', false, fetchImpl)
    await fetchNodeGitHub('outbox', 'fix', true, fetchImpl)

    expect(urls).toEqual(['/api/plans/outbox/nodes/a%20b', '/api/plans/outbox/nodes/fix/github', '/api/plans/outbox/nodes/fix/github?refresh=true'])
  })

  it('says a 404 is no such node, and never throws on a dead backend', async () => {
    expect(await fetchNodeDetail('outbox', 'ghost', (() => respond(404, {})) as unknown as typeof fetch)).toEqual({ ok: false, reason: 'no such node' })
    expect(await fetchNodeDetail('outbox', 'fix', (() => Promise.reject(new Error('offline'))) as unknown as typeof fetch)).toEqual({ ok: false, reason: 'offline' })
  })

  it('sends a control as the card does: a body on POST, ?by= on DELETE, and the refusal in words', async () => {
    const sent: { url: string; method: string; body?: string }[] = []
    const people: (string | undefined)[] = []
    const fetchImpl = ((url: string, init: { method: string; body?: string; headers?: Record<string, string> }) => {
      sent.push({ url, method: init.method, body: init.body })
      people.push(init.headers?.['X-CritterStack-Person'])
      return url.includes('reverify') ? respond(400, { errors: ['not done'] }) : respond(200, {})
    }) as unknown as typeof fetch

    expect(await nodeControl('outbox', 'fix', 'merge', 'POST', 'jeremy', { by: 'jeremy' }, fetchImpl)).toEqual({ ok: true })
    await nodeControl('outbox', 'fix', 'allow-asserted', 'DELETE', 'jeremy', undefined, fetchImpl)
    expect(await nodeControl('outbox', 'green', 'reverify', 'POST', 'jeremy', undefined, fetchImpl)).toEqual({ ok: false, reason: 'not done' })

    expect(sent).toEqual([
      { url: '/api/plans/outbox/nodes/fix/merge', method: 'POST', body: '{"by":"jeremy"}' },
      { url: '/api/plans/outbox/nodes/fix/allow-asserted?by=jeremy', method: 'DELETE', body: undefined },
      { url: '/api/plans/outbox/nodes/green/reverify?by=jeremy', method: 'POST', body: undefined },
    ])
    // Every control is a person's decision, so each carries the page's person header (critterstack#91).
    expect(people).toEqual(['critterstack', 'critterstack', 'critterstack'])
  })

  it('finds the live card in its home plan only, never a borrowed copy', () => {
    const fix = { id: 'fix', plan: 'outbox' } as NodeStatus
    const statuses = {
      outbox: { nodes: [fix], borrowed: [] },
      release: { nodes: [], borrowed: [fix] },
    } as unknown as Record<string, PlanStatus>

    expect(liveNode(statuses, 'outbox', 'fix')).toBe(fix)
    expect(liveNode(statuses, 'release', 'fix')).toBeNull()
    expect(liveNode(statuses, 'nowhere', 'fix')).toBeNull()
  })

  it('collapses comments to the most recent few until expanded', () => {
    expect(visibleComments([1, 2, 3, 4, 5], false)).toEqual([3, 4, 5])
    expect(visibleComments([1, 2, 3, 4, 5], true)).toEqual([1, 2, 3, 4, 5])
    expect(visibleComments([1, 2], false)).toEqual([1, 2])
  })

  it('says a PR in the PR line vocabulary, conflicts first', () => {
    expect(diffStat(pr())).toBe('+120 −14 in 6 files')
    expect(diffStat(pr({ changedFiles: 1 }))).toBe('+120 −14 in 1 file')
    expect(pullRequestFacts(pr({ review: 'changes_requested', mergeable: 'conflicting' }))).toEqual(['open', 'review: changes requested', 'conflicts with main'])
    expect(pullRequestFacts(pr({ mergeState: 'behind', mergeable: 'mergeable' }))).toEqual(['open', 'behind main'])
    expect(pullRequestFacts(pr({ mergeable: 'mergeable' }))).toEqual(['open', 'mergeable'])
  })

  it('names a neighbour from where the modal stands, bare in its own plan', () => {
    expect(neighbourName({ plan: 'outbox', id: 'fix' }, 'outbox')).toBe('fix')
    expect(neighbourName({ plan: 'outbox', id: 'fix' }, 'release')).toBe('outbox/fix')
  })

  it('opens the zoom for a click on the card itself, never on one of its buttons or links', () => {
    const on = (inside: boolean) => ({ closest: () => (inside ? {} : null) })
    expect(opensZoom(on(false))).toBe(true)
    expect(opensZoom(on(true))).toBe(false)
    expect(opensZoom(null)).toBe(true)
  })
})

describe('a node’s runs and its claim’s lease (critterstack#16)', () => {
  it('names a run by its suite, then the step and unit it ran for', () => {
    expect(nodeRunLabel({ suite: 'CoreTests', step: null, unit: null })).toBe('CoreTests')
    expect(nodeRunLabel({ suite: 'CoreTests', step: 'http', unit: null })).toBe('CoreTests (step http)')
    expect(nodeRunLabel({ suite: 'CoreTests', step: 'http', unit: 'Core.Tests.net10.0' })).toBe('CoreTests (step http, Core.Tests.net10.0)')
    expect(nodeRunLabel({ suite: 'CoreTests', step: null, unit: 'Core.Tests.net11.0' })).toBe('CoreTests (Core.Tests.net11.0)')
  })

  it('says how long a live lease has left, and nothing for one that is not live', () => {
    const now = Date.parse('2026-10-16T09:00:00Z')
    expect(leaseWords('2026-10-16T09:25:00Z', true, now)).toBe('lease runs out in 25m')
    expect(leaseWords('2026-10-16T10:40:00Z', true, now)).toBe('lease runs out in 1h 40m')
    expect(leaseWords('2026-10-16T11:00:00Z', true, now)).toBe('lease runs out in 2h')
    expect(leaseWords('2026-10-16T08:59:00Z', true, now)).toBe('lease runs out now')
    expect(leaseWords('2026-10-16T09:25:00Z', false, now)).toBeNull()
  })
})
