import { afterEach, describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ActorName from '../ActorName.vue'
import { currentActor, isAnonymous } from '@/lib/actor'

/** The docs walkthrough (2026-10-27): the name every control records is set once, in the topbar. */
describe('ActorName', () => {
  afterEach(() => localStorage.clear())

  it('records what is typed as the name every write carries, kept in this browser', async () => {
    const field = mount(ActorName)
    await field.find('input').setValue('jeremy')

    expect(currentActor()).toBe('jeremy')
    expect(localStorage.getItem('stoat.by')).toBe('jeremy')
  })

  it('shows a name the memories screen set before, and the anonymous name is never shown as a name', async () => {
    localStorage.setItem('stoat.memories.by', 'babu')
    const before = mount(ActorName)
    await flushPromises()
    expect(before.findComponent({ name: 'ElInput' }).props('modelValue')).toBe('babu')

    localStorage.clear()
    const nobody = mount(ActorName)
    await flushPromises()
    expect(nobody.findComponent({ name: 'ElInput' }).props('modelValue')).toBe('')
    expect(currentActor()).toBe('critterstack-ui')
  })

  it('never shows the anonymous name an earlier Stoat recorded either', () => {
    expect(isAnonymous('critterstack-ui')).toBe(true)
    expect(isAnonymous('stoat-ui')).toBe(true)
    expect(isAnonymous('jeremy')).toBe(false)
  })
})
