import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import SessionRuns, { type SessionRun } from '../SessionRuns.vue'

const run = (runId: string, suite: string, verdict: string, link: SessionRun['link'] = 'session'): SessionRun => ({
  run: { runId, suite, branch: 'main', verdict, failed: verdict === 'failed' ? 2 : null, startedAt: '2026-12-03T12:00:00Z', finishedAt: '2026-12-03T12:01:00Z' },
  link,
})

describe('SessionRuns (critterstack#65)', () => {
  it('folds a suite that passed again and again into one line, led by its newest run, and keeps a red run apart', () => {
    setActivePinia(createPinia())
    const page = mount(SessionRuns, {
      props: { runs: [run('r3', 'CritterStack.ProjectedSpecs', 'passed'), run('r2', 'CritterStack.Tests', 'failed'), run('r1', 'CritterStack.ProjectedSpecs', 'passed'), run('r0', 'CritterStack.ProjectedSpecs', 'passed', 'inferred')] },
    })
    const lines = page.findAll('[data-testid="session-run"]')
    expect(lines).toHaveLength(2)
    expect(lines[0]!.find('[data-testid="run-count"]').text()).toBe('×3')
    expect(lines[0]!.text()).toContain('last passed')
    expect(lines[0]!.find('a').attributes('href')).toBe('/runs/r3')
    expect(lines[1]!.text()).toContain('2 failed')
    expect(page.text()).not.toContain('started by this session')
  })
})
