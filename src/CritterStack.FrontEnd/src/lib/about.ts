/** What the server says about itself: `GET /api/about`. */
export interface AboutStatus {
  version: string
  docs: string
  releaseNotes: string
}

/** The About dialog's facts; null when the server has no `/api/about` (an older one) or cannot be reached. */
export async function loadAbout(fetchImpl: typeof fetch = fetch): Promise<AboutStatus | null> {
  try {
    const response = await fetchImpl('/api/about')
    return response.ok ? ((await response.json()) as AboutStatus) : null
  } catch {
    return null
  }
}
