import { describe, expect, it } from 'vitest'
import { bobcatUiHref, bobcatUiReachable, bobcatUiUrl } from '../bobcatUi'

describe('bobcat ui (stoat#128)', () => {
  it('is on 5525, the port every Bobcat publisher probes, not Stoat', () => {
    expect(bobcatUiUrl).toBe('http://localhost:5525')
  })

  it('keeps the path, so a run or a specification opens on the same page there', () => {
    expect(bobcatUiHref('/runs/run-9')).toBe('http://localhost:5525/runs/run-9')
    expect(bobcatUiHref('runs')).toBe('http://localhost:5525/runs')
  })

  it('is reachable when something answers, opaque or not', async () => {
    const answered = (async () => ({ type: "opaque" })) as unknown as typeof fetch
    expect(await bobcatUiReachable(answered)).toBe(true)
  })

  it('is not reachable when nothing does', async () => {
    const refused = (async () => {
      throw new TypeError('Failed to fetch')
    }) as unknown as typeof fetch
    expect(await bobcatUiReachable(refused)).toBe(false)
  })
})
