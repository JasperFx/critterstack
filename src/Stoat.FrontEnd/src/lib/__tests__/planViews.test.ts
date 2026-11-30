import { describe, expect, it } from 'vitest'
import { PLAN_VIEWS, planViewOf, viewParam } from '@/lib/planViews'

describe('the plan page views (stoat#208)', () => {
  it('reads each view from the URL', () => {
    expect(PLAN_VIEWS.map((x) => planViewOf(x.key))).toEqual(['graph', 'table', 'activity', 'yaml'])
  })

  it('opens the graph when the URL says nothing, or names a view that is not there', () => {
    expect(planViewOf(undefined)).toBe('graph')
    expect(planViewOf('kanban')).toBe('graph')
    expect(planViewOf(['yaml', 'activity'])).toBe('graph')
  })

  it('leaves the default out of the URL', () => {
    expect(viewParam('graph')).toBeUndefined()
    expect(viewParam('activity')).toBe('activity')
  })
})
