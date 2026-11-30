import { describe, expect, it } from 'vitest'
import { addBaseFix, baseFixTitle, brokeBaseLine, brokeBaseTitle, offersBaseFix, withBrokeBase } from '@/lib/brokeBase'
import type { BrokeBase } from '@/stores/plans-store'

/**
 * stoat#259: bobcat#819 moved Bobcat to net11.0, main went red with NETSDK1045, and the card that did it read a calm done. The card
 * leads with which merge turned main red, in amber, on the detail line it already has.
 */
describe('brokeBaseLine', () => {
  const broke: BrokeBase = {
    repo: 'JasperFx/bobcat', branch: 'main', commit: '7c438f1aa0b1c2d3', pr: 819, url: 'https://github.com/JasperFx/bobcat/pull/819',
    checks: ['build', 'test'], tests: ['NETSDK1045'], since: '2026-11-11T09:00:00Z', fixNode: null,
  }

  it('a node whose merge turned main red never reads a calm done', () => {
    expect(brokeBaseLine({ brokeBase: broke })).toBe('merged #819 · main red since 7c438f1 (NETSDK1045, build, test)')
    expect(withBrokeBase({ brokeBase: broke }, 'closed')).toBe('merged #819 · main red since 7c438f1 (NETSDK1045, build, test) — closed')
    expect(brokeBaseTitle({ brokeBase: broke })).toContain('Nothing fixes it yet')
  })

  it('names the fix once one exists', () => {
    expect(brokeBaseTitle({ brokeBase: { ...broke, fixNode: 'bobcat-net11/bobcat-core-tfm-fix-main' } })).toContain('Its fix is bobcat-net11/bobcat-core-tfm-fix-main')
  })

  // stoat#260: with no runner up in the red repository, the need carries a button that adds the node a runner would.
  it('offers the fix node only while nothing fixes it and no runner is up there to propose it', () => {
    const none = { repository: 'JasperFx/bobcat', runner: null }
    const up = { repository: 'jasperfx/Bobcat', runner: { connected: true } }
    const gone = { repository: 'JasperFx/bobcat', runner: { connected: false } }
    const elsewhere = { repository: 'JasperFx/wolverine', runner: { connected: true } }

    expect(offersBaseFix({ brokeBase: broke }, [none])).toBe(true)
    expect(offersBaseFix({ brokeBase: broke }, [gone, elsewhere])).toBe(true)
    expect(offersBaseFix({ brokeBase: broke }, undefined)).toBe(true)
    expect(offersBaseFix({ brokeBase: broke }, [up])).toBe(false)
    expect(offersBaseFix({ brokeBase: { ...broke, fixNode: 'bobcat-net11/bobcat-core-tfm-fix-main' } }, [none])).toBe(false)
    expect(offersBaseFix({}, [none])).toBe(false)
    expect(baseFixTitle({ brokeBase: broke })).toContain('waits for your go-ahead')
  })

  it('adds the fix as the person and says what the server answered', async () => {
    let sent: { url: string; body: string } | null = null
    const fetchImpl = (async (url: string, init: { body: string }) => {
      sent = { url, body: init.body }
      return { ok: true, status: 200, json: async () => ({ node: 'bobcat-net11/bobcat-core-tfm-fix-main', added: true, held: [] }) }
    }) as unknown as typeof fetch

    expect(await addBaseFix('bobcat-net11', 'bobcat-core-tfm', 'Jeremy D. Miller', fetchImpl))
      .toEqual({ ok: true, node: 'bobcat-net11/bobcat-core-tfm-fix-main', added: true })
    expect(sent!.url).toBe('/api/plans/bobcat-net11/nodes/bobcat-core-tfm/base-fix')
    expect(JSON.parse(sent!.body)).toEqual({ by: 'Jeremy D. Miller' })

    const refused = (async () => ({ ok: false, status: 400, json: async () => ({ errors: ['nothing to fix'] }) })) as unknown as typeof fetch
    expect(await addBaseFix('p', 'n', 'j', refused)).toEqual({ ok: false, reason: 'nothing to fix' })
  })

  it('says nothing for a node that broke nothing, or a server that predates it', () => {
    expect(brokeBaseLine({ brokeBase: null })).toBeNull()
    expect(brokeBaseLine({})).toBeNull()
    expect(withBrokeBase({}, 'closed')).toBe('closed')
    expect(brokeBaseTitle({})).toBeNull()
  })
})
