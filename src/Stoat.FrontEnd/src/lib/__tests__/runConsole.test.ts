import { describe, expect, it } from 'vitest'
import type { RouteLocationNormalized } from 'vue-router'
import { consoleHref, isConsolePage, leaveForConsole } from '../runConsole'

describe('the run console pages', () => {
  it('are paths on this origin, the composed console being served by this same host', () => {
    expect(consoleHref('/runs/run-9')).toBe('/runs/run-9')
    expect(consoleHref('runs')).toBe('/runs')
  })

  it('are the run board, a run, a specification and a runner, and nothing that merely starts alike', () => {
    expect(isConsolePage('/runs')).toBe(true)
    expect(isConsolePage('/runs/run-9/specs/Orders%2Fa')).toBe(true)
    expect(isConsolePage('/runners/box-1')).toBe(true)
    expect(isConsolePage('/runsheet')).toBe(false)
    expect(isConsolePage('/event-model')).toBe(false)
  })

  it('are left for with a page load, never routed inside critterstack', () => {
    const loads: string[] = []
    const stays = leaveForConsole({ fullPath: '/runs/run-9?x=1' } as RouteLocationNormalized, (url) => loads.push(url))

    expect(stays).toBe(false)
    expect(loads).toEqual(['/runs/run-9?x=1'])
  })
})
