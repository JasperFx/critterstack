import { describe, expect, it } from 'vitest'
import { externalLink } from '../nodeLinks'

describe('externalLink', () => {
  it('builds a GitHub URL from a bound issue ref', () => {
    expect(externalLink({ kind: 'issue', ref: 'JasperFx/wolverine#1234' })).toBe(
      'https://github.com/JasperFx/wolverine/issues/1234',
    )
  })

  it('uses the same URL shape for a PR — GitHub redirects issues/{n} to the PR page', () => {
    expect(externalLink({ kind: 'pr', ref: 'JasperFx/marten#88' })).toBe(
      'https://github.com/JasperFx/marten/issues/88',
    )
  })

  it('builds an npmjs.com URL from an npm publish ref, keeping a scoped name’s slash', () => {
    expect(externalLink({ kind: 'publish', ref: 'npmjs.org/@jasperfx/event-model-vue' })).toBe(
      'https://www.npmjs.com/package/@jasperfx/event-model-vue',
    )
  })

  it('builds a nuget.org URL from a publish ref', () => {
    expect(externalLink({ kind: 'publish', ref: 'nuget.org/WolverineFx' })).toBe(
      'https://www.nuget.org/packages/WolverineFx',
    )
  })

  it('is null for an unbound node', () => {
    expect(externalLink({ kind: 'issue', ref: null })).toBeNull()
  })

  it('is null for a ref shape it does not recognise', () => {
    // A gate's ref is a BOBCAT_RUN_TAG, not a URL-derivable binding.
    expect(externalLink({ kind: 'test-run-gate', ref: 'wolverine-4012-gate' })).toBeNull()
    expect(externalLink({ kind: 'issue', ref: 'not-a-repo-ref' })).toBeNull()
  })
})
