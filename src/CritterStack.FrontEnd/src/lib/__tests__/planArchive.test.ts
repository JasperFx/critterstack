import { describe, expect, it } from 'vitest'
import type { NodeStatus, PlanStatus } from '@/stores/plans-store'
import { archiveConsequences, archivePlan } from '../planArchive'

const node = (id: string, plan: string, overrides: Partial<NodeStatus> = {}) => ({ id, plan, claimedBy: null, claimHealth: null, ...overrides }) as NodeStatus
const status = (slug: string, title: string, nodes: NodeStatus[], borrowed: NodeStatus[] = []) =>
  ({ slug, title, color: '#123', nodes, ready: [], borrowed }) as unknown as PlanStatus

describe('archiving one plan (critterstack#76)', () => {
  it('names the active plans that borrow one of its nodes, and its live claims', () => {
    const statuses = {
      core: status('core', 'JasperFx core', [node('publish', 'core'), node('fix', 'core', { claimedBy: 'claude', claimHealth: 'held' })]),
      train: status('train', 'Release train', [node('bump', 'train')], [node('publish', 'core')]),
      docs: status('docs', 'Docs refresh', [node('write', 'docs')]),
    }
    expect(archiveConsequences('core', statuses)).toEqual({ dependents: ['Release train'], liveClaims: ['fix (claude)'] })
    expect(archiveConsequences('docs', statuses)).toEqual({ dependents: [], liveClaims: [] })
  })

  it('says the server’s refusal in its words', async () => {
    const refusing = (() => Promise.resolve({ ok: false, status: 409, json: () => Promise.resolve({ errors: ['train depends on core/publish'] }) })) as unknown as typeof fetch
    expect(await archivePlan('core', 'jeremy', refusing)).toEqual({ ok: false, reason: 'train depends on core/publish' })
  })
})
