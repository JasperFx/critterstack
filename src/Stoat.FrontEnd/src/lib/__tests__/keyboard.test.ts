import { describe, expect, it } from 'vitest'
import { createKeyReader, formatCombo, isTyping, keysOf, SHORTCUTS, withKey } from '@/lib/keyboard'

/** The keyboard layer (stoat#254): one table, one reader, and the words a tooltip or the overlay shows. */
describe('the key table', () => {
  it('gives every shortcut a unique id and never two shortcuts one key', () => {
    const ids = SHORTCUTS.map((s) => s.id)
    expect(new Set(ids).size).toBe(ids.length)
    const keys = SHORTCUTS.flatMap((s) => s.keys)
    expect(new Set(keys).size).toBe(keys.length)
  })

  it('takes no key the browser owns', () => {
    for (const key of SHORTCUTS.flatMap((s) => s.keys)) {
      expect(['Mod+F', 'Mod+O', 'Mod+P', 'Mod+B', 'Mod+[', 'Mod+]', 'Mod+=', 'Mod+-', 'Mod+1']).not.toContain(key)
    }
  })
})

describe('the reader', () => {
  const at = (ms: number) => ms

  it('reads a bare letter, and a shifted one only as its shifted shortcut', () => {
    const reader = createKeyReader(undefined, false)
    expect(reader.down({ key: 'j' }, at(0))).toBe('card.next')
    expect(reader.down({ key: 'n' }, at(0))).toBe('attention.next')
    expect(reader.down({ key: 'N', shiftKey: true }, at(0))).toBe('attention.previous')
    expect(reader.down({ key: 'A', shiftKey: true }, at(0))).toBe('withdraw')
    expect(reader.down({ key: 'a' }, at(0))).toBe('approve')
  })

  it('reads F2 like n, the JetBrains next-highlighted-error', () => {
    const reader = createKeyReader(undefined, false)
    expect(reader.down({ key: 'F2' }, 0)).toBe('attention.next')
    expect(reader.down({ key: 'F2', shiftKey: true }, 0)).toBe('attention.previous')
  })

  it('ignores Shift on a symbol a layout spells with it', () => {
    const reader = createKeyReader(undefined, false)
    expect(reader.down({ key: '?', shiftKey: true }, 0)).toBe('help')
    expect(reader.down({ key: '/' }, 0)).toBe('search')
    expect(reader.down({ key: '.' }, 0)).toBe('answer')
  })

  it('reads Mod as ⌘ on a Mac and Ctrl elsewhere, and never the other', () => {
    expect(createKeyReader(undefined, true).down({ key: 'k', metaKey: true }, 0)).toBe('search')
    expect(createKeyReader(undefined, true).down({ key: 'k', ctrlKey: true }, 0)).toBeNull()
    expect(createKeyReader(undefined, false).down({ key: 'k', ctrlKey: true }, 0)).toBe('search')
    expect(createKeyReader(undefined, false).down({ key: 'k', metaKey: true }, 0)).toBeNull()
  })

  it('never takes a letter held with a modifier the shortcut does not name', () => {
    const reader = createKeyReader(undefined, true)
    expect(reader.down({ key: 'j', metaKey: true }, 0)).toBeNull()
    expect(reader.down({ key: 'c', metaKey: true }, 0)).toBeNull()
    expect(reader.down({ key: 'a', altKey: true }, 0)).toBeNull()
  })

  it('reads ⌥↵ as the actions menu and a bare ↵ as open', () => {
    const reader = createKeyReader(undefined, true)
    expect(reader.down({ key: 'Enter', altKey: true }, 0)).toBe('actions')
    expect(reader.down({ key: 'Enter' }, 0)).toBe('open')
    expect(reader.down({ key: ' ' }, 0)).toBe('peek')
  })

  it('never fires a single key typed into a field, and lets Esc through', () => {
    const reader = createKeyReader(undefined, false)
    for (const tagName of ['INPUT', 'TEXTAREA', 'SELECT']) {
      expect(reader.down({ key: '2', target: { tagName } }, 0)).toBeNull()
      expect(reader.down({ key: 'j', target: { tagName } }, 0)).toBeNull()
    }
    expect(reader.down({ key: 'a', target: { tagName: 'DIV', isContentEditable: true } }, 0)).toBeNull()
    expect(reader.down({ key: 'Escape', target: { tagName: 'INPUT' } }, 0)).toBe('clear')
    expect(isTyping({ tagName: 'BUTTON' })).toBe(false)
  })

  it('leaves Enter and Space on a focused button or link to that control', () => {
    const reader = createKeyReader(undefined, false)
    expect(reader.down({ key: 'Enter', target: { tagName: 'BUTTON' } }, 0)).toBeNull()
    expect(reader.down({ key: ' ', target: { tagName: 'A' } }, 0)).toBeNull()
    expect(reader.down({ key: 'Enter', altKey: true, target: { tagName: 'BUTTON' } }, 0)).toBe('actions')
    expect(reader.down({ key: 'j', target: { tagName: 'BUTTON' } }, 0)).toBe('card.next')
  })

  it('reads g then a letter as one shortcut, inside the time it waits', () => {
    const reader = createKeyReader(undefined, false)
    expect(reader.down({ key: 'g' }, 0)).toBeNull()
    expect(reader.down({ key: 'p' }, 500)).toBe('go.plans')
    expect(reader.down({ key: 'g' }, 1000)).toBeNull()
    expect(reader.down({ key: 'a' }, 1100)).toBe('go.agents')
  })

  it('a late second key is itself again, never half a sequence', () => {
    const reader = createKeyReader(undefined, false)
    reader.down({ key: 'g' }, 0)
    expect(reader.down({ key: 'p' }, 5000)).toBe('pr')
  })

  it('reads Shift twice as search, JetBrains Search Everywhere, and not Shift held for a capital', () => {
    const reader = createKeyReader(undefined, false)
    reader.down({ key: 'Shift', shiftKey: true }, 0)
    expect(reader.up({ key: 'Shift' }, 50)).toBeNull()
    reader.down({ key: 'Shift', shiftKey: true }, 150)
    expect(reader.up({ key: 'Shift' }, 200)).toBe('search')

    reader.down({ key: 'Shift', shiftKey: true }, 1000)
    reader.down({ key: 'N', shiftKey: true }, 1010)
    expect(reader.up({ key: 'Shift' }, 1050)).toBeNull()
    reader.down({ key: 'Shift', shiftKey: true }, 1100)
    expect(reader.up({ key: 'Shift' }, 1150)).toBeNull()
  })

  it('two Shifts far apart are not a double Shift', () => {
    const reader = createKeyReader(undefined, false)
    reader.down({ key: 'Shift', shiftKey: true }, 0)
    reader.up({ key: 'Shift' }, 10)
    reader.down({ key: 'Shift', shiftKey: true }, 2000)
    expect(reader.up({ key: 'Shift' }, 2010)).toBeNull()
  })
})

describe('the words for a key', () => {
  it('draws the modifiers as a Mac does, and spells them out elsewhere', () => {
    expect(formatCombo('Alt+Enter', true)).toBe('⌥↵')
    expect(formatCombo('Alt+Enter', false)).toBe('Alt+Enter')
    expect(formatCombo('Mod+K', true)).toBe('⌘K')
    expect(formatCombo('Mod+K', false)).toBe('Ctrl+K')
    expect(formatCombo('Shift+N', true)).toBe('⇧N')
    expect(formatCombo('g b', false)).toBe('g then b')
  })

  it('lists every key a shortcut has, and puts it on a tooltip', () => {
    expect(keysOf('attention.next', false)).toBe('n or F2')
    expect(keysOf('search', true)).toBe('/ or ⌘K or ⇧⇧ (Shift twice)')
    expect(withKey('Give the go-ahead', 'approve', false)).toBe('Give the go-ahead (a)')
  })
})
