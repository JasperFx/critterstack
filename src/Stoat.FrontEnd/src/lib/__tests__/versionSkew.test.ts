import { describe, expect, it } from 'vitest'
import { skewLine, withSkew } from '@/lib/versionSkew'

/**
 * stoat#231: Polecat 5.49.0 took JasperFx 2.100.1 mid-train while Wolverine pinned 2.100.0, and Wolverine's take card read
 * a calm done. The card leads with the warning.
 */
describe('skewLine', () => {
  const pin = { versionSkew: ['Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0'] }

  it('a repository pinning a package below what one of its upstream releases needs is never silent', () => {
    expect(skewLine(pin)).toBe('⚠ Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0')
    expect(withSkew(pin, 'pinned 2.100.0 (published 2.100.0)')).toBe(
      '⚠ Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0 — pinned 2.100.0 (published 2.100.0)',
    )
  })

  it('says nothing for a pin with no diamond, or a server that predates it', () => {
    expect(skewLine({ versionSkew: null })).toBeNull()
    expect(skewLine({})).toBeNull()
    expect(withSkew({ versionSkew: [] }, 'pinned 2.100.1')).toBe('pinned 2.100.1')
  })
})
