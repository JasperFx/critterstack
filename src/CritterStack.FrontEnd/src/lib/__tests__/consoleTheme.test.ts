import { afterEach, describe, expect, it } from 'vitest'
import { wireTheme, type ThemeButton } from '../consoleTheme'
import { THEME_KEY } from '../theme'

/** The run console's bar carries the same Light / Dark / System control, on the same browser key as the SPA (critterstack#73). */
describe('the console bar theme control', () => {
  afterEach(() => localStorage.removeItem(THEME_KEY))

  it('shows the stored choice and steps it, on the key the SPA reads', () => {
    localStorage.setItem(THEME_KEY, 'light')
    const attributes = new Map<string, string>()
    let clicked: () => void = () => undefined
    const button: ThemeButton = {
      textContent: '◐', dataset: {}, setAttribute: (name, value) => void attributes.set(name, value),
      addEventListener: (_, listener) => { clicked = listener },
    }
    const classes = new Set<string>()
    const html = { classList: { add: (x: string) => void classes.add(x), remove: (x: string) => void classes.delete(x) }, setAttribute: () => undefined }

    wireTheme({ querySelector: () => button }, html, { matches: false })
    expect(button.dataset.themeChoice).toBe('light')
    expect(button.textContent).toBe('☀')

    clicked()
    expect(localStorage.getItem(THEME_KEY)).toBe('dark')
    expect(classes.has('dark')).toBe(true)
    expect(attributes.get('data-tip')).toContain('Theme: Dark')
  })

  it('leaves a bar without the control alone', () => {
    expect(() => wireTheme({ querySelector: () => null }, { classList: { add: () => undefined, remove: () => undefined }, setAttribute: () => undefined }, null)).not.toThrow()
  })
})
