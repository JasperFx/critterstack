import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import MarkdownView, { safeHref } from '../MarkdownView.vue'

const render = (source: string) => mount(MarkdownView, { props: { source } })

describe('MarkdownView', () => {
  it('renders the shapes a memory uses: headings, lists, code, tables, links', () => {
    const page = render('# Why\n\nUse **Dynamic** codegen.\n\n- one\n- two\n\n```bash\ndotnet test\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n[docs](https://example.com)')
    expect(page.find('h3').text()).toBe('Why')
    expect(page.find('strong').text()).toBe('Dynamic')
    expect(page.findAll('li')).toHaveLength(2)
    expect(page.find('pre code').text()).toBe('dotnet test')
    expect(page.findAll('td').map((td) => td.text())).toEqual(['1', '2'])
    expect(page.find('a').attributes('href')).toBe('https://example.com')
  })

  it('never turns raw HTML in a memory into markup — it shows as the text it is', () => {
    const page = render('Look: <img src=x onerror="alert(1)"> and <script>alert(2)</script>')
    expect(page.find('img').exists()).toBe(false)
    expect(page.find('script').exists()).toBe(false)
    expect(page.text()).toContain('<img src=x onerror="alert(1)">')
  })

  it('renders a javascript: link as its text, not as a link', () => {
    const page = render('[click](javascript:alert(1))')
    expect(page.find('a').exists()).toBe(false)
    expect(page.text()).toContain('click')
  })

  it('keeps code exactly as written, angle brackets and ampersands included', () => {
    expect(render('`a<b>&c`').find('code').text()).toBe('a<b>&c')
  })
})

describe('safeHref', () => {
  it('allows the web, mail, and the page itself, and nothing else', () => {
    expect(safeHref('https://x.y')).toBe('https://x.y')
    expect(safeHref('/memories/x')).toBe('/memories/x')
    expect(safeHref('javascript:alert(1)')).toBeNull()
    expect(safeHref('data:text/html,hi')).toBeNull()
  })
})
