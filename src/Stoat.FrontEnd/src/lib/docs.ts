/**
 * Links from the UI into critterstack's documentation, published inside the JasperFx website. The docs are not served by
 * this SPA, so a relative `/guide/...` link would land on the SPA's own router: every docs link goes through `docsLink`,
 * absolute and opened in a new tab. This is the one place the SPA names the address, and `AboutEndpoints.Docs` on the
 * server says the same (the About dialog reads that one).
 */
export const DOCS_URL = 'https://jasperfx.net/critterstack'

/** `docsLink('guide/plans')` → `${DOCS_URL}/guide/plans`. Leading slashes are dropped. */
export function docsLink(path = ''): string {
  const trimmed = path.replace(/^\/+/, '')
  return trimmed ? `${DOCS_URL}/${trimmed}` : DOCS_URL
}

/** Where the topbar's Docs link goes from each page: the guide that page is about. */
export interface PageDocs {
  title: string
  href: string
}

const pages: Array<{ prefix: string; title: string; path: string }> = [
  { prefix: '/plans', title: 'Plans and nodes', path: 'guide/plans' },
  { prefix: '/agents', title: 'Watching the agents work', path: 'guide/people#watching-the-agents-work' },
  { prefix: '/timeline', title: 'The Timeline', path: 'guide/people#the-timeline' },
  { prefix: '/repositories', title: 'Repositories', path: 'reference/mcp-tools#repositories' },
  { prefix: '/memories', title: 'Memories', path: 'reference/mcp-tools#memory' },
  { prefix: '/event-model', title: 'The Event Model', path: 'guide/event-model' },
  { prefix: '/runs', title: 'Runs and evidence', path: 'guide/run-board' },
]

export function pageDocs(path: string): PageDocs {
  const page = pages.find((p) => path === p.prefix || path.startsWith(`${p.prefix}/`))
  // The ready board, and anything else: an agent's session, end to end, is where the work loop is explained.
  return page ? { title: page.title, href: docsLink(page.path) } : { title: "An agent's first session", href: docsLink('guide/first-agent') }
}
