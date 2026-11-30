import { describe, expect, it } from 'vitest'
import { DOCS_URL, docsLink, pageDocs } from '../docs'

describe('docs links', () => {
  it('builds absolute links to the docs site, whatever slashes the path carries', () => {
    expect(docsLink('guide/plans')).toBe(`${DOCS_URL}/guide/plans`)
    expect(docsLink('/guide/plans')).toBe(`${DOCS_URL}/guide/plans`)
    expect(docsLink()).toBe(DOCS_URL)
  })

  it('points each page at the guide it is about, and the ready board at an agent session end to end', () => {
    expect(pageDocs('/plans/epic').href).toBe(`${DOCS_URL}/guide/plans`)
    expect(pageDocs('/event-model').title).toBe('The Event Model')
    expect(pageDocs('/agents/abc').href).toBe(`${DOCS_URL}/guide/people#watching-the-agents-work`)
    expect(pageDocs('/').href).toBe(`${DOCS_URL}/guide/first-agent`)
    // A prefix is a whole segment: /plansx is not the plans page.
    expect(pageDocs('/plansx').href).toBe(`${DOCS_URL}/guide/first-agent`)
  })
})
