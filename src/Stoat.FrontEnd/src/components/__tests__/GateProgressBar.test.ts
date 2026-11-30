import { afterEach, describe, expect, it } from 'vitest'
import { enableAutoUnmount, mount } from '@vue/test-utils'
import GateProgressBar from '../GateProgressBar.vue'
import type { GateProgress } from '@/lib/gateProgress'

/** stoat#157 — one in-flight run's bar: the count, the split's colours when the publisher sends one, and the clock. */
enableAutoUnmount(afterEach)

function progress(overrides: Partial<GateProgress> = {}): GateProgress {
  return { done: 143, total: 275, stalled: 0, inFlight: 4, passed: null, failed: null, retried: null, workersBusy: null, elapsedMs: null, startedAt: null, ...overrides }
}

function render(p: GateProgress, now = Date.parse('2026-10-14T12:04:12Z')) {
  return mount(GateProgressBar, { props: { progress: p, now } })
}

describe('GateProgressBar', () => {
  it('colours the bar by the verdict split and says the split, the count and the elapsed time', () => {
    const bar = render(progress({ passed: 140, failed: 3, retried: 2, workersBusy: 4, elapsedMs: 252_000 }))

    const segments = bar.findAll('.bm-gate-bar-track > span')
    expect(segments.map((s) => s.classes().find((c) => c.startsWith('is-')))).toEqual(['is-passed', 'is-failed'])
    expect(segments.map((s) => s.attributes('style'))).toEqual(['width: 51%;', 'width: 1%;'])
    expect(bar.find('.bm-gate-bar-count').text()).toBe('143 / 275')
    expect(bar.find('[data-testid="gate-progress-split"]').text()).toBe('140 passed · 3 failed · 2 retried · 4 workers busy')
    expect(bar.find('[data-testid="gate-progress-elapsed"]').text()).toBe('4m 12s elapsed')
    expect(bar.find('[role="progressbar"]').attributes('aria-valuenow')).toBe('52')
  })

  it('shows one neutral band and no split for an older publisher, and counts elapsed from the start it knows', () => {
    const bar = render(progress({ startedAt: '2026-10-14T12:00:00Z' }))

    expect(bar.findAll('.bm-gate-bar-track > span').map((s) => s.classes())).toEqual([['is-done']])
    expect(bar.find('[data-testid="gate-progress-split"]').exists()).toBe(false)
    expect(bar.find('[data-testid="gate-progress-elapsed"]').text()).toBe('4m 12s elapsed')
  })

  it('goes indeterminate while the total is unknown, and flags stalls', () => {
    const bar = render(progress({ total: null, done: 4, stalled: 2 }))

    expect(bar.classes()).toContain('is-indeterminate')
    expect(bar.findAll('.bm-gate-bar-track > span')).toHaveLength(0)
    expect(bar.find('.bm-gate-bar-count').text()).toBe('4 finished · 2 stalled')
    expect(bar.find('.bm-gate-bar-count').classes()).toContain('is-stalled')
  })
})
