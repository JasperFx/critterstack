import { describe, expect, it, vi } from 'vitest'
import { renamePlan, titleChanged, titleProblem } from '@/lib/planRename'

describe('renaming a plan', () => {
  it('refuses an empty title and says why', () => {
    expect(titleProblem('   ')).toBe('A plan needs a title.')
    expect(titleProblem('New')).toBeNull()
  })

  it('never sends a title that is unchanged once trimmed', () => {
    expect(titleChanged('  Old ', 'Old')).toBe(false)
    expect(titleChanged('', 'Old')).toBe(false)
    expect(titleChanged('New', 'Old')).toBe(true)
  })

  it('patches the header with the trimmed title and who changed it, never the slug', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(new Response(null, { status: 200 }))
    const sent = await renamePlan('critter-stack-net11', '  .NET 11 train ', 'jeremy', fetchImpl)

    expect(sent).toEqual({ ok: true })
    const [url, init] = fetchImpl.mock.calls[0]
    expect(url).toBe('/api/plans/critter-stack-net11')
    expect(init.method).toBe('PATCH')
    expect(JSON.parse(init.body)).toEqual({ title: '.NET 11 train', by: 'jeremy' })
  })

  it('says what the server refused', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(new Response(JSON.stringify({ errors: ['no such plan'] }), { status: 400 }))
    expect(await renamePlan('gone', 'x', 'jeremy', fetchImpl)).toEqual({ ok: false, reason: 'no such plan' })
  })
})
