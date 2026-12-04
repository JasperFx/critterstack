import type { NodeStatus } from '@/stores/plans-store'

/**
 * Finding a card on the plan page: by its id (`wv-hc-api-identity`), its title, or an issue or PR number (`5139`,
 * `#5139`, `wolverine#5139`, `JasperFx/wolverine#5139`), fuzzy on the id and title. Client side over the loaded plan, so a
 * 250-card plan answers as fast as a person types. Pure.
 */
export interface SearchCandidate {
  /** The card's id on this page: bare for the plan's own, `plan/id` for a borrowed one. */
  pageId: string
  node: Pick<NodeStatus, 'id' | 'title' | 'ref' | 'kind' | 'openPrs' | 'prs' | 'repository'> & { observedTitle?: string | null }
}

/** A row of the picker (components/NodePicker.vue): the card, and the lens that mutes it right now, for the row's note. */
export interface PickerCandidate {
  pageId: string
  node: NodeStatus
  mutedBy: string | null
}

export interface SearchHit {
  pageId: string
  score: number
  /** What matched, for the result's hint: `id`, `title`, `number`, `repository`. */
  on: 'id' | 'title' | 'number' | 'repository'
}

const NUMBER = /^(?:([\w.-]+(?:\/[\w.-]+)?)?#)?(\d+)$/

/** `owner/name` and the number a node binds or opens, each a way to find it by number. */
function numbersOf(node: SearchCandidate['node']): { repository: string; number: number }[] {
  const found: { repository: string; number: number }[] = []
  const bound = node.ref && /^([\w.-]+\/[\w.-]+)#(\d+)$/.exec(node.ref)
  if (bound) found.push({ repository: bound[1]!.toLowerCase(), number: Number(bound[2]) })
  const repository = (bound?.[1] ?? node.repository ?? '').toLowerCase()
  for (const pr of node.prs ?? []) {
    const url = /github\.com\/([\w.-]+\/[\w.-]+)\/pull\/(\d+)/.exec(pr.url)
    found.push({ repository: (url?.[1] ?? repository).toLowerCase(), number: pr.number })
  }
  for (const number of node.openPrs ?? []) found.push({ repository, number })
  return found
}

/** Whether a typed repository (`wolverine`, `jasperfx/wolverine`) names `owner/name`. */
function sameRepository(typed: string, repository: string): boolean {
  return typed.includes('/') ? typed === repository : repository.split('/').pop() === typed
}

/** The letters of `query` in order in `text`: a score that prefers them close together and early, or null. */
function fuzzy(query: string, text: string): number | null {
  if (query.length < 2) return null
  let at = -1
  let first = -1
  for (const ch of query) {
    at = text.indexOf(ch, at + 1)
    if (at < 0) return null
    if (first < 0) first = at
  }
  const span = at - first + 1
  return 300 - (span - query.length) * 5 - first
}

function textScore(query: string, text: string, exact: number): number | null {
  if (text === query) return exact
  if (text.startsWith(query)) return exact - 200 - (text.length - query.length) / 100
  const at = text.indexOf(query)
  if (at >= 0) {
    // A match at a word's start ranks above one inside a word.
    const wordStart = at === 0 || /[\s\-_./]/.test(text[at - 1]!)
    return exact - (wordStart ? 300 : 400) - at / 100
  }
  return fuzzy(query, text)
}

/** Every card the query finds, best first; cards that score alike keep the order they were given in (the board's). */
export function searchNodes(candidates: SearchCandidate[], query: string, limit = 20): SearchHit[] {
  const q = query.trim().toLowerCase()
  if (!q) return []

  const hits: SearchHit[] = []
  const number = NUMBER.exec(q)
  const words = q.split(/\s+/).filter(Boolean)

  candidates.forEach((candidate) => {
    const node = candidate.node
    const id = candidate.pageId.toLowerCase()
    // The title a person reads on the card, and the plan's own word, so either finds it (critterstack#34).
    const title = `${node.title} ${node.observedTitle ?? ''}`.toLowerCase()

    if (number) {
      const [, typed, digits] = number
      const n = Number(digits)
      if (numbersOf(node).some((x) => x.number === n && (!typed || sameRepository(typed, x.repository)))) {
        hits.push({ pageId: candidate.pageId, score: 2000, on: 'number' })
        return
      }
      if (typed) return
    }

    if (words.length > 1) {
      const haystack = `${id} ${title} ${(node.repository ?? '').toLowerCase()}`
      if (words.every((w) => haystack.includes(w))) hits.push({ pageId: candidate.pageId, score: 500, on: 'title' })
      return
    }

    const byId = textScore(q, id, 1000)
    const byTitle = textScore(q, title, 900)
    const byRepository = node.repository && node.repository.toLowerCase().split('/').pop() === q ? 50 : null
    const best = Math.max(byId ?? -Infinity, byTitle ?? -Infinity, byRepository ?? -Infinity)
    if (best === -Infinity) return
    hits.push({ pageId: candidate.pageId, score: best, on: best === byId ? 'id' : best === byTitle ? 'title' : 'repository' })
  })

  return hits
    .map((hit, order) => ({ hit, order }))
    .sort((a, b) => b.hit.score - a.hit.score || a.order - b.order)
    .slice(0, limit)
    .map((x) => x.hit)
}

/** The `?focus=` a link carries: focus a card without opening it. Opening is the `/nodes/{id}` route's. */
export function focusOf(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null
}
