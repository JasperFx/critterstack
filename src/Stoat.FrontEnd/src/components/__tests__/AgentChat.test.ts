import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import AgentChat from '../AgentChat.vue'
import type { NodeConversation } from '@/lib/conversation'
import { replyEffect } from '@/lib/conversation'

/** stoat#141: a chat with a node's agent — what waits, its context, the history, and a reply that goes where it should. */
const conversation = (overrides: Partial<NodeConversation> = {}): NodeConversation => ({
  plan: 'bobcat-1-0', node: 'dogfood-618', title: 'Dogfood the run board',
  waiting: {
    source: 'runner', questionId: null, text: 'Question for a person: keep the old JSON shape, or move to v2?',
    options: [], recommended: null, agent: null, askedAt: '2026-10-16T19:00:00Z', route: 'person', timedOutAt: null, asked: true,
    runnerId: 'bobcat-1-0-1',
  },
  context: { claimedBy: null, note: 'shipped the smallest option', session: null, link: null, resume: 'cd /w && claude --resume s1', tail: null, agentWorking: false },
  entries: [
    { at: '2026-10-16T18:00:00Z', who: 'stoat-runner', role: 'agent', kind: 'asked', text: 'Which shape?' },
    { at: '2026-10-16T18:05:00Z', who: 'stoat-runner', role: 'agent', kind: 'stopped-waiting', text: 'stopped waiting for an answer' },
  ],
  answers: [],
  ...overrides,
})

let served: NodeConversation
const posted: { url: string; body: unknown }[] = []

function stub(answer: { status: number; body: unknown } = { status: 202, body: { sent: 'runner', commandId: 'c1' } }) {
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

  it("shows what the exited agent left, its last report and the history, and sends a reply to be resumed with", async () => {
    served = conversation()
    stub()
    localStorage.setItem('stoat.by', 'jeremy')
    const chat = render()
    await flushPromises()

    expect(chat.find('[data-testid="chat-waiting"]').text()).toContain('keep the old JSON shape')
    expect(chat.find('[data-testid="chat-note"]').text()).toContain('shipped the smallest option')
    expect(chat.text()).toContain('Which shape?')
    expect(chat.text()).toContain('the plan runner resumes its session with your answer')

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
        source: 'claim', questionId: 'q1', text: 'Which timeout?', options: ['5 minutes', '15 minutes'], recommended: '15 minutes',
        agent: 'claude', askedAt: '2026-10-16T19:00:00Z', route: 'person', timedOutAt: '2026-10-16T20:00:00Z', asked: true, runnerId: null,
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

  it("shows a resumed agent at work with its output, and lets nothing be sent when nothing waits", async () => {
    served = conversation({ waiting: null, context: { ...conversation().context, agentWorking: true, tail: 'running dotnet test…' } })
    stub()
    const chat = render()
    await flushPromises()

    expect(chat.find('[data-testid="chat-working"]').exists()).toBe(true)
    expect(chat.find('[data-testid="chat-tail"]').text()).toContain('running dotnet test')
    expect(chat.find('[data-testid="chat-send"]').attributes('disabled')).toBeDefined()
  })

  it("lets a person dismiss an exited agent's question kept on the plan, and says the answer outlives a runner restart (stoat#230)", async () => {
    served = conversation({ waiting: { ...conversation().waiting!, questionId: 'k1' } })
    const deleted: string[] = []
    vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
      if (init?.method === 'DELETE') {
        deleted.push(url)
        return new Response(JSON.stringify({ dismissed: true }), { status: 200 })
      }
      return new Response(JSON.stringify(served), { status: 200 })
    })
    localStorage.setItem('stoat.by', 'jeremy')
    const chat = render()
    await flushPromises()

    expect(chat.text()).toContain('kept on the plan')
    await chat.find('[data-testid="chat-dismiss"]').trigger('click')
    await flushPromises()

    expect(deleted).toEqual(['/api/plans/bobcat-1-0/nodes/dogfood-618/agent-question?question=k1&by=jeremy'])
  })

  it("offers no dismiss for a question only a runner's memory holds", async () => {
    served = conversation()
    stub()
    const chat = render()
    await flushPromises()

    expect(chat.find('[data-testid="chat-dismiss"]').exists()).toBe(false)
  })

  it('says where a reply goes before it is sent', () => {
    expect(replyEffect(null)).toContain('Nothing is waiting')
    expect(replyEffect(conversation().waiting)).toContain('resumes its session')
    expect(replyEffect({ ...conversation().waiting!, source: 'claim' })).toContain('carries on with your answer at once')
    // stoat#263: a reply on a fix callout is a person's one more attempt.
    expect(replyEffect({ ...conversation().waiting!, callout: 'fix' })).toContain('one more attempt, recorded as yours')
  })
})
