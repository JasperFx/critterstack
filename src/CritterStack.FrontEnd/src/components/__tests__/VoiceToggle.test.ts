import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import VoiceToggle from '../VoiceToggle.vue'

/** The top bar's spoken-updates control (critterstack#53). */
describe('VoiceToggle', () => {
  afterEach(() => vi.unstubAllGlobals())

  function serve(state: Record<string, unknown>) {
    const calls: string[] = []
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      calls.push(`${init?.method ?? 'GET'} ${url}`)
      const on = url.includes('/on') ? true : url.includes('/off') ? false : state.on
      return Promise.resolve({ ok: true, json: () => Promise.resolve({ ...state, on }) } as Response)
    })
    return calls
  }

  it('is off by default and turns on at a click, offering to mute for an hour', async () => {
    const calls = serve({ on: false, mutedUntil: null, available: true, voice: 'say {text}', speaking: false, waiting: 0, by: null, at: null })
    const toggle = mount(VoiceToggle)
    await flushPromises()

    expect(toggle.find('[data-testid="voice-toggle"]').attributes('data-on')).toBe('false')
    expect(toggle.find('[data-testid="voice-mute"]').exists()).toBe(false)

    await toggle.find('[data-testid="voice-toggle"]').trigger('click')
    await flushPromises()

    expect(calls.some((x) => x.startsWith('POST /api/voice/on'))).toBe(true)
    expect(toggle.find('[data-testid="voice-toggle"]').attributes('data-on')).toBe('true')
    expect(toggle.find('[data-testid="voice-mute"]').text()).toBe('mute 1h')
  })
})
