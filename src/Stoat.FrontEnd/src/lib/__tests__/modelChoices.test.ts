import { describe, expect, it } from 'vitest'
import { displayModelName, groupChoices, runSpeaksFor, type ModelChoice } from '@/lib/modelChoices'

/** The Event Model page's model picker (critterstack#58). */
function choice(name: string, repositories: string[] = []): ModelChoice {
  return { name, slices: 3, halves: 1, lastPushedAt: '2026-12-01T00:00:00Z', repositories, current: false, stale: 0 }
}

describe('model choices', () => {
  it('shows critterstack’s own model as critterstack and keeps every other name', () => {
    expect(displayModelName('Stoat')).toBe('critterstack')
    expect(displayModelName('Wallets')).toBe('Wallets')
    expect(displayModelName(null)).toBe('')
  })

  it('groups the models by repository, the unplaced ones last', () => {
    const groups = groupChoices([choice('Wallets', ['JasperFx/wallets']), choice('Sample'), choice('Stoat', ['JasperFx/critterstack'])])

    expect(groups.map((g) => g.label)).toEqual(['JasperFx/critterstack', 'JasperFx/wallets', 'No repository named'])
    expect(groups[2]!.models.map((m) => m.name)).toEqual(['Sample'])
  })

  it('takes a run as a model’s evidence only when it ran a specification the model binds, a row by its method', () => {
    const bound = new Set(['Wallets/Credit a wallet'])

    expect(runSpeaksFor({ 'Wallets/Credit a wallet': {} }, bound)).toBe(true)
    expect(runSpeaksFor({ 'Wallets/Credit a wallet(1)': { parentSpecId: 'Wallets/Credit a wallet' } }, bound)).toBe(true)
    expect(runSpeaksFor({ 'Shop/Place an order': {} }, bound)).toBe(false)
  })
})
