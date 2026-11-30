import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import PlanRunnerPanel from '../PlanRunnerPanel.vue'
import type { PlanRunner } from '@/lib/planRunners'

/** stoat#102 — the plan page's runner panel: what it offers depends on what the runner is doing. */
function runner(overrides: Partial<PlanRunner> = {}): PlanRunner {
  return {
    runnerId: 'outbox-1', plan: 'outbox', projectDir: '/code/wolverine', repository: 'JasperFx/wolverine',
    host: 'box', pid: 4242, state: 'running', connected: true, registeredAt: '2026-10-14T12:00:00Z',
    lastSeenAt: '2026-10-14T12:01:00Z', running: [], callouts: [], detail: null, commands: [],
    ...overrides,
  }
}

describe('PlanRunnerPanel', () => {
  it('says how to start a runner when the plan has none, and offers no button that could not work', () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: null } })

    expect(panel.text()).toContain('no runner')
    expect(panel.find('code').text()).toContain('stoat run-plan outbox <projectDir> --watch --paused')
    expect(panel.find('button').exists()).toBe(false)
  })

  it('folds only when it is told whether it is collapsed: a calling runner stands open (stoat#207)', async () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner() } })
    expect(panel.find('[data-test="runners-toggle"]').exists()).toBe(false)

    const folding = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner(), collapsed: true } })
    await folding.get('[data-test="runners-toggle"]').trigger('click')
    expect(folding.emitted('toggle')).toHaveLength(1)
  })

  it('keeps saying how to start a runner when it is folded, since that line is all it has (stoat#207)', () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: null, collapsed: true } })

    expect(panel.find('code').text()).toContain('stoat run-plan outbox')
  })

  it('offers Start to a paused runner', async () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner({ state: 'paused' }) } })

    await panel.find('button').trigger('click')
    expect(panel.emitted('command')).toEqual([['start']])
  })

  it('offers Pause to a running one, and shows what it is running', async () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner({ running: ['core-mode', 'marten'] }) } })

    expect(panel.text()).toContain('running core-mode, marten')
    await panel.find('button').trigger('click')
    expect(panel.emitted('command')).toEqual([['pause']])
  })

  it('holds the button while a press has not been heard yet', () => {
    const panel = mount(PlanRunnerPanel, {
      props: {
        plan: 'outbox',
        runner: runner({ commands: [{ commandId: 'c1', kind: 'pause', node: null, by: 'jeremy', at: 'x', state: 'sent', reason: null }] }),
      },
    })

    expect(panel.text()).toContain('pause sent…')
    expect(panel.find('button').attributes('disabled')).toBeDefined()
  })

  it('says a runner whose process is gone is gone, and how to start another', () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner({ connected: false, state: 'gone' }) } })

    expect(panel.text()).toContain('runner gone')
    expect(panel.text()).toContain('stoat run-plan outbox')
    expect(panel.find('button').exists()).toBe(false)
  })

  it('says a runner quiet past the grace is disconnected, not gone', () => {
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner({ connected: false, state: 'disconnected' }) } })

    expect(panel.text()).toContain('runner disconnected')
    expect(panel.text()).toContain('stoat run-plan outbox')
  })

  it('never tells a person to start another runner while the one it has may be reconnecting', () => {
    // stoat#112: a Stoat restart drops every stream for a few seconds.
    const panel = mount(PlanRunnerPanel, { props: { plan: 'outbox', runner: runner({ connected: false, state: 'running' }) } })

    expect(panel.text()).toContain('reconnecting…')
    expect(panel.text()).not.toContain('stoat run-plan')
    expect(panel.find('button').exists()).toBe(false)
  })

  describe('callouts (stoat#113)', () => {
    afterEach(() => {
      vi.unstubAllGlobals()
    })

    it('lists what the run waits on a person for, with the command that resumes the agent, and copies it', async () => {
      const writeText = vi.fn().mockResolvedValue(undefined)
      vi.stubGlobal('navigator', { clipboard: { writeText } })
      const panel = mount(PlanRunnerPanel, {
        props: {
          plan: 'outbox',
          runner: runner({
            callouts: [
              { kind: 'give-up', node: 'core-mode', detail: 'given up after 1 attempt(s)', at: 'x', resume: { session: 's-1', worktree: '/code/x-core-mode', command: 'cd /code/x-core-mode && claude --resume s-1' } },
              { kind: 'limit', node: null, detail: 'stopped claiming: --max-minutes', at: 'x', resume: null },
            ],
          }),
        },
      })

      const rows = panel.findAll('.bm-runner-callout')
      expect(rows.map((r) => r.find('.bm-runner-callout-kind').text())).toEqual(['give-up', 'limit'])
      expect(rows[0].find('.bm-resume-command').text()).toBe('cd /code/x-core-mode && claude --resume s-1')
      expect(rows[1].find('.bm-resume').exists()).toBe(false)

      await rows[0].find('.bm-resume-copy').trigger('click')
      await flushPromises()
      expect(writeText).toHaveBeenCalledWith('cd /code/x-core-mode && claude --resume s-1')
      expect(rows[0].find('.bm-resume-copy').text()).toBe('copied')
    })
  })

  describe('questions (stoat#115)', () => {
    it('quotes what the agent asked in full, with its resume, and dismisses it by node', async () => {
      const words = 'Question for a person: should InboxStaleTime be 5 minutes or 15?\n\nI left it at 5 until you say.'
      const panel = mount(PlanRunnerPanel, {
        props: {
          plan: 'outbox',
          runner: runner({
            callouts: [{ kind: 'question', node: 'pass-safety', detail: words, at: 'x', resume: { session: 's-1', worktree: '/code/x-pass-safety', command: 'cd /code/x-pass-safety && claude --resume s-1' }, asked: true }],
          }),
        },
      })

      const row = panel.find('.bm-runner-callout.is-question')
      expect(row.find('.bm-runner-callout-kind').text()).toBe('asked')
      expect(row.find('.bm-runner-question').text()).toBe(words)
      expect(row.find('.bm-runner-callout-detail').exists()).toBe(false)
      expect(row.find('.bm-resume-command').text()).toBe('cd /code/x-pass-safety && claude --resume s-1')

      await row.find('.bm-runner-dismiss').trigger('click')
      expect(panel.emitted('command')).toEqual([['dismiss-question', 'pass-safety']])
    })

    it('names closing words a node that did not go done left as a question, not as asked', () => {
      const panel = mount(PlanRunnerPanel, {
        props: {
          plan: 'outbox',
          runner: runner({ callouts: [{ kind: 'question', node: 'http', detail: 'I could not build it.', at: 'x', resume: null, asked: false }] }),
        },
      })

      expect(panel.find('.bm-runner-callout-kind').text()).toBe('question')
      expect(panel.find('.bm-runner-dismiss').attributes('title')).toContain('Clear these closing words')
    })
  })

  it("offers to answer an agent's question in the chat (stoat#141)", async () => {
    const panel = mount(PlanRunnerPanel, {
      props: {
        plan: 'outbox',
        runner: runner({ callouts: [{ kind: 'question', node: 'pass-safety', detail: 'Question for a person: which?', at: 'x', resume: null, asked: true }] }),
      },
    })

    await panel.find('[data-testid="runner-answer"]').trigger('click')
    expect(panel.emitted('answer')).toEqual([['pass-safety']])
  })

  it("says a runner is paused for a usage limit and when it resumes (stoat#144)", () => {
    const panel = mount(PlanRunnerPanel, {
      props: { plan: 'outbox', runner: runner({ state: 'limited', detail: 'paused for a usage limit — resumes at 16:02 CDT' }) },
    })

    expect(panel.find('[data-testid="runner-limited"]').text()).toBe('paused for a usage limit — resumes at 16:02 CDT')
  })
})
