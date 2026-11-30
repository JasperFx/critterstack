import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import PlanNeedsPanel from '../PlanNeedsPanel.vue'
import type { PlanNeeds } from '@/stores/plans-store'

/** stoat#260: while nothing fixes the red, the fix-base need carries a button that adds the fix node as a person. */
const needs: PlanNeeds = {
  stalled: false,
  headline: '1 thing needs you',
  actions: [{
    kind: 'fix-base', title: 'Fix a red default branch', count: 1,
    items: [{ label: 'bobcat-core-tfm: merged #819 · main red since 7c438f1 (build)', node: 'bobcat-core-tfm', link: 'https://github.com/JasperFx/bobcat/pull/819' }],
  }],
}

describe('PlanNeedsPanel', () => {
  it('carries the add-the-fix button only where the page offers it, and says which node', async () => {
    const offered = mount(PlanNeedsPanel, { props: { needs, addsBaseFix: () => true } })
    await offered.get('[data-test="need-add-base-fix"]').trigger('click')
    expect(offered.emitted('add-base-fix')).toEqual([['bobcat-core-tfm']])

    // A fix node exists already, or this is the ready board: no button.
    expect(mount(PlanNeedsPanel, { props: { needs, addsBaseFix: () => false } }).find('[data-test="need-add-base-fix"]').exists()).toBe(false)
    expect(mount(PlanNeedsPanel, { props: { needs } }).find('[data-test="need-add-base-fix"]').exists()).toBe(false)
  })
})
