/**
 * A person's note on a plan or a node (stoat#119): a fact no poll can see, put on the record as a person's word. It
 * moves no status, so the page shows it beside what Stoat observed, never instead of it. People only: there is no
 * MCP twin, and an agent's notes ride its claim.
 */

export interface PersonNote {
  nodeId: string | null
  text: string
  links: string[]
  by: string
  at: string
}

/** Post a note on the plan (`node` null) or one of its nodes. */
export async function postNote(
  slug: string,
  node: string | null,
  text: string,
  by: string,
  fetchImpl: typeof fetch = fetch,
): Promise<{ ok: true } | { ok: false; reason: string }> {
  const plan = `/api/plans/${encodeURIComponent(slug)}`
  const url = node === null ? `${plan}/notes` : `${plan}/nodes/${encodeURIComponent(node)}/notes`
  try {
    const response = await fetchImpl(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text, links: linksIn(text), by }),
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The http(s) links a note's text names, so the Activity line can link the first one. */
export function linksIn(text: string): string[] {
  return [...new Set(text.match(/https?:\/\/[^\s)>\]]+/g) ?? [])]
}

/** A note as its tooltip says it: who, when, and what, marked as their word. */
export function noteTitle(note: PersonNote, when: (at: string) => string): string {
  return `${note.by}, ${when(note.at)} (a person's word, not observed):\n${note.text}`
}
