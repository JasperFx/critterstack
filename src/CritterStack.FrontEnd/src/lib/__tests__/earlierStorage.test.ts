import { beforeEach, describe, expect, it } from 'vitest'
import { moveEarlierKeys, resetEarlierKeysMove } from '@/lib/earlierStorage'

/** A browser's settings under an earlier version's keys move to today's once (critterstack#72). ⚠️ Names the earlier keys: it tests the migration. */
function memory(entries: Record<string, string>): Storage {
  const map = new Map(Object.entries(entries))
  return {
    get length() { return map.size },
    clear: () => map.clear(),
    getItem: (key: string) => map.get(key) ?? null,
    key: (index: number) => [...map.keys()][index] ?? null,
    removeItem: (key: string) => void map.delete(key),
    setItem: (key: string, value: string) => void map.set(key, value),
  }
}

describe('earlier storage keys', () => {
  beforeEach(() => resetEarlierKeysMove())

  it('moves a name and the stalled-lens choice to today’s keys and removes the earlier ones', () => {
    const storage = memory({ 'stoat.by': 'jeremy', 'stoat.planLens.stalledDefault': 'off' })

    moveEarlierKeys(storage)

    expect(storage.getItem('critterstack.by')).toBe('jeremy')
    expect(storage.getItem('critterstack.planLens.stalledDefault')).toBe('off')
    expect(storage.length).toBe(2)
  })

  it('never overwrites a setting already made under today’s key', () => {
    const storage = memory({ 'critterstack.by': 'babu', 'stoat.by': 'jeremy', 'stoat.memories.by': 'someone' })

    moveEarlierKeys(storage)

    expect(storage.getItem('critterstack.by')).toBe('babu')
    expect(storage.length).toBe(1)
  })

  it('takes the memories screen’s name when it is the only one', () => {
    const storage = memory({ 'stoat.memories.by': 'jeremy' })

    moveEarlierKeys(storage)

    expect(storage.getItem('critterstack.by')).toBe('jeremy')
  })
})
