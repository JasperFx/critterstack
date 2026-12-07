import { PERSON_HEADER } from '@/lib/voice'

/**
 * Speaking in the browser (critterstack#54): a page a person opted in, on any operating system and with no command configured, takes over the
 * machine's voice while it is open. The opt-in is a click, once per page load (a browser lets a page speak only after one). One tab speaks:
 * the opted-in tabs agree through localStorage which one holds the voice, and the holder renews the server's lease and reads out what the
 * server hands it, a sentence at a time, since Chrome cuts a long utterance off. Closing the page gives the voice back to the machine.
 */

export const BROWSER_VOICE_KEY = 'critterstack.voice.browser'

/** A tab that has not renewed its hold in this long has gone. */
export const HOLD_STALE_MS = 15_000

export interface Hold {
  tab: string
  at: number
}

export interface BrowserVoiceMessage {
  seq: number
  text: string
  speaker: string
  voice: string | null
  urgent: boolean
}

/** Whether this tab should hold the voice: nobody holds it, the holder went quiet, or it is this tab already. */
export function shouldHold(hold: Hold | null, me: string, now: number): boolean {
  return !hold || hold.tab === me || now - hold.at > HOLD_STALE_MS
}

/** A message as the browser says it: one sentence at a time, none longer than 180 characters. */
export function sentences(text: string, max = 180): string[] {
  const parts = text.split(/(?<=[.!?;])\s+/).map((x) => x.trim()).filter((x) => x.length > 0)
  return parts.flatMap((part) => {
    const out: string[] = []
    let rest = part
    while (rest.length > max) {
      const cut = rest.lastIndexOf(' ', max)
      const at = cut > max / 2 ? cut : max
      out.push(rest.slice(0, at).trim())
      rest = rest.slice(at).trim()
    }
    if (rest) out.push(rest)
    return out
  })
}

/** The browser's voice for an agent: the server's pick when this browser has a voice of that name, else one of its own by a stable hash. */
export function pickVoice(message: Pick<BrowserVoiceMessage, 'speaker' | 'voice'>, names: string[], perAgent: boolean): string | null {
  if (!perAgent || names.length === 0) return null
  if (message.voice && names.includes(message.voice)) return message.voice
  let hash = 17
  for (const c of message.speaker.toLowerCase()) hash = (hash * 31 + c.charCodeAt(0)) >>> 0
  return names[hash % names.length]!
}

// ------------------------------------------------------------------- the browser, reached without DOM types (the test tsconfig has none)

/** What the server answers for the page's messages. */
interface MessagesAnswer {
  messages: BrowserVoiceMessage[]
  last: number
}

interface Utterance {
  voice: unknown
  onend: (() => void) | null
  onerror: (() => void) | null
}

interface Synthesis {
  speak(utterance: Utterance): void
  cancel(): void
  getVoices(): { name: string }[]
}

const page = globalThis as unknown as {
  speechSynthesis?: Synthesis
  SpeechSynthesisUtterance?: new (text: string) => Utterance
  localStorage?: { getItem(key: string): string | null; setItem(key: string, value: string): void; removeItem(key: string): void }
  addEventListener?(type: string, listener: () => void): void
}

/** Whether this browser can speak at all. */
export function canSpeak(): boolean {
  return typeof page.speechSynthesis !== 'undefined' && typeof page.SpeechSynthesisUtterance === 'function'
}

function readHold(): Hold | null {
  try {
    const raw = page.localStorage?.getItem(BROWSER_VOICE_KEY)
    return raw ? (JSON.parse(raw) as Hold) : null
  } catch {
    return null
  }
}

function writeHold(hold: Hold | null): void {
  try {
    if (hold) page.localStorage?.setItem(BROWSER_VOICE_KEY, JSON.stringify(hold))
    else page.localStorage?.removeItem(BROWSER_VOICE_KEY)
  } catch {
    // A browser that keeps nothing still speaks in this tab.
  }
}

function say(text: string, voiceName: string | null): Promise<void> {
  const synthesis = page.speechSynthesis
  const Make = page.SpeechSynthesisUtterance
  if (!synthesis || !Make) return Promise.resolve()
  return sentences(text).reduce(
    (previous, sentence) => previous.then(() => new Promise<void>((resolve) => {
      const utterance = new Make(sentence)
      if (voiceName) utterance.voice = synthesis.getVoices().find((x) => x.name === voiceName) ?? null
      utterance.onend = () => resolve()
      utterance.onerror = () => resolve()
      synthesis.speak(utterance)
    })),
    Promise.resolve(),
  )
}

/**
 * This page as the machine's voice, once a person opted it in. `start` claims and speaks; `stop` gives the voice back. Every two seconds the
 * holding tab asks the server for what is new; every ten it renews its hold, here and on the server.
 */
export class BrowserVoice {
  readonly tab = `tab-${Math.random().toString(36).slice(2, 10)}`
  private timers: ReturnType<typeof setInterval>[] = []
  private after = 0
  private speaking = Promise.resolve()
  private perAgent = false

  constructor(private readonly fetchImpl: typeof fetch = fetch) {}

  get holds(): boolean {
    return readHold()?.tab === this.tab
  }

  async start(perAgent: boolean): Promise<void> {
    this.perAgent = perAgent
    await this.renew()
    // Begin after what is already there: a page that opts in reads out from now on.
    const first = await this.fetchImpl(`/api/voice/browser/messages?after=0`).then((x) => (x.ok ? (x.json() as Promise<MessagesAnswer>) : null)).catch(() => null)
    this.after = first?.last ?? 0
    this.timers.push(setInterval(() => void this.renew(), 10_000), setInterval(() => void this.poll(), 2_000))
    page.addEventListener?.('pagehide', () => void this.stop())
  }

  async stop(): Promise<void> {
    for (const timer of this.timers) clearInterval(timer)
    this.timers = []
    page.speechSynthesis?.cancel()
    if (this.holds) {
      writeHold(null)
      await this.fetchImpl(`/api/voice/browser?tab=${this.tab}`, { method: 'DELETE', headers: { [PERSON_HEADER]: 'critterstack' } }).catch(() => undefined)
    }
  }

  private async renew(): Promise<void> {
    if (!shouldHold(readHold(), this.tab, Date.now())) return
    writeHold({ tab: this.tab, at: Date.now() })
    await this.fetchImpl(`/api/voice/browser?tab=${this.tab}`, { method: 'POST', headers: { [PERSON_HEADER]: 'critterstack' } }).catch(() => undefined)
  }

  private async poll(): Promise<void> {
    if (!this.holds) return
    const answer = await this.fetchImpl(`/api/voice/browser/messages?after=${this.after}`).then((x) => (x.ok ? (x.json() as Promise<MessagesAnswer>) : null)).catch(() => null)
    if (!answer) return
    this.after = answer.last
    const names = page.speechSynthesis?.getVoices().map((x) => x.name) ?? []
    for (const message of answer.messages) {
      this.speaking = this.speaking.then(() => say(message.text, pickVoice(message, names, this.perAgent)))
    }
  }
}
