/**
 * The plan page's views (stoat#208): one switcher over one plan, and the choice rides the URL as `?view=` so a link opens
 * straight onto it. Graph is the default and leaves the URL clean. Table since stoat#243.
 */
export const PLAN_VIEWS = [
  { key: 'graph', label: 'Graph' },
  { key: 'table', label: 'Table' },
  { key: 'activity', label: 'Activity' },
  { key: 'yaml', label: 'YAML' },
] as const

export type PlanViewKey = (typeof PLAN_VIEWS)[number]['key']

/** The view a URL's `?view=` names; anything else, a stale link included, is the default. */
export function planViewOf(value: unknown): PlanViewKey {
  return PLAN_VIEWS.find((x) => x.key === value)?.key ?? 'graph'
}

/** What `?view=` says for a view: nothing for the default. */
export function viewParam(view: PlanViewKey): string | undefined {
  return view === 'graph' ? undefined : view
}
