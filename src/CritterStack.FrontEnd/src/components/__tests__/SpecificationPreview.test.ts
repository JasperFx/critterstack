import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import SpecificationPreview from '../SpecificationPreview.vue'

/** A specification as written: its given / when / then lines, read aloud, with the status and rule when it has them. */
describe('SpecificationPreview', () => {
  it('shows the given, when and then lines the body states', () => {
    const wrapper = mount(SpecificationPreview, {
      props: {
        body: {
          status: 'Pending',
          givenEvents: [{ event: 'ShelterRegistered' }, { event: 'ShelterVerified' }],
          act: { kind: 'HttpRequest', method: 'POST', route: '/api/dogs', subject: 'AddDogListing' },
          outcomes: [{ kind: 'EventEmitted', subject: 'DogListingAdded' }],
        },
        rule: 'only a verified shelter lists dogs',
      },
    })

    const steps = wrapper.findAll('[data-testid="spec-preview-step"]').map(
      (li) => `${li.find('.bm-preview-keyword').text()} ${li.find('.bm-preview-text').text()}`,
    )
    expect(steps).toEqual([
      'given ShelterRegistered',
      'and ShelterVerified',
      'when POST /api/dogs AddDogListing',
      'then DogListingAdded',
    ])
    expect(wrapper.find('[data-testid="spec-preview-status"]').text()).toBe('pending')
    expect(wrapper.find('[data-testid="spec-preview-rule"]').text()).toBe('Rule: only a verified shelter lists dogs')
  })

  it('says so when a body states nothing it can show', () => {
    const wrapper = mount(SpecificationPreview, { props: { body: { status: 'Normal' } } })
    expect(wrapper.find('[data-testid="spec-preview-empty"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="spec-preview-status"]').exists()).toBe(false)
  })
})
