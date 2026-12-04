import { beforeEach, describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useMemoriesStore } from '@/stores/memories-store'
import { holdsAny } from '@/lib/memoriesApi'

/** The Memories tab shows only once the store holds a memory, archived ones included (critterstack#57). */
describe('memories store', () => {
  beforeEach(() => setActivePinia(createPinia()))

  function facets(kinds: { value: string; count: number }[]) {
    return (() => Promise.resolve({ ok: true, json: () => Promise.resolve({ scopes: [], kinds, tags: [] }) } as Response)) as unknown as typeof fetch
  }

  it('asks the facets with archived ones counted, and holds none until one exists', async () => {
    const asked: string[] = []
    const store = useMemoriesStore()
    expect(store.any).toBeNull()

    await store.checkAny(((url: string) => {
      asked.push(url)
      return facets([])(url)
    }) as unknown as typeof fetch)

    expect(asked).toEqual(['/api/memories/facets?archived=true'])
    expect(store.any).toBe(false)

    await store.checkAny(facets([{ value: 'gotcha', count: 1 }]))
    expect(store.any).toBe(true)
  })

  it('shows the tab on the first memory_changed push', () => {
    const store = useMemoriesStore()
    store.notify({ memoryId: 'm', scope: 'global', change: 'recorded', by: 'a', at: '2026-12-03T00:00:00Z' })
    expect(store.any).toBe(true)
  })

  it('counts a memory by its kind', () => {
    expect(holdsAny({ scopes: [], kinds: [], tags: [] })).toBe(false)
    expect(holdsAny({ scopes: [], kinds: [{ value: 'decision', count: 2 }], tags: [] })).toBe(true)
  })
})
