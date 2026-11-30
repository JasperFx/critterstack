import { describe, expect, it } from 'vitest'
import { focusOf, searchNodes, type SearchCandidate } from '@/lib/nodeSearch'

function candidate(pageId: string, title: string, overrides: Partial<SearchCandidate['node']> = {}): SearchCandidate {
  return { pageId, node: { id: pageId, title, ref: null, kind: 'issue', openPrs: null, prs: null, repository: null, ...overrides } }
}

const plan: SearchCandidate[] = [
  candidate('wv-hc-api-identity', 'Health checks API identity', { ref: 'JasperFx/wolverine#5139', repository: 'JasperFx/wolverine' }),
  candidate('marten-tfm', 'Marten moves to net10 and net11', { ref: 'JasperFx/marten#5851', repository: 'JasperFx/marten', openPrs: [5852] }),
  candidate('weasel-tfm', 'Weasel moves to net10 and net11', {
    ref: 'JasperFx/weasel#780', repository: 'JasperFx/weasel',
    prs: [{ number: 790, url: 'https://github.com/JasperFx/weasel/pull/790' } as never],
  }),
  candidate('jfx-gate', 'JasperFx verification gate', { kind: 'test-run-gate' }),
  candidate('jasperfx/publish-core', 'Publish JasperFx core', { kind: 'publish', ref: 'nuget.org/JasperFx' }),
]

const ids = (query: string) => searchNodes(plan, query).map((h) => h.pageId)

describe('finding a card (stoat#253)', () => {
  it('finds a card by its id, exact first, then by prefix', () => {
    expect(ids('jfx-gate')[0]).toBe('jfx-gate')
    expect(ids('wv-hc')[0]).toBe('wv-hc-api-identity')
  })

  it('finds a card by words from its title', () => {
    expect(ids('verification')).toEqual(['jfx-gate'])
    expect(ids('moves net11')).toEqual(['marten-tfm', 'weasel-tfm'])
  })

  it('finds a card by its issue number, bare, with a #, with its repository, or with its owner', () => {
    expect(ids('5139')).toEqual(['wv-hc-api-identity'])
    expect(ids('#5139')).toEqual(['wv-hc-api-identity'])
    expect(ids('wolverine#5139')).toEqual(['wv-hc-api-identity'])
    expect(ids('JasperFx/wolverine#5139')).toEqual(['wv-hc-api-identity'])
  })

  it('finds a card by the number of a PR it opened', () => {
    expect(ids('#790')).toEqual(['weasel-tfm'])
    expect(ids('marten#5852')).toEqual(['marten-tfm'])
  })

  it('never finds a number in another repository than the one typed', () => {
    expect(ids('marten#5139')).toEqual([])
  })

  it('is fuzzy on the id: the letters in order', () => {
    expect(ids('wvhc')[0]).toBe('wv-hc-api-identity')
  })

  it('finds a borrowed card by its page id', () => {
    expect(ids('publish-core')).toEqual(['jasperfx/publish-core'])
  })

  it('finds nothing for nothing', () => {
    expect(ids('   ')).toEqual([])
    expect(ids('zzzz')).toEqual([])
  })

  it('answers a 250-card plan without a perceptible lag', () => {
    const big = Array.from({ length: 250 }, (_, i) => candidate(`node-${i}`, `Some work item number ${i} in a long plan`, { ref: `JasperFx/repo${i % 12}#${4000 + i}` }))
    const started = performance.now()
    for (const q of ['node-1', 'work item', '#4100', 'repo3#4003', 'nd12']) searchNodes(big, q)
    expect(performance.now() - started).toBeLessThan(100)
  })

  it('reads the ?focus= a link carries', () => {
    expect(focusOf('jfx-gate')).toBe('jfx-gate')
    expect(focusOf('')).toBeNull()
    expect(focusOf(['a'])).toBeNull()
  })
})
