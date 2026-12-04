import { describe, expect, it } from 'vitest'
import { loadAbout } from '../about'

const respond = (status: number, body: unknown) => () =>
  Promise.resolve({ ok: status < 400, status, json: () => Promise.resolve(body) } as Response)

describe('about', () => {
  it('reads what the server says about itself', async () => {
    const about = await loadAbout(respond(200, { version: '0.6.0', docs: 'https://docs', releaseNotes: 'https://notes' }))
    expect(about).toEqual({ version: '0.6.0', docs: 'https://docs', releaseNotes: 'https://notes' })
  })

  it('is null for a server that cannot be reached or has no About route', async () => {
    expect(await loadAbout(() => Promise.reject(new Error('down')))).toBeNull()
    expect(await loadAbout(respond(404, {}))).toBeNull()
  })
})
