import { describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import SessionLimitsBar from '@/components/SessionLimitsBar.vue'
import PlanBandHeader from '@/components/PlanBandHeader.vue'
import { setSessionLimit } from '@/lib/sessionLimits'
import type { SessionLimit } from '@/stores/plans-store'

const limit = (over: Partial<SessionLimit>): SessionLimit => ({
  scope: 'machine', limit: 0, inUse: 0, by: 'Jeremy', at: '2026-10-31T12:00:00Z', full: true,
  sentence: 'Held: the machine is on hold, set by Jeremy: PushGate', ...over,
})

describe('session limits (stoat#197)', () => {
  it('says the reason for the hold', () => {
    const bar = mount(SessionLimitsBar, { props: { limits: [limit({})] } })

    expect(bar.text()).toContain('set by Jeremy: PushGate')
    expect(bar.get('[data-test="limit-lift"]').text()).toBe('Release')
  })

  it('offers to clear a limit that is not a hold', () => {
    const bar = mount(SessionLimitsBar, { props: { limits: [limit({ scope: 'JasperFx/marten', limit: 2, full: false, sentence: 'JasperFx/marten allows 2 sessions' })] } })

    expect(bar.get('[data-test="limit-lift"]').text()).toBe('Clear')
  })

  it('a refused limit never reads as one that landed', async () => {
    const refused = vi.fn().mockResolvedValue(new Response('{}', { status: 403 }))

    const sent = await setSessionLimit({ repository: null, limit: 0, by: 'Jeremy' }, refused as unknown as typeof fetch)

    expect(sent).toEqual({ ok: false, reason: 'HTTP 403' })
  })

  it('holds a repository from its band header (stoat#235)', async () => {
    const head = mount(PlanBandHeader, {
      props: {
        plan: 'p', repository: 'JasperFx/marten', runner: null, done: 0, total: 2, ready: 1,
        approvals: { approvable: [], approved: [] }, limit: null, borrowedOnly: false,
        row: { repository: 'JasperFx/marten', state: 'running', detail: '', ready: 1, awaitingGoAhead: 0, working: [], runner: null },
      },
    })

    await head.get('[data-test="row-hold"]').trigger('click')

    expect(head.emitted('hold')).toEqual([['JasperFx/marten']])
  })

  it('says a held repository on its band header, and offers no second hold', () => {
    const head = mount(PlanBandHeader, {
      props: {
        plan: 'p', repository: 'JasperFx/marten', runner: null, done: 0, total: 2, ready: 1,
        approvals: { approvable: [], approved: [] }, borrowedOnly: false,
        limit: limit({ scope: 'JasperFx/marten', sentence: 'Held: JasperFx/marten is on hold, set by Jeremy: heavy gate' }),
        row: { repository: 'JasperFx/marten', state: 'held', detail: '', ready: 1, awaitingGoAhead: 0, working: [], runner: null },
      },
    })

    expect(head.get('[data-test="band-held"]').attributes('title')).toContain('heavy gate')
    expect(head.find('[data-test="row-hold"]').exists()).toBe(false)
  })
})
