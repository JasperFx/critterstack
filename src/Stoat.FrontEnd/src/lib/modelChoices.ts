/**
 * The models the console holds, for the Event Model page's picker (critterstack#58): `GET /api/event-model/models`, each with
 * its slice count, its halves, its newest push and the repositories its halves came from.
 */
export interface ModelChoice {
  name: string
  slices: number
  halves: number
  lastPushedAt: string
  repositories: string[]
  /** The model a bare `GET /api/event-model` serves: the one pushed last. */
  current: boolean
  /** How many of its halves are flagged stale. */
  stale: number
}

export async function fetchModelChoices(fetchImpl: typeof fetch = fetch): Promise<ModelChoice[] | null> {
  try {
    const response = await fetchImpl('/api/event-model/models')
    return response.ok ? ((await response.json()) as ModelChoice[]) : null
  } catch {
    return null
  }
}

/**
 * The name a person reads for a model. critterstack's own model keeps its stored name `Stoat` (the Event Model's name is an
 * identity the spec halves and the assembly attribute must match), and is shown as critterstack.
 */
export function displayModelName(name: string | null | undefined): string {
  if (!name) return ''
  return name === 'Stoat' ? 'critterstack' : name
}

/** The picker's groups: by repository (a model pushed from several is listed under each), then models no push placed. */
export function groupChoices(choices: ModelChoice[]): { label: string; models: ModelChoice[] }[] {
  const groups = new Map<string, ModelChoice[]>()
  for (const choice of choices) {
    const keys = choice.repositories.length > 0 ? choice.repositories : ['']
    for (const key of keys) {
      if (!groups.has(key)) groups.set(key, [])
      groups.get(key)!.push(choice)
    }
  }
  return [...groups.entries()]
    .sort(([a], [b]) => (a === '' ? 1 : b === '' ? -1 : a.localeCompare(b)))
    .map(([key, models]) => ({ label: key === '' ? 'No repository named' : key, models }))
}

/**
 * Whether a run is evidence for a model: one of its scenarios (or a row's method) is a specification the model binds. Choosing
 * a run is filtered to these, so a model is coloured only by its own suites.
 */
export function runSpeaksFor(
  scenarios: Record<string, { uid?: string; parentSpecId?: string | null }>,
  identities: Set<string>,
): boolean {
  for (const [uid, scenario] of Object.entries(scenarios)) {
    if (identities.has(uid) || (scenario.parentSpecId && identities.has(scenario.parentSpecId))) return true
  }
  return false
}
