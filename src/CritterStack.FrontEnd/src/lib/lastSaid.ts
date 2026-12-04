import { formatRelative } from '@/composables/time'

/** What a session last said (critterstack#66): its last line of text, from the transcript tail, as the server keeps it in memory. */
export interface LastSaid {
  text: string
  at: string
}

/** `said 4m ago: Batch 8 is pushed…`, or null when the server has read no line of the session's text since it started. */
export function lastSaidWords(said: LastSaid | null | undefined, now: number = Date.now()): string | null {
  if (!said?.text) return null
  const ago = formatRelative(said.at, now)
  return `said ${ago ?? 'earlier'}: ${said.text}`
}
