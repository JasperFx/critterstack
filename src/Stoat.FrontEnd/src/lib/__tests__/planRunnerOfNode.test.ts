import { describe, expect, it } from 'vitest'
import { rowCommand, runnerOfNode, type PlanRunner } from '@/lib/planRunners'

function runner(runnerId: string, repository: string, overrides: Partial<PlanRunner> = {}): PlanRunner {
  return {
    runnerId, plan: 'p', projectDir: `/code/${runnerId}`, repository, host: 'box', pid: 1, state: 'waiting', connected: true,
    registeredAt: '2026-10-30T10:00:00Z', lastSeenAt: '2026-10-30T10:00:00Z', running: [], callouts: [], detail: null, commands: [], ...overrides,
  }
}

// stoat#198: a plan across repositories has a runner per repository, so a card's command must find the right one.
describe('runnerOfNode', () => {
  const fisher = runner('fisher', 'JasperFx/fisher', { registeredAt: '2026-10-30T12:00:00Z' })
  const polecat = runner('polecat', 'JasperFx/polecat', { running: ['p1'] })

  it('finds the runner working the node', () => {
    expect(runnerOfNode([fisher, polecat], 'p', { id: 'p1' })?.runnerId).toBe('polecat')
  })

  it('else the runner in the node\'s repository', () => {
    expect(runnerOfNode([fisher, polecat], 'p', { id: 'p2', repo: 'jasperfx/polecat' })?.runnerId).toBe('polecat')
  })

  it('never answers with a runner of another plan', () => {
    expect(runnerOfNode([runner('other', 'JasperFx/polecat', { plan: 'q' })], 'p', { id: 'x', repo: 'JasperFx/polecat' })).toBeNull()
  })
})

describe('rowCommand', () => {
  it('names the checkout the row wants', () => {
    expect(rowCommand('p', { repository: 'JasperFx/polecat' })).toContain('stoat run-plan p <a checkout of JasperFx/polecat> --watch')
  })
})
