import { describe, expect, it } from 'vitest'
import { shownTitle, titleIsObserved, titleTooltip } from '../nodeTitle'

describe('nodeTitle (critterstack#34)', () => {
  it('shows the observed title when the plan gave the node none', () => {
    const node = { id: 'wv-6128', title: 'wv-6128', observedTitle: 'Kafka listener recovers after a broker restart' }
    expect(shownTitle(node)).toBe('Kafka listener recovers after a broker restart')
    expect(titleIsObserved(node)).toBe(true)
    expect(titleTooltip(node)).toContain('wv-6128')
  })

  it('never puts the observed title over the plan\'s own', () => {
    const node = { id: 'wv-6128', title: 'Recover the Kafka listener', observedTitle: 'Kafka listener recovers after a broker restart' }
    expect(shownTitle(node)).toBe('Recover the Kafka listener')
    expect(titleIsObserved(node)).toBe(false)
  })

  it('shows the id before the first observation', () => {
    expect(shownTitle({ id: 'wv-6128', title: 'wv-6128', observedTitle: null })).toBe('wv-6128')
    expect(shownTitle({ id: 'wv-6128', title: 'wv-6128', observedTitle: '  ' })).toBe('wv-6128')
  })
})
