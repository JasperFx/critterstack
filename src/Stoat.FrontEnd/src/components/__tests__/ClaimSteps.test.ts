import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import ClaimSteps from '../ClaimSteps.vue'
import type { ClaimStepView } from '@/lib/claimSteps'

/**
 * stoat#55 — an agent's declared checklist on a node it holds. The distinction under test is the
 * only one that matters here: the state is the agent's WORD, and the evidence badge is something
 * OBSERVED. A reader has to be able to tell them apart at a glance.
 */
function step(overrides: Partial<ClaimStepView> & { id: string }): ClaimStepView {
  return {
    title: overrides.id,
    state: 'pending',
    note: null,
    exitCode: null,
    gate: null,
    evidence: null,
    startedAt: null,
    updatedAt: null,
    stalled: false,
    ...overrides,
  }
}

describe('ClaimSteps', () => {
  it('counts what is done and lists every step by its state', () => {
    const wrapper = mount(ClaimSteps, {
      props: {
        steps: [
          step({ id: 'repro', state: 'done' }),
          step({ id: 'fix', state: 'running' }),
          step({ id: 'docs', state: 'skipped' }),
          step({ id: 'ship', state: 'pending' }),
        ],
      },
    })

    expect(wrapper.find('[data-testid="steps-summary"]').text()).toContain('2 of 4 steps done')
    expect(wrapper.findAll('[data-testid="claim-step"]').map((s) => s.attributes('data-state'))).toEqual([
      'done',
      'running',
      'skipped',
      'pending',
    ])
  })

  it('shows a run’s verdict as observed evidence, apart from what the agent says', () => {
    const wrapper = mount(ClaimSteps, {
      props: {
        steps: [
          step({
            id: 'specs',
            state: 'running',
            evidence: { source: 'run', tag: 'coord/build', verdict: 'passed', runId: 'r1' },
          }),
          step({ id: 'later', state: 'pending', evidence: { source: 'run', tag: 'coord/later', verdict: 'none', runId: null } }),
        ],
      },
    })

    const [specs, later] = wrapper.findAll('[data-testid="claim-step"]')
    // The agent still says running; the run says passed. Both are there.
    expect(specs!.attributes('data-state')).toBe('running')
    expect(specs!.find('[data-testid="step-evidence"]').text()).toBe('run passed')
    expect(later!.find('[data-testid="step-evidence"]').text()).toBe('run not seen yet')
  })

  it('names the gate a step runs, what it returned, and a step left running too long', () => {
    const wrapper = mount(ClaimSteps, {
      props: { steps: [step({ id: 'gate', state: 'failed', gate: 'CommitGate', exitCode: 1, stalled: false }), step({ id: 'slow', state: 'running', stalled: true })] },
    })

    const [gate, slow] = wrapper.findAll('[data-testid="claim-step"]')
    expect(gate!.text()).toContain('CommitGate')
    expect(gate!.find('[data-testid="step-exit"]').text()).toBe('exit 1')
    expect(slow!.find('[data-testid="step-stalled"]').exists()).toBe(true)
  })
})
