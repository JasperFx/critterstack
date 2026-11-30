import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElMessageBox } from 'element-plus'
import NodeEditor from '../NodeEditor.vue'
import type { NodeStatus } from '@/stores/plans-store'
import type { NodeDraft, NodeEditorRequest, PlanEdit } from '@/lib/nodeAuthoring'

function node(id: string, overrides: Partial<NodeStatus> = {}): NodeStatus {
  return {
    id, kind: 'test-run-gate', title: `Title of ${id}`, status: 'waiting', ready: false, ref: null, detail: null,
    observedTitle: null, assignees: null, openPrs: null, observedAt: null, dependsOn: [], runId: null,
    checks: null, claimedBy: null, note: null, claimHealth: null, claimHealthReason: null, claimSession: null,
    plan: 'outbox', color: '#123', unblocks: 0, unblocksPlans: [], ...overrides,
  }
}

const nodes = [
  node('core', { status: 'done' }),
  node('pass', { dependsOn: ['core'], approvedForAgents: null }),
  node('sqlserver', { dependsOn: ['pass'] }),
  node('marten', { status: 'running', claimedBy: 'stoat-runner', dependsOn: ['core'] }),
]

const detail = {
  slug: 'outbox',
  nodes: [
    { id: 'pass', kind: 'test-run-gate', title: 'Pass steps', repo: null, issue: null, pr: null, merge: null, package: null, feed: null,
      bump: null, version: null, manifest: null, slice: null, pattern: null, domain: null, specs: [],
      steps: [{ id: 'core', title: 'CoreTests', run: 'dotnet test' }], dependsOn: ['core'] },
  ],
}

let requests: { url: string; method: string; body: unknown }[] = []

beforeEach(() => {
  setActivePinia(createPinia())
  localStorage.setItem('stoat.by', 'jeremy')
  requests = []
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    requests.push({ url, method, body: init?.body ? JSON.parse(String(init.body)) : undefined })
    const body = method === 'GET' && url === '/api/plans/outbox' ? detail : {}
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(body) } as Response)
  })
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

type Exposed = {
  draft: NodeDraft
  original: NodeDraft | null
  edits: PlanEdit[]
  preview: { notes: string[]; warnings: string[] }
  save: () => Promise<void>
  remove: () => Promise<void>
  addDownstream: () => void
}

async function render(request: NodeEditorRequest) {
  const wrapper = mount(NodeEditor, {
    props: { slug: 'outbox', nodes, request },
    // ElSelect recurses forever when rendered open in jsdom; the tests drive the draft directly, and the
    // real selects are checked in a browser.
    global: { plugins: [ElementPlus], stubs: { teleport: true, ElSelect: true, ElOption: true } },
  })
  await flushPromises()
  return { wrapper, vm: wrapper.vm as unknown as Exposed }
}

const writes = () => requests.filter((r) => r.method !== 'GET')

describe('NodeEditor', () => {
  it('adds a node downstream of the ones it was opened with, and the nodes chosen to need it', async () => {
    const { wrapper, vm } = await render({ mode: 'add', dependsOn: ['core'] })
    vm.draft.id = 'steps'
    vm.draft.neededBy = ['sqlserver']
    await flushPromises()

    expect(wrapper.text()).toContain("'steps' will be ready as soon as it is added")
    expect(wrapper.text()).toContain("'sqlserver' will wait on 'steps'")

    await vm.save()

    expect(writes()).toEqual([
      { url: '/api/plans/outbox/nodes', method: 'POST', body: { node: { id: 'steps', kind: 'test-run-gate', dependsOn: ['core'] }, by: 'jeremy' } },
      { url: '/api/plans/outbox/nodes/sqlserver/depends-on', method: 'POST', body: { dependsOn: 'steps', by: 'jeremy' } },
    ])
    expect(wrapper.emitted('saved')).toHaveLength(1)
  })

  it('opens an existing node from the plan’s own word on it, with this plan’s dependents', async () => {
    const { vm } = await render({ mode: 'edit', id: 'pass' })

    expect(requests[0]).toMatchObject({ url: '/api/plans/outbox', method: 'GET' })
    expect(vm.original?.title).toBe('Pass steps')
    expect(vm.draft.steps).toEqual([{ id: 'core', title: 'CoreTests', run: 'dotnet test', cwd: '', env: '', timeout: '' }])
    expect(vm.draft.neededBy).toEqual(['sqlserver'])
    expect(vm.edits).toEqual([])
  })

  it('warns before an upstream goes under a node an agent is working', async () => {
    const { wrapper, vm } = await render({ mode: 'edit', id: 'pass' })
    vm.draft.neededBy = ['sqlserver', 'marten']
    await flushPromises()

    expect(wrapper.text()).toContain("an agent is working 'marten' now, and it was launched without 'pass'")
  })

  it('removes a node after a confirm that names its dependents, unlinking them first', async () => {
    const confirm = vi.spyOn(ElMessageBox, 'confirm').mockResolvedValue('confirm' as never)
    const { wrapper, vm } = await render({ mode: 'edit', id: 'pass' })

    await vm.remove()

    expect(confirm.mock.calls[0][0]).toContain("'sqlserver' depends on 'pass'")
    expect(writes()).toEqual([
      { url: '/api/plans/outbox/nodes/sqlserver/depends-on?dependsOn=pass&by=jeremy', method: 'DELETE', body: undefined },
      { url: '/api/plans/outbox/nodes/pass?by=jeremy', method: 'DELETE', body: undefined },
    ])
    expect(wrapper.emitted('saved')).toHaveLength(1)
  })

  it('removes nothing when the confirm is dismissed', async () => {
    vi.spyOn(ElMessageBox, 'confirm').mockRejectedValue('cancel')
    const { vm } = await render({ mode: 'edit', id: 'pass' })

    await vm.remove()

    expect(writes()).toEqual([])
  })

  it('shows the server’s refusal as it came back, and stays open', async () => {
    vi.stubGlobal('fetch', (url: string, init?: RequestInit) => {
      const method = init?.method ?? 'GET'
      requests.push({ url, method, body: init?.body ? JSON.parse(String(init.body)) : undefined })
      return Promise.resolve({
        ok: method === 'GET', status: method === 'GET' ? 200 : 400,
        json: () => Promise.resolve(method === 'GET' ? detail : { errors: ["node 'steps': 'pattern' does not apply to this node kind"] }),
      } as Response)
    })
    const { wrapper, vm } = await render({ mode: 'add' })
    vm.draft.id = 'steps'

    await vm.save()
    await flushPromises()

    expect(wrapper.text()).toContain("'pattern' does not apply to this node kind")
    expect(wrapper.emitted('saved')).toBeUndefined()
  })

  it('starts a node downstream of the one being edited', async () => {
    const { vm } = await render({ mode: 'edit', id: 'pass' })

    vm.addDownstream()

    expect(vm.original).toBeNull()
    expect(vm.draft.dependsOn).toEqual(['pass'])
  })
})
