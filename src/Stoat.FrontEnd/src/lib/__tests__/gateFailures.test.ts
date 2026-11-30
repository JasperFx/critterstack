import { describe, expect, it } from 'vitest'
import type { FailingTest, GateStepView } from '@/stores/plans-store'
import { failingHref, failingLine, failureChip, failureTitle, failureWords, zoomFailing } from '../gateSteps'

/** stoat#269 — a red step says what kind of red it is and which tests failed, in the card's chip and the zoom. */
function step(overrides: Partial<GateStepView> = {}): GateStepView {
  return { id: 'core', title: null, run: null, state: 'failed', exitCode: 1, at: null, ...overrides }
}

function test(name: string, message: string | null = null): FailingTest {
  return { name, message, runId: 'run-1', uid: name }
}

describe('failureChip', () => {
  it('reads build ✕ for a build that died and tests ✕ with the count for failing tests', () => {
    expect(failureChip(step({ failure: 'build' }))).toBe('build ✕')
    expect(failureChip(step({ failure: 'tests', failedTests: 12 }))).toBe('tests ✕ 12')
    expect(failureChip(step({ failure: 'tests', failedTests: null }))).toBe('tests ✕')
    expect(failureChip(step({ failure: 'timeout' }))).toBe('timeout ✕')
    expect(failureChip(step({ failure: 'abandoned' }))).toBe('gone ✕')
  })

  it('adds nothing for a step that is not red, a mismatch, or one nothing says the kind of', () => {
    expect(failureChip(step({ state: 'passed' }))).toBeNull()
    expect(failureChip(step({ failure: 'mismatch' }))).toBeNull()
    expect(failureChip(step({ failure: null }))).toBeNull()
  })
})

describe('failing tests', () => {
  it('a failing test with no message is its name alone, never "no message"', () => {
    expect(failingLine(test('CoreTests.OrderTests.an_order_ships'))).toBe('CoreTests.OrderTests.an_order_ships')
    expect(failingLine(test('Orders/a refund', 'Expected 6, got 8'))).toBe('Orders/a refund: Expected 6, got 8')
  })

  it('links the failing_spec read: the specification page in the run it failed in, on bobcat ui', () => {
    expect(failingHref(test('Orders/a refund'))).toBe('http://localhost:5525/runs/run-1/specs/Orders%2Fa%20refund')
  })

  it('the tooltip says the kind, the tests the card carries and how many more there are', () => {
    const red = step({ failure: 'tests', failedTests: 7, failing: [test('Orders/a', 'boom'), test('Orders/b')] })
    expect(failureTitle(red)).toBe('7 tests failed\nOrders/a: boom\nOrders/b\n…and 5 more')
    expect(failureTitle(step({ failure: 'build' }))).toBe('the build failed: no test result arrived')
    expect(failureTitle(step({ state: 'passed' }))).toBe('')
    expect(failureWords(step({ failure: 'tests', failedTests: 1 }))).toBe('1 test failed')
  })

  it('the zoom lists the detail read whole when it says the same kind of red as the card, else the card', () => {
    const card = step({ failure: 'tests', failedTests: 7, failing: [test('a'), test('b')] })
    const read = step({ failure: 'tests', failedTests: 7, failing: ['a', 'b', 'c', 'd', 'e', 'f', 'g'].map((x) => test(x)) })
    expect(zoomFailing(card, read).map((x) => x.name)).toEqual(['a', 'b', 'c', 'd', 'e', 'f', 'g'])

    // A detail fetched before the latest push says another kind: the card in front wins.
    expect(zoomFailing(card, step({ failure: 'build', failing: [test('x'), test('y'), test('z')] })).map((x) => x.name)).toEqual(['a', 'b'])
    expect(zoomFailing(card, null).map((x) => x.name)).toEqual(['a', 'b'])
  })
})
