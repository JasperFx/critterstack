import { describe, expect, it } from 'vitest'
import { linksIn, noteTitle, postNote } from '@/lib/planNotes'

/** stoat#119: a person's note on a plan or a node, posted as their word. */
describe('plan notes', () => {
  it('posts a node note to the node and a plan note to the plan, with who and the links it names', async () => {
    const calls: { url: string; body: unknown }[] = []
    const send = async (url: string, init?: RequestInit) => {
      calls.push({ url, body: JSON.parse(String(init!.body)) })
      return new Response('{}', { status: 200 })
    }

    await postNote('outbox', 'fix', 'Merged by hand: https://github.com/JasperFx/wolverine/pull/5044.', 'jeremy', send as typeof fetch)
    await postNote('outbox', null, 'Waiting on RavenDB.', 'jeremy', send as typeof fetch)

    expect(calls).toEqual([
      {
        url: '/api/plans/outbox/nodes/fix/notes',
        body: { text: 'Merged by hand: https://github.com/JasperFx/wolverine/pull/5044.', links: ['https://github.com/JasperFx/wolverine/pull/5044.'], by: 'jeremy' },
      },
      { url: '/api/plans/outbox/notes', body: { text: 'Waiting on RavenDB.', links: [], by: 'jeremy' } },
    ])
  })

  it('says why a refused note was refused', async () => {
    const send = async () => new Response(JSON.stringify({ errors: ["plan 'outbox' has no node 'ghost'"] }), { status: 400 })
    expect(await postNote('outbox', 'ghost', 'x', 'jeremy', send as typeof fetch)).toEqual({ ok: false, reason: "plan 'outbox' has no node 'ghost'" })
  })

  it('finds each link once, and marks a note as a person\'s word', () => {
    expect(linksIn('see https://a.example/x and (https://b.example/y) and https://a.example/x')).toEqual(['https://a.example/x', 'https://b.example/y'])
    expect(noteTitle({ nodeId: 'fix', text: 'Done by hand.', links: [], by: 'jeremy', at: 'x' }, () => 'Oct 15'))
      .toBe("jeremy, Oct 15 (a person's word, not observed):\nDone by hand.")
  })
})
