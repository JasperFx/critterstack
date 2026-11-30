import { describe, expect, it } from 'vitest'
import { setCiMode } from '../planRunners'

describe('turning a repository\'s CI off and on (stoat#224)', () => {
  it('posts off with who and why, and deletes to turn it back on', async () => {
    const calls: { url: string; method?: string }[] = []
    const fetchImpl = (async (url: string, init?: { method?: string }) => {
      calls.push({ url, method: init?.method })
      return { ok: true, json: async () => ({ changed: true }) }
    }) as unknown as typeof fetch

    expect(await setCiMode('JasperFx/wolverine', true, 'jeremy', 'Actions queue', fetchImpl)).toEqual({ ok: true })
    expect(await setCiMode('JasperFx/wolverine', false, 'jeremy', '', fetchImpl)).toEqual({ ok: true })

    expect(calls[0]).toEqual({ url: '/api/repositories/JasperFx/wolverine/ci-off?by=jeremy&reason=Actions+queue', method: 'POST' })
    expect(calls[1]).toEqual({ url: '/api/repositories/JasperFx/wolverine/ci-off?by=jeremy', method: 'DELETE' })
  })

  it('says why when the server refuses', async () => {
    const fetchImpl = (async () => ({ ok: false, status: 404, json: async () => ({ errors: ['no repository'] }) })) as unknown as typeof fetch
    expect(await setCiMode('JasperFx/nope', true, 'jeremy', '', fetchImpl)).toEqual({ ok: false, reason: 'no repository' })
  })
})
