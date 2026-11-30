import { afterEach, describe, expect, it } from 'vitest'
import { loadRunnersCollapsed, rowStateWord, saveRunnersCollapsed } from '@/lib/planRunners'

describe('a runner row in words', () => {
  afterEach(() => localStorage.clear())

  it('says a row\'s state the way a band header does (stoat#235)', () => {
    expect(rowStateWord('no-runner')).toBe('no runner')
    expect(rowStateWord('waiting-for-go-ahead')).toBe('waiting for go-ahead')
    expect(rowStateWord('paused')).toBe('paused')
  })

  it('folds a lone runner\'s panel until someone opens it, and remembers the choice (stoat#207)', () => {
    expect(loadRunnersCollapsed()).toBe(true)

    saveRunnersCollapsed(false)
    expect(loadRunnersCollapsed()).toBe(false)

    saveRunnersCollapsed(true)
    expect(loadRunnersCollapsed()).toBe(true)
  })
})
