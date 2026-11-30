import { afterEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus, { ElMessageBox } from 'element-plus'
import ReviewFindings from '../ReviewFindings.vue'
import type { ReviewRecord } from '@/lib/reviews'

/** stoat#125: the dialog a person decides a review's findings in. */
const review = (overrides: Partial<ReviewRecord> = {}): ReviewRecord => ({
  submitted: true, agent: 'claude', summary: 'Read the whole branch.', signedOffBy: null,
  findings: [
    { id: 'f1', title: 'Inline send only queues', brief: 'Send inline.', severity: 'critical', steps: null, decision: null, nodeId: null, reason: null, by: null },
    { id: 'f2', title: 'Rename', brief: 'Taste.', severity: null, steps: null, decision: 'rejected', nodeId: null, reason: 'taste', by: 'jeremy' },
  ],
  ...overrides,
})

function render(record: ReviewRecord) {
  return mount(ReviewFindings, {
    props: { slug: 'outbox', node: 'review', review: record, open: true },
    global: { plugins: [ElementPlus], stubs: { teleport: true } },
  })
}

describe('ReviewFindings', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
  })

  it('offers an open finding for acceptance with its proposed fix node, and shows a decided one as decided', async () => {
    const posted: { url: string; body: unknown }[] = []
    vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
      posted.push({ url, body: JSON.parse(String(init!.body)) })
      return new Response('{}', { status: 200 })
    })
    localStorage.setItem('stoat.by', 'jeremy')
    const dialog = render(review())
    await flushPromises()

    const [open, rejected] = dialog.findAll('.bm-review-finding')
    expect(rejected!.find('.bm-review-decided').text()).toBe('rejected by jeremy: taste')
    expect((open!.find('.bm-review-fix-id input').element as unknown as { value: string }).value).toBe('review-f1')

    await open!.find('.bm-review-accept').trigger('click')
    await flushPromises()

    expect(posted).toEqual([{ url: '/api/plans/outbox/nodes/review/findings/f1/accept', body: { node: { id: 'review-f1', title: 'Inline send only queues', brief: 'Send inline.' }, by: 'jeremy' } }])
    expect(dialog.emitted('changed')).toHaveLength(1)
  })

  it('rejects only after asking why', async () => {
    const posted: string[] = []
    vi.stubGlobal('fetch', async (url: string) => {
      posted.push(url)
      return new Response('{}', { status: 200 })
    })
    vi.spyOn(ElMessageBox, 'prompt').mockResolvedValue({ value: 'already handled', action: 'confirm' } as never)
    const dialog = render(review())
    await flushPromises()

    await dialog.find('.bm-review-reject').trigger('click')
    await flushPromises()

    expect(posted).toEqual(['/api/plans/outbox/nodes/review/findings/f1/reject'])
  })

  it('asks a person to sign off a review that found nothing', async () => {
    const dialog = render(review({ findings: [] }))
    await flushPromises()

    expect(dialog.text()).toContain('A review is done only when a person says so.')
    expect(dialog.find('.bm-review-sign-off').exists()).toBe(true)
  })

  it('shows a red gate\'s finding with its cause and evidence, and accepts it as an issue in the suggested repository or a person\'s step', async () => {
    // stoat#270: an unedited brief is left to the server, whose proposal carries the failing tests.
    const posted: { url: string; body: unknown }[] = []
    vi.stubGlobal('fetch', async (url: string, init?: RequestInit) => {
      posted.push({ url, body: JSON.parse(String(init!.body)) })
      return new Response('{}', { status: 200 })
    })
    localStorage.setItem('stoat.by', 'jeremy')
    const gateFindings = review({
      findings: [
        {
          id: 'f1', title: 'Decimal precision', brief: 'Pin the column.', severity: null, steps: null, decision: null, nodeId: null, reason: null, by: null,
          cause: 'product', repository: 'JasperFx/marten', fixKind: null,
          evidence: { failingTests: ['Documents/Stores a decimal'], step: 'core', framework: 'net11.0', rerun: 'fails alone too' },
        },
        {
          id: 'f2', title: 'No Xcode', brief: 'Install Xcode 17.', severity: null, steps: null, decision: null, nodeId: null, reason: null, by: null,
          cause: 'environment', repository: null, fixKind: 'person', evidence: null,
        },
      ],
    })
    const dialog = mount(ReviewFindings, {
      props: { slug: 'net11', node: 'marten-gate', review: gateFindings, open: true, kind: 'test-run-gate' },
      global: { plugins: [ElementPlus], stubs: { teleport: true } },
    })
    await flushPromises()

    expect(dialog.text()).toContain('Diagnosed by claude')
    const [product, environment] = dialog.findAll('.bm-review-finding')
    expect(product!.find('.bm-review-finding-cause').text()).toBe('product')
    expect(product!.find('.bm-review-failing').text()).toContain('Documents/Stores a decimal')
    expect(product!.find('.bm-review-accept').text()).toBe('Accept as an issue')
    expect(environment!.find('.bm-review-accept').text()).toBe("Accept as a person's step")
    expect(environment!.find('.bm-review-fix-repo').exists()).toBe(false)

    await product!.find('.bm-review-accept').trigger('click')
    await flushPromises()
    await environment!.find('.bm-review-accept').trigger('click')
    await flushPromises()

    expect(posted).toEqual([
      { url: '/api/plans/net11/nodes/marten-gate/findings/f1/accept', body: { node: { id: 'marten-gate-f1', title: 'Decimal precision', kind: 'issue', repo: 'JasperFx/marten' }, by: 'jeremy' } },
      { url: '/api/plans/net11/nodes/marten-gate/findings/f2/accept', body: { node: { id: 'marten-gate-f2', title: 'No Xcode', kind: 'person' }, by: 'jeremy' } },
    ])
  })

  it('never offers to sign off a gate: its runs decide it', async () => {
    const dialog = mount(ReviewFindings, {
      props: { slug: 'net11', node: 'marten-gate', review: review({ findings: [] }), open: true, kind: 'test-run-gate' },
      global: { plugins: [ElementPlus], stubs: { teleport: true } },
    })
    await flushPromises()

    expect(dialog.find('.bm-review-sign-off').exists()).toBe(false)
  })
})
