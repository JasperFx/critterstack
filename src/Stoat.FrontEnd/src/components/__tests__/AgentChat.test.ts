import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import AgentChat from '../AgentChat.vue'
import type { NodeConversation } from '@/lib/conversation'
import { replyEffect } from '@/lib/conversation'

/** stoat#141: a chat with a node's agent — what waits, its context, the history, and a reply to the agent parked on it. */
const conversation = (overrides: Partial<NodeConversation> = {}): NodeConversation => ({
  plan: 'bobcat-1-0', node: 'dogfood-618', title: 'Dogfood the run board',
  waiting: {
    questionId: 'q0', text: 'Keep the old JSON shape, or move to v2?',
    options: [], recommended: null, agent: 'claude', askedAt: '2026-10-16T19:00:00Z', route: 'person', timedOutAt: null,
  },
  context: { claimedBy: 'claude', note: 'shipped the smallest option', session: null, link: null },
  entries: [
    { at: '2026-10-16T18:00:00Z', who: 'claude', role: 'agent', kind: 'asked', text: 'Which shape?' },
    { at: '2026-10-16T18:05:00Z', who: 'claude', role: 'agent', kind: 'stopped-waiting', text: 'stopped waiting for an answer' },
  ],
  ...overrides,
})

let served: NodeConversation
const posted: { url: string; body: unknown }[] = []

function stub(answer: { status: number; body: unknown } = { status: 200, body: { sent: 'claim', questionId: 'q0' } }) {
  posted.length = 0
  vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
    if (init?.method === 'POST') {
      posted.push({ url, body: JSON.parse(String(init.body)) })
      return new Response(JSON.stringify(answer.body), { status: answer.status })
    }
    return new Response(JSON.stringify(served), { status: 200 })
  })
}

function render() {
  return mount(AgentChat, {
    props: { plan: 'bobcat-1-0', node: 'dogfood-618', open: true },
    global: { plugins: [ElementPlus], stubs: { teleport: true, 'router-link': true } },
  })
}

describe('AgentChat', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it("shows what the agent is waiting on, its last report and the history, and sends a reply", async () => {
    served = conversation()
    stub()
    localStorage.setItem('stoat.by', 'jeremy')
    const chat = render()
    await flushPromises()

    expect(chat.find('[data-testid="chat-waiting"]').text()).toContain('Keep the old JSON shape')
    expect(chat.find('[data-testid="chat-note"]').text()).toContain('shipped the smallest option')
    expect(chat.text()).toContain('Which shape?')
    expect(chat.text()).toContain('it carries on with your answer at once')

    await chat.find('[data-testid="chat-input"]').setValue('Move to v2, keep a reader for v1')
    await chat.find('form').trigger('submit')
    await flushPromises()

    expect(posted).toEqual([{
      url: '/api/plans/bobcat-1-0/nodes/dogfood-618/conversation',
      body: { text: 'Move to v2, keep a reader for v1', by: 'jeremy' },
    }])
  })

  it("offers a parked agent's options, starts from its recommendation, and says when it stopped waiting", async () => {
    served = conversation({
      waiting: {
        questionId: 'q1', text: 'Which timeout?', options: ['5 minutes', '15 minutes'], recommended: '15 minutes',
        agent: 'claude', askedAt: '2026-10-16T19:00:00Z', route: 'person', timedOutAt: '2026-10-16T20:00:00Z',
      },
    })
    stub()
    const chat = render()
    await flushPromises()

    expect((chat.find('[data-testid="chat-input"]').element as unknown as { value: string }).value).toBe('15 minutes')
    expect(chat.find('.bm-chat-option.is-recommended').text()).toBe('15 minutes')
    expect(chat.find('[data-testid="chat-timed-out"]').exists()).toBe(true)

    await chat.findAll('.bm-chat-option')[0]!.trigger('click')
    expect((chat.find('[data-testid="chat-input"]').element as unknown as { value: string }).value).toBe('5 minutes')
  })

  it('lets nothing be sent when nothing waits', async () => {
    served = conversation({ waiting: null })
    stub()
    const chat = render()
    await flushPromises()

    expect(chat.find('[data-testid="chat-waiting"]').exists()).toBe(false)
    expect(chat.find('[data-testid="chat-send"]').attributes('disabled')).toBeDefined()
  })

  it('says where a reply goes before it is sent', () => {
    expect(replyEffect(null)).toContain('Nothing is waiting')
    expect(replyEffect(conversation().waiting)).toContain('carries on with your answer at once')
    expect(replyEffect({ ...conversation().waiting!, timedOutAt: '2026-10-16T20:00:00Z' })).toContain('the question is still open')
  })
})
