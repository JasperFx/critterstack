import { describe, expect, it } from 'vitest'
import { halfLabel, halfOrigin, removeHalf, staleBanner, staleHalves, type EventModelHalf } from '@/lib/modelHalves'

/** The producers' halves, a stale one flagged and never dropped, and a person removing one. */
describe('model halves', () => {
  const half = (over: Partial<EventModelHalf>): EventModelHalf => ({
    source: 'default', model: 'CritterCrush', publishedAt: 'x', slices: 3, merged: true, stale: null, ...over,
  })

  it("flags only a merged half: one naming another model is not in this canvas at all", () => {
    const halves = [
      half({ source: 'specs', stale: 'last pushed 20 days before the newest half of CritterCrush' }),
      half({ source: 'old', model: 'Wallets', merged: false, stale: null }),
      half({}),
    ]
    expect(staleHalves(halves).map((x) => x.source)).toEqual(['specs'])
  })

  it('says in the banner which half, why, and that it is still in the model', () => {
    expect(staleBanner([half({ source: 'specs', stale: 'last pushed 20 days before the newest half of CritterCrush' })]))
      .toBe('specs was last pushed 20 days before the newest half of CritterCrush, and is still in this model. If an old build left it behind, remove it.')
    expect(staleBanner([])).toBeNull()
    expect(staleBanner([half({ source: 'a', stale: 's' }), half({ source: 'b', stale: 's' })])).toContain('2 halves (a, b)')
  })

  it("names the default source as the host's export", () => {
    expect(halfLabel(half({}))).toBe("the host's export (default)")
    expect(halfLabel(half({ source: 'CritterCrush-Specs' }))).toBe('CritterCrush-Specs')
  })

  it('removes a half by its source, in its own model', async () => {
    const calls: { url: string; method?: string }[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, method: init?.method })
      return new Response(null, { status: 204 })
    }
    expect(await removeHalf({ source: 'CritterCrush-Specs', model: 'Critter Crush' }, send as typeof fetch)).toEqual({ ok: true })
    expect(calls).toEqual([{ url: '/api/event-model/CritterCrush-Specs?name=Critter%20Crush', method: 'DELETE' }])
    expect(await removeHalf({ source: 'x', model: 'm' }, (async () => new Response(null, { status: 404 })) as typeof fetch)).toEqual({ ok: false, reason: 'it is already gone' })
  })

  it('says where a half was pushed from when its producer said, and nothing when it did not', () => {
    expect(halfOrigin(half({ repository: 'JasperFx/wallets', branch: 'main', root: '/code/wallets' }))).toBe('JasperFx/wallets on main at /code/wallets')
    expect(halfOrigin(half({ root: '/code/old-clone' }))).toBe('at /code/old-clone')
    expect(halfOrigin(half({}))).toBeNull()
  })
})
