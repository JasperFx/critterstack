import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import PlanBandHeader from '../PlanBandHeader.vue'
import type { CiOff } from '@/lib/ciMode'

function render(props: { ciApplies?: boolean; ciOff?: CiOff | null; approvable?: string[]; approved?: string[]; borrowedOnly?: boolean } = {}) {
  return mount(PlanBandHeader, {
    props: {
      plan: 'net11', repository: 'JasperFx/wolverine', done: 1, total: 4, ready: 2,
      approvals: { approvable: props.approvable ?? [], approved: props.approved ?? [] },
      ciApplies: props.ciApplies ?? true, ciOff: props.ciOff ?? null, borrowedOnly: props.borrowedOnly ?? false,
    },
  })
}

describe('PlanBandHeader', () => {
  it('says how much of the repository is done and ready', () => {
    const band = render({ approvable: ['a', 'b'] })

    expect(band.get('[data-test="band-done"]').text()).toBe('1/4 done')
    expect(band.get('[data-test="band-ready"]').text()).toBe('2 ready · 2 need a go-ahead')
  })

  it('says CI is on and turns it off for the repository', async () => {
    const band = render()

    const toggle = band.get('[data-test="row-ci"]')
    expect(toggle.text()).toBe('● CI on')
    expect(toggle.attributes('aria-pressed')).toBe('true')
    await toggle.trigger('click')

    expect(band.emitted('ci')).toEqual([['JasperFx/wolverine', true]])
  })

  it('says CI is off with why, and turns it back on', async () => {
    const band = render({ ciOff: { by: 'jeremy', at: '2026-11-05T10:00:00Z', sentence: 'CI is off for JasperFx/wolverine, set by jeremy.' } })

    const toggle = band.get('[data-test="row-ci"]')
    expect(toggle.text()).toBe('◯ CI off')
    expect(toggle.attributes('title')).toContain('set by jeremy')
    await toggle.trigger('click')

    expect(band.emitted('ci')).toEqual([['JasperFx/wolverine', false]])
  })

  it('offers no CI toggle on a band with no issue or pr card, or one of other plans’ cards', () => {
    expect(render({ ciApplies: false }).find('[data-test="row-ci"]').exists()).toBe(false)
    expect(render({ borrowedOnly: true }).find('[data-test="row-ci"]').exists()).toBe(false)
  })

  it('approves and withdraws every go-ahead in the band', async () => {
    const band = render({ approvable: ['a', 'b'], approved: ['c'] })

    await band.get('[data-test="band-approve"]').trigger('click')
    await band.get('[data-test="band-withdraw"]').trigger('click')

    expect(band.emitted('approve')).toEqual([[['a', 'b']]])
    expect(band.emitted('withdraw')).toEqual([[['c']]])
  })
})
