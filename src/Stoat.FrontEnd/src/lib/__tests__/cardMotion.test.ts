import { describe, expect, it } from 'vitest'
import { isFailingInProgress, isWorked, landingText, landingTitle, nextWorked, shownDetail, showsReady, shownStatus, statusChanges } from '@/lib/cardMotion'

/**
 * The plan page's motion: which cards an agent is on (the spinner), which cards just changed status
 * (the flash), and the "go to running" button's cycle. Pure, so the page only draws what this decides.
 */
describe('isWorked', () => {
  it('is a held claim or an observed run', () => {
    expect(isWorked({ claimHealth: 'held', status: 'waiting' })).toBe(true)
    expect(isWorked({ claimHealth: null, status: 'running' })).toBe(true)
  })

  it('is never a claim whose agent is not there', () => {
    // A stalled or orphaned claim is the wait-trap or a dead agent: a spinner would say the opposite.
    expect(isWorked({ claimHealth: 'stalled', status: 'waiting' })).toBe(false)
    expect(isWorked({ claimHealth: 'orphaned', status: 'failed' })).toBe(false)
    expect(isWorked({ claimHealth: null, status: 'done' })).toBe(false)
  })
})

describe('statusChanges', () => {
  it('names the cards whose status moved since the last status', () => {
    const before = new Map([['a', 'waiting'], ['b', 'running'], ['c', 'done']])
    const after = new Map([['a', 'running'], ['b', 'done'], ['c', 'done']])

    expect(statusChanges(before, after)).toEqual(['a', 'b'])
  })

  it('never flashes the whole board on the first load', () => {
    expect(statusChanges(null, new Map([['a', 'running']]))).toEqual([])
  })

  it('never flashes a card that was just added: it has no status to change from', () => {
    expect(statusChanges(new Map([['a', 'done']]), new Map([['a', 'done'], ['b', 'waiting']]))).toEqual([])
  })
})

describe('nextWorked', () => {
  const order = ['a', 'b', 'c', 'd']

  it('starts at the first worked card in board order', () => {
    expect(nextWorked(order, new Set(['c', 'b']), null)).toBe('b')
  })

  it('moves to the next worked card after the one shown, and wraps', () => {
    const worked = new Set(['b', 'd'])
    expect(nextWorked(order, worked, 'b')).toBe('d')
    expect(nextWorked(order, worked, 'd')).toBe('b')
  })

  it('starts over when the card it showed is no longer worked', () => {
    expect(nextWorked(order, new Set(['d']), 'b')).toBe('d')
  })

  it('is null with nothing worked', () => {
    expect(nextWorked(order, new Set(), 'b')).toBeNull()
  })
})

describe('a failed card an agent is still on (stoat#121)', () => {
  const failing = { claimHealth: 'held', status: 'failed', ready: true, detail: 'step http exited 1 after 7s: error NETSDK1005' }

  it('reads failing, says the agent is still on it, and is not offered as ready', () => {
    expect(isFailingInProgress(failing)).toBe(true)
    expect(shownStatus(failing)).toBe('failing')
    expect(shownDetail(failing)).toBe('agent still on it — step http exited 1 after 7s: error NETSDK1005')
    expect(showsReady(failing)).toBe(false)
  })

  it('never softens a failure whose agent is not there', () => {
    // A stalled or orphaned claim, or none: the failure is the verdict, and the node is up for grabs.
    for (const claimHealth of ['stalled', 'orphaned', 'unlinked', null]) {
      const node = { ...failing, claimHealth }
      expect(shownStatus(node)).toBe('failed')
      expect(shownDetail(node)).toBe('step http exited 1 after 7s: error NETSDK1005')
      expect(showsReady(node)).toBe(true)
    }
  })

  it('leaves every other status as derived, and never shows ready on a node an agent holds', () => {
    expect(shownStatus({ claimHealth: 'held', status: 'waiting' })).toBe('waiting')
    expect(showsReady({ claimHealth: 'held', ready: true })).toBe(false)
    expect(showsReady({ claimHealth: null, ready: false })).toBe(false)
  })
})

describe('a done card still landing its PR (stoat#261)', () => {
  it('keeps the done pill and says the PR beside it', () => {
    const node = { claimHealth: null, status: 'done', landing: { pr: 790 } }
    expect(shownStatus(node)).toBe('done')
    expect(landingText(node)).toBe('landing #790')
    expect(landingTitle(node)).toContain('PR #790')
  })

  it('says nothing once the PR merged or was closed', () => {
    expect(landingText({ status: 'done', landing: null })).toBeNull()
    expect(landingText({ status: 'done' })).toBeNull()
    expect(landingTitle({ landing: null })).toBeUndefined()
  })
})

describe('a ready node held back for a shared resource (stoat#101)', () => {
  it('shows what it waits on instead of ready', () => {
    expect(showsReady({ claimHealth: null, ready: true, waitingOn: ['postgres'] })).toBe(false)
    expect(showsReady({ claimHealth: null, ready: true, waitingOn: [] })).toBe(true)
    expect(showsReady({ claimHealth: null, ready: true, waitingOn: null })).toBe(true)
  })
})
