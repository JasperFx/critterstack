import { describe, expect, it } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { useConnectionStore } from '../connection-store'

describe('connection store (critterstack#74)', () => {
  it('starts connecting, neutral, never the red of a lost connection before the hub has had a chance', () => {
    setActivePinia(createPinia())
    expect(useConnectionStore().status).toBe('connecting')
  })
})
