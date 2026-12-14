/**
 * The one error body (critterstack#90): every refusal the server writes is a ProblemDetails (`application/problem+json`) whose
 * `errors` member lists the reasons, Wolverine's own 400s and 404s included. Every reader of a refused response goes through here.
 */
export interface Refusal {
  errors?: string[]
  detail?: string | null
  title?: string | null
  status?: number
}

/** The reasons a refusal body gives: its `errors`, else its `detail`, else its `title`; empty when it says nothing. */
export function reasonsOf(body: unknown): string[] {
  if (!body || typeof body !== 'object') return []
  const refusal = body as Refusal
  if (Array.isArray(refusal.errors) && refusal.errors.length) return refusal.errors.filter((x) => typeof x === 'string' && x.length > 0)
  if (refusal.detail) return [refusal.detail]
  if (refusal.title) return [refusal.title]
  return []
}

/** The reasons a refused response gives, read from its body; `HTTP 409` (the status) when it gives none. */
export async function refusalReasons(response: Response): Promise<string[]> {
  const reasons = reasonsOf(await response.json().catch(() => null))
  return reasons.length ? reasons : [`HTTP ${response.status}`]
}

/** A refused response's reasons as one line. */
export async function refusalOf(response: Response, separator = ' '): Promise<string> {
  return (await refusalReasons(response)).join(separator)
}
