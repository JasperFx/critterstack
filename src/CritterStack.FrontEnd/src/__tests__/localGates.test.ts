import { describe, expect, it, vi } from 'vitest'
import { prAction } from '@/lib/prLine'
import { setGateStandIn } from '@/lib/repositoryLanes'
import type { LocalGate, PullRequest } from '@/stores/plans-store'

const pr = (over: Partial<PullRequest> = {}): PullRequest =>
  ({ number: 12, url: 'https://github.com/JasperFx/CritterWatch/pull/12', state: 'open', failingChecks: [], ...over }) as PullRequest

const gate = (over: Partial<LocalGate> = {}): LocalGate => ({
  name: 'CommitGate', command: './build.sh CommitGate', role: 'commit', primary: false, standsIn: true, state: 'passed', rerun: '', sentence: '', ...over,
})

describe('a gate standing in for CI', () => {
  it('reads the gate in place of CI', () => {
    expect(prAction([pr({ checks: 'failure' })], 'merge-on-green', [gate()])?.move).toBe('Merges on green')
    expect(prAction([pr({ checks: 'success' })], 'merge-on-green', [gate({ state: 'failed' })])?.move).toBe('CommitGate failed')
  })

  it('says a pass from an earlier commit is not this head', () => {
    expect(prAction([pr()], 'merge-on-green', [gate({ state: 'stale' })])?.move).toBe('CommitGate not run on this head')
  })

  it('reads CI as before when no person let a gate stand in', () => {
    expect(prAction([pr({ checks: 'failure' })], 'merge-on-green', [gate({ standsIn: false })])?.move).toBe('CI failing')
  })

  it('sends a person\'s word to the gate', async () => {
    const send = vi.fn().mockResolvedValue(new Response('{}'))

    await setGateStandIn('JasperFx/CritterWatch', 'CommitGate', false, 'Jeremy', send as unknown as typeof fetch)

    // A person's decision, so it carries the page's person header (critterstack#91).
    expect(send).toHaveBeenCalledWith('/api/repositories/JasperFx/CritterWatch/gates/CommitGate/stand-in?by=Jeremy',
      { method: 'DELETE', headers: { 'X-CritterStack-Person': 'critterstack' } })
  })
})
