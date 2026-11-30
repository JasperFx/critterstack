import { afterEach, describe, expect, it } from 'vitest'
import { enableAutoUnmount, mount } from '@vue/test-utils'
import FailingTests from '../FailingTests.vue'
import type { FailingTest } from '@/stores/plans-store'

/** stoat#269 — the zoom's list of a red step's failing tests, each linked to the failing_spec read of it. */
enableAutoUnmount(afterEach)

function test(name: string, message: string | null = null): FailingTest {
  return { name, message, runId: 'run-1', uid: name }
}

describe('FailingTests', () => {
  it('lists every failing test linked to its spec page, a test with no message by its name alone', () => {
    const list = mount(FailingTests, {
      props: { failure: 'tests', failedTests: 2, failing: [test('Orders/a refund', 'Expected 6, got 8'), test('CoreTests.OrderTests.ships')] },
    })

    expect(list.find('[data-test="failure-kind"]').text()).toBe('2 tests failed')
    const items = list.findAll('[data-test="failing-test"]')
    expect(items.map((x) => x.text())).toEqual(['Orders/a refund: Expected 6, got 8', 'CoreTests.OrderTests.ships'])
    expect(items[0]!.find('a').attributes('href')).toBe('http://localhost:5525/runs/run-1/specs/Orders%2Fa%20refund')
    expect(list.text()).not.toContain('no message')
    expect(list.find('[data-test="failing-more"]').exists()).toBe(false)
  })

  it('says a build that died, hatched, with no tests to list', () => {
    const list = mount(FailingTests, { props: { failure: 'build', failedTests: null, failing: null } })
    expect(list.find('[data-test="gate-failure"]').classes()).toContain('is-failure-build')
    expect(list.find('[data-test="failure-kind"]').text()).toBe('the build failed: no test result arrived')
    expect(list.findAll('[data-test="failing-test"]')).toHaveLength(0)
  })

  it('renders nothing for a step that is not red', () => {
    expect(mount(FailingTests, { props: { failure: null } }).find('[data-test="gate-failure"]').exists()).toBe(false)
  })
})
