import { describe, expect, it } from 'vitest'
import { claimIsWorking, isFailingInProgress, isWorked, landingText, landingTitle, nextWorked, shownDetail, showsReady, shownStatus, statusChanges } from '@/lib/cardMotion'

/**
 * The plan page's motion: which cards an agent is on (the spinner), which cards just changed status
 * (the flash), and the "go to running" button's cycle. Pure, so the page only draws what this decides.
 */
describe('isWorked', () => {
  it('is a live claim or an observed run', () => {
    expect(isWorked({ claimedBy: 'claude', status: 'waiting' })).toBe(true)
    expect(isWorked({ claimedBy: null, status: 'running' })).toBe(true)
  })

  it('is never a node nobody holds and nothing runs', () => {
    expect(isWorked({ claimedBy: null, status: 'done' })).toBe(false)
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

describe('a failed card an agent is still on', () => {
  const failing = { claimedBy: 'claude' as string | null, status: 'failed', ready: true, detail: 'step http exited 1 after 7s: error NETSDK1005' }

  it('reads failing, says the agent is still on it, and is not offered as ready', () => {
    expect(isFailingInProgress(failing)).toBe(true)
    expect(shownStatus(failing)).toBe('failing')
    expect(shownDetail(failing)).toBe('agent still on it — step http exited 1 after 7s: error NETSDK1005')
    expect(showsReady(failing)).toBe(false)
  })

  it('never softens a failure nobody holds', () => {
    // No live claim: the failure is the verdict, and the node is up for grabs.
    const node = { ...failing, claimedBy: null }
    expect(shownStatus(node)).toBe('failed')
    expect(shownDetail(node)).toBe('step http exited 1 after 7s: error NETSDK1005')
    expect(showsReady(node)).toBe(true)
  })

  it('leaves every other status as derived, and never shows ready on a node an agent holds', () => {
    expect(shownStatus({ claimedBy: 'claude', status: 'waiting' })).toBe('waiting')
    expect(showsReady({ claimedBy: 'claude', ready: true })).toBe(false)
    expect(showsReady({ claimedBy: null, ready: false })).toBe(false)
  })
})

describe('a claim the session probe sees stalled or gone (critterstack#17)', () => {
  const failing = { claimedBy: 'claude' as string | null, status: 'failed', ready: true, detail: 'step http exited 1 after 7s' }

  it('never softens a failure, and never spins, while a claim one it cannot see still does', () => {
    for (const claimHealth of ['stalled', 'orphaned']) {
      const node = { ...failing, claimHealth }
      expect(shownStatus(node)).toBe('failed')
      expect(shownDetail(node)).toBe('step http exited 1 after 7s')
      expect(isWorked(node)).toBe(false)
      expect(claimIsWorking(node)).toBe(false)
    }
    for (const claimHealth of ['held', 'unlinked', 'unknown', null]) {
      const node = { ...failing, claimHealth }
      expect(shownStatus(node)).toBe('failing')
      expect(isWorked(node)).toBe(true)
    }
  })

  it('still offers no ready badge on a node a stalled claim holds: its lease holds it until it runs out', () => {
    expect(showsReady({ claimedBy: 'claude', ready: true })).toBe(false)
  })
})

describe('isWorked, with the session probe (restored with critterstack#17)', () => {
  it('is a held claim or an observed run', () => {
    expect(isWorked({ claimedBy: 'claude', claimHealth: 'held', status: 'waiting' })).toBe(true)
    expect(isWorked({ claimedBy: null, claimHealth: null, status: 'running' })).toBe(true)
  })

  it('is never a claim whose agent is not there', () => {
    // A stalled or orphaned claim is the wait-trap or a dead agent: a spinner would say the opposite.
    expect(isWorked({ claimedBy: 'claude', claimHealth: 'stalled', status: 'waiting' })).toBe(false)
    expect(isWorked({ claimedBy: 'gemini', claimHealth: 'orphaned', status: 'failed' })).toBe(false)
    expect(isWorked({ claimedBy: null, claimHealth: null, status: 'done' })).toBe(false)
  })
})

describe('a failed card whose agent is not there (restored with critterstack#17)', () => {
  const failing = { claimedBy: 'claude' as string | null, status: 'failed', ready: true, detail: 'step http exited 1 after 7s: error NETSDK1005' }

  it('never softens a failure whose agent is not there', () => {
    // A stalled or orphaned claim, or none: the failure is the verdict. An unlinked claim counts by its lease since #17.
    for (const node of [{ ...failing, claimHealth: 'stalled' }, { ...failing, claimHealth: 'orphaned' }, { ...failing, claimedBy: null, claimHealth: null }]) {
      expect(shownStatus(node)).toBe('failed')
      expect(shownDetail(node)).toBe('step http exited 1 after 7s: error NETSDK1005')
    }
  })
})

describe('a done card still landing its PR', () => {
  it('keeps the done pill and says the PR beside it', () => {
    const node = { claimedBy: null, status: 'done', landing: { pr: 790 } }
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

describe('the card says its title once (critterstack#64)', () => {
  const base = { claimedBy: null, status: 'open', note: null, detail: null }
  it('leaves the GitHub title off the detail line when it is the card’s title', () => {
    expect(shownDetail({ ...base, title: 'Read the cold part of an event stream', observedTitle: 'Read the cold part of an event stream' })).toBe('')
    expect(shownDetail({ ...base, title: '', observedTitle: 'Stands in for a missing title' })).toBe('')
    expect(shownDetail({ ...base, title: 'Cold events', observedTitle: 'Read the cold part of an event stream' })).toBe('Read the cold part of an event stream')
  })
})
