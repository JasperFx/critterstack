/**
 * A repository pill opens its plan at that repository's band (critterstack#76): `/plans/{slug}?repository={owner}/{name}`, and the
 * plan-level pill at the plan-level band (`?repository=(plan)`). One link wherever plan pills appear.
 */
export const PLAN_LEVEL_BAND = '(plan)'

export function bandLink(slug: string, repository: string | null): { name: string; params: { slug: string }; query: { repository: string } } {
  return { name: 'plan', params: { slug }, query: { repository: repository ?? PLAN_LEVEL_BAND } }
}

/** The band a link asks for: a repository, null for the plan-level band, or undefined when it asks for none. */
export function bandOf(query: unknown): string | null | undefined {
  const value = Array.isArray(query) ? query[0] : query
  if (typeof value !== 'string' || value.length === 0) return undefined
  return value === PLAN_LEVEL_BAND ? null : value
}

/** The pill's tip: where a click goes. */
export function bandLinkTip(repository: string | null): string {
  return repository ? `Opens the plan at ${repository}'s band` : 'Opens the plan at its plan-level band: slices, gates and publishes no one repository claims'
}
