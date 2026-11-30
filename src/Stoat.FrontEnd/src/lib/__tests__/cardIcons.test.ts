import { describe, expect, it } from 'vitest'
import { mergePolicyIcon, PersonIcon } from '@/lib/cardIcons'

describe('the icons a card carries', () => {
  it('gives merge policy icons of its own, never the person-step icon (stoat#238)', () => {
    expect(mergePolicyIcon('manual-review')).toBe('🔎')
    expect(mergePolicyIcon('merge-on-green')).toBe('🤖')
    expect(mergePolicyIcon(null)).toBe('🔎')
    expect([mergePolicyIcon('manual-review'), mergePolicyIcon('merge-on-green')]).not.toContain(PersonIcon)
  })
})
