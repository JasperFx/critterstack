import { afterEach, describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ThemeToggle from '../ThemeToggle.vue'
import { THEME_KEY } from '@/lib/theme'

/** The page's <html>, which the toggle marks dark; reached without the DOM types this tsconfig leaves out. */
const html = () => (globalThis as unknown as { document: { documentElement: { classList: { contains(x: string): boolean; remove(x: string): void } } } })
  .document.documentElement

/** The top bar's Light / Dark / System control (critterstack#73). */
describe('ThemeToggle', () => {
  afterEach(() => {
    localStorage.removeItem(THEME_KEY)
    html().classList.remove('dark')
  })

  it('starts at System with nothing stored', () => {
    const toggle = mount(ThemeToggle)
    expect(toggle.find('[data-testid="theme-toggle"]').attributes('data-theme-choice')).toBe('system')
    expect(toggle.text()).toContain('System')
  })

  it('steps to Dark, remembers it in this browser, and puts the dark class on the page', async () => {
    localStorage.setItem(THEME_KEY, 'light')
    const toggle = mount(ThemeToggle)

    await toggle.find('button').trigger('click')

    expect(localStorage.getItem(THEME_KEY)).toBe('dark')
    expect(html().classList.contains('dark')).toBe(true)
    expect(toggle.text()).toContain('Dark')

    await toggle.find('button').trigger('click')
    expect(localStorage.getItem(THEME_KEY)).toBe('system')
  })

  it('shows the stored choice', () => {
    localStorage.setItem(THEME_KEY, 'dark')
    expect(mount(ThemeToggle).find('button').attributes('title')).toContain('Theme: Dark')
  })
})
