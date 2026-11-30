/**
 * What the Event Model's own tools could not decide (stoat#91): `wolverine scaffold --json` notices and
 * `bobcat import-event-model --json` callouts, pushed with `critterstack warnings push`. A warning is cleared by fixing it and
 * running the tool again, which is observed; a person can also dismiss one they checked and judged fine, which is kept
 * only while the tool still reports it.
 */

export interface ModelWarning {
  key: string
  tool: 'wolverine-scaffold' | 'bobcat-import' | string
  kind: string
  code: string
  slice: string
  message: string
  path: string | null
  fix: string | null
  aggregates: string[]
  events: string[]
  examples: string[]
  chapters: string[]
}

export interface ModelWarningDismissal {
  key: string
  source: string
  by: string
  at: string
  reason: string | null
}

export interface ModelWarningView {
  warning: ModelWarning
  source: string
  reportedAt: string
  dismissed: ModelWarningDismissal | null
}

export interface ModelWarningSource {
  source: string
  tool: string
  model: string | null
  reportedAt: string
  warnings: number
  dismissed: number
}

export interface ModelWarnings {
  sources: ModelWarningSource[]
  warnings: ModelWarningView[]
}

export const NO_WARNINGS: ModelWarnings = { sources: [], warnings: [] }

export async function fetchModelWarnings(fetchImpl: typeof fetch = fetch): Promise<ModelWarnings | null> {
  try {
    const response = await fetchImpl('/api/event-model-warnings')
    return response.ok ? ((await response.json()) as ModelWarnings) : null
  } catch {
    return null
  }
}

type Sent = { ok: true } | { ok: false; reason: string }

export async function dismissWarning(key: string, by: string, reason: string | null, fetchImpl: typeof fetch = fetch): Promise<Sent> {
  try {
    const response = await fetchImpl('/api/event-model-warnings/dismissals', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ key, by, reason }),
    })
    if (response.ok) return { ok: true }
    const refusal = (await response.json().catch(() => ({}))) as { errors?: string[] }
    return { ok: false, reason: refusal.errors?.join(' ') || `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

export async function restoreWarning(key: string, fetchImpl: typeof fetch = fetch): Promise<Sent> {
  try {
    const response = await fetchImpl(`/api/event-model-warnings/dismissals/${encodeURIComponent(key)}`, { method: 'DELETE' })
    return response.ok ? { ok: true } : { ok: false, reason: `HTTP ${response.status}` }
  } catch (e) {
    return { ok: false, reason: e instanceof Error ? e.message : 'request failed' }
  }
}

/** The warnings still asking something of a person: reported and not dismissed. */
export function open(warnings: ModelWarnings): ModelWarningView[] {
  return warnings.warnings.filter((x) => x.dismissed === null)
}

/** A slice's warnings, open first. Slice names join exactly, the way the canvas joins a plan's slice node. */
export function forSlice(warnings: ModelWarnings, slice: string | null | undefined): ModelWarningView[] {
  if (!slice) return []
  return warnings.warnings
    .filter((x) => x.warning.slice === slice)
    .sort((a, b) => Number(a.dismissed !== null) - Number(b.dismissed !== null))
}

/** A slice card's badge (stoat#91): its open warnings, and the words for its tooltip. Null when there are none. */
export function sliceBadge(warnings: ModelWarnings, slice: string | null | undefined): { count: number; title: string } | null {
  const waiting = forSlice(warnings, slice).filter((x) => x.dismissed === null)
  if (waiting.length === 0) return null
  return {
    count: waiting.length,
    title: waiting.map((x) => `${x.warning.code}: ${x.warning.message}`).join('\n\n') + '\n\nOpen the slice on the Event Model page to work through them.',
  }
}

/** Grouped by what they are about, slices first and the project's own last, as the page lists them. */
export function bySlice(views: ModelWarningView[]): { slice: string; warnings: ModelWarningView[] }[] {
  const groups = new Map<string, ModelWarningView[]>()
  for (const view of views) {
    const list = groups.get(view.warning.slice) ?? []
    list.push(view)
    groups.set(view.warning.slice, list)
  }
  return [...groups.entries()]
    .sort(([a], [b]) => (a === '' ? 1 : b === '' ? -1 : a.localeCompare(b)))
    .map(([slice, warnings]) => ({ slice, warnings }))
}

/** The tool, as a person names it. */
export function toolLabel(tool: string): string {
  return tool === 'wolverine-scaffold' ? 'wolverine scaffold' : tool === 'bobcat-import' ? 'bobcat import-event-model' : tool
}

/** What the evidence was, in a line: "from ApplicationReviewed · example 'Requesting a home check' · chapter ShelterReviewsApplication (not imported)". */
export function evidenceLine(warning: ModelWarning): string | null {
  const parts = [
    ...(warning.events.length > 0 ? [`from ${warning.events.join(', ')}`] : []),
    ...warning.examples.map((x) => `example '${x}'`),
    ...warning.chapters.map((x) => `chapter ${x} (not imported)`),
  ]
  return parts.length > 0 ? parts.join(' · ') : null
}
