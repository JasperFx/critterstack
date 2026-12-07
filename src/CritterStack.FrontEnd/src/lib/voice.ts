/**
 * The machine's voice (critterstack#53): agents' progress reports with `speak: true`, read out one at a time by the server while a person
 * has it on. Switching it is a person's at this machine: these calls send the header critterstack's own page sends
 * (`X-CritterStack-Person`), which a page on another site cannot. No agent can turn it on.
 */

export interface VoiceStatus {
  on: boolean
  mutedUntil: string | null
  /** This machine has a voice: a command configured, or Windows' own. */
  available: boolean
  /** The voice in words, or why there is none. */
  voice: string
  /** On, not muted and available: reports are being read out. */
  speaking: boolean
  waiting: number
  by: string | null
  at: string | null
  /** The supervisor events said aloud, by kind (critterstack#54). */
  events?: string[]
  /** A page holds the voice and speaks in the browser. */
  inBrowser?: boolean
  /** The voices agents are given, one each; empty: one voice for all. */
  voices?: string[]
  quietHours?: string | null
  quiet?: boolean
}

/** The kinds of supervisor event the voice can say, in the order the menu lists them, with what each means. */
export const VOICE_EVENT_KINDS: { kind: string; label: string }[] = [
  { kind: 'question', label: 'a question for you' },
  { kind: 'failure', label: 'a gate, run or progress failed' },
  { kind: 'ci', label: 'CI finished on a pull request' },
  { kind: 'published', label: 'a package published' },
]

/** Which events the voice says, a person's choice (critterstack#54). */
export async function setVoiceEvents(kinds: string[], by: string, fetchImpl: typeof fetch = fetch): Promise<VoiceStatus | null> {
  const response = await fetchImpl('/api/voice/events', {
    method: 'PUT',
    headers: { [PERSON_HEADER]: 'critterstack', 'Content-Type': 'application/json' },
    body: JSON.stringify({ events: kinds, by }),
  })
  return response.ok ? ((await response.json()) as VoiceStatus) : null
}

export const PERSON_HEADER = 'X-CritterStack-Person'

/** An hour: what the top bar's mute mutes for. */
export const MUTE_MINUTES = 60

export async function loadVoice(fetchImpl: typeof fetch = fetch): Promise<VoiceStatus | null> {
  try {
    const response = await fetchImpl('/api/voice')
    return response.ok ? ((await response.json()) as VoiceStatus) : null
  } catch {
    return null
  }
}

async function send(route: string, method: string, by: string, fetchImpl: typeof fetch): Promise<VoiceStatus | null> {
  const response = await fetchImpl(`${route}${route.includes('?') ? '&' : '?'}by=${encodeURIComponent(by)}`, {
    method,
    // The header's value says nothing; being able to send it is what marks critterstack's own page. Never the name, which may not be ASCII.
    headers: { [PERSON_HEADER]: 'critterstack' },
  })
  return response.ok ? ((await response.json()) as VoiceStatus) : null
}

export function turnVoice(on: boolean, by: string, fetchImpl: typeof fetch = fetch): Promise<VoiceStatus | null> {
  return send(on ? '/api/voice/on' : '/api/voice/off', 'POST', by, fetchImpl)
}

export function muteVoice(minutes: number, by: string, fetchImpl: typeof fetch = fetch): Promise<VoiceStatus | null> {
  return send(`/api/voice/mute?minutes=${minutes}`, 'POST', by, fetchImpl)
}

export function unmuteVoice(by: string, fetchImpl: typeof fetch = fetch): Promise<VoiceStatus | null> {
  return send('/api/voice/mute', 'DELETE', by, fetchImpl)
}

/** The toggle's glyph: 🔊 speaking, 🔕 muted, 🔇 off or no voice. */
export function voiceIcon(status: VoiceStatus | null): string {
  if (!status || !status.on || !status.available) return '🔇'
  return status.mutedUntil ? '🔕' : '🔊'
}

/** What the toggle's tip says. */
export function voiceTitle(status: VoiceStatus | null, now: Date = new Date()): string {
  if (!status) return 'Spoken updates: this server does not say'
  if (status.quiet) return `Spoken updates: quiet hours (${status.quietHours}), nothing is said`
  if (!status.available) return `Spoken updates: ${status.on ? 'on' : 'off'}, but this machine has no voice (${status.voice})`
  if (!status.on) return 'Spoken updates are off: agents that report with speak are not read out. Click to turn them on.'
  if (status.mutedUntil) {
    const minutes = Math.max(1, Math.round((new Date(status.mutedUntil).getTime() - now.getTime()) / 60_000))
    return `Spoken updates are muted for ${minutes} more minute${minutes === 1 ? '' : 's'}`
  }
  return `Spoken updates are on (${status.voice}): agents' reports are read out one at a time. Click to turn them off.`
}
