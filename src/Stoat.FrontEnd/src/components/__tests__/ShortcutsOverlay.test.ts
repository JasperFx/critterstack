import { describe, expect, it } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ShortcutsOverlay from '@/components/ShortcutsOverlay.vue'
import { SHORTCUTS } from '@/lib/keyboard'

/** The `?` overlay (stoat#254) is generated from the one key table, so it lists every shortcut and nothing else. */
describe('ShortcutsOverlay', () => {
  async function render() {
    const page = mount(ShortcutsOverlay, { props: { open: true }, global: { stubs: { teleport: true } } })
    await flushPromises()
    return page
  }

  it('lists every shortcut in the table, once', async () => {
    const page = await render()
    const rows = page.findAll('tr[data-shortcut]').map((r) => r.attributes('data-shortcut'))
    expect(rows).toEqual(SHORTCUTS.map((s) => s.id))
    expect(page.get('tr[data-shortcut="actions"]').text()).toMatch(/⌥↵|Alt\+Enter/)
  })

  it('links the keyboard guide', async () => {
    const page = await render()
    expect(page.get('a').attributes('href')).toBe('https://stoat.jasperfx.net/guide/keyboard')
  })
})
