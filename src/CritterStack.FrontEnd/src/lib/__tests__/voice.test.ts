import { describe, expect, it } from 'vitest'
import { muteVoice, PERSON_HEADER, turnVoice, unmuteVoice, voiceIcon, voiceTitle, type VoiceStatus } from '../voice'

/** Spoken updates' top bar control (critterstack#53): a person's, so every switch sends the header only critterstack's own page can. */
const status = (overrides: Partial<VoiceStatus> = {}): VoiceStatus => ({
  on: true, mutedUntil: null, available: true, voice: 'say {text}', speaking: true, waiting: 0, by: 'jeremy', at: null, ...overrides,
})

function recording() {
  const calls: { url: string; method: string; headers: Record<string, string> }[] = []
  const fetchImpl = ((url: string, init?: RequestInit) => {
    calls.push({ url, method: init?.method ?? 'GET', headers: (init?.headers ?? {}) as Record<string, string> })
    return Promise.resolve({ ok: true, json: () => Promise.resolve(status()) } as Response)
  }) as typeof fetch
  return { calls, fetchImpl }
}

describe('the voice switch', () => {
  it('turns on, off, mutes for an hour and unmutes, each as a person at this machine', async () => {
    const { calls, fetchImpl } = recording()

    await turnVoice(true, 'jeremy', fetchImpl)
    await turnVoice(false, 'jeremy', fetchImpl)
    await muteVoice(60, 'jeremy', fetchImpl)
    await unmuteVoice('jeremy', fetchImpl)

    expect(calls.map((x) => `${x.method} ${x.url}`)).toEqual([
      'POST /api/voice/on?by=jeremy',
      'POST /api/voice/off?by=jeremy',
      'POST /api/voice/mute?minutes=60&by=jeremy',
      'DELETE /api/voice/mute?by=jeremy',
    ])
    expect(calls.every((x) => x.headers[PERSON_HEADER] === 'critterstack')).toBe(true)
  })

  it('says whether it speaks, is muted, is off, or has no voice here', () => {
    expect(voiceIcon(status())).toBe('🔊')
    expect(voiceIcon(status({ mutedUntil: '2026-12-07T13:00:00Z' }))).toBe('🔕')
    expect(voiceIcon(status({ on: false }))).toBe('🔇')
    expect(voiceIcon(status({ available: false }))).toBe('🔇')

    expect(voiceTitle(status({ mutedUntil: '2026-12-07T13:00:00Z' }), new Date('2026-12-07T12:30:00Z'))).toBe('Spoken updates are muted for 30 more minutes')
    expect(voiceTitle(status({ available: false, voice: 'no voice: set CritterStack:Voice:Command' }))).toContain('this machine has no voice')
    expect(voiceTitle(null)).toContain('does not say')
  })
})
