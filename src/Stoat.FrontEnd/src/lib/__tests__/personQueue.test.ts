import { describe, expect, it } from 'vitest'
import type { NeedsHumanItem } from '@/lib/needsHuman'
import { actionOf, follow, headline, position, queueItems, step } from '../personQueue'

function item(key: string, overrides: Partial<NeedsHumanItem> = {}): NeedsHumanItem {
  return { reason: 'review', key, title: key, why: 'waiting', href: null, to: null, plan: 'p', node: key, color: null, resume: null, ...overrides }
}

const [a, b, c, d] = ['a', 'b', 'c', 'd'].map((x) => item(x))

describe('the queue of what waits on you (stoat#223)', () => {
  it('walks what is asked of a person, never information', () => {
    expect(queueItems([a!, item('limit', { reason: 'limit', info: true }), b!]).map((x) => x.key)).toEqual(['a', 'b'])
  })

  it('says where you are as "of" the count', () => {
    expect(position([a!, b!, c!], 'b')).toMatchObject({ index: 2, count: 3 })
    expect(position([a!, b!], 'gone')).toBeNull()
    expect(headline(item('q', { reason: 'question' }), 1, 7)).toBe('Question 1 of 7')
  })

  it('moves with Previous and Next without clearing anything, and stops at either end', () => {
    expect(step([a!, b!, c!], 'a', 1)).toBe('b')
    expect(step([a!, b!, c!], 'c', 1)).toBe('c')
    expect(step([a!, b!, c!], 'a', -1)).toBe('a')
    expect(step([], 'a', 1)).toBeNull()
  })

  it('never moves you off what you are reading when something arrives ahead of it', () => {
    expect(follow([b!, c!], [a!, b!, c!], 'b')).toEqual({ key: 'b', cleared: false })
  })

  it('moves to the next one when the item in front clears', () => {
    expect(follow([a!, b!, c!], [a!, c!], 'b')).toEqual({ key: 'c', cleared: true })
  })

  it('skips past ones that cleared at the same time, and goes back round to what was skipped once at the end', () => {
    expect(follow([a!, b!, c!, d!], [a!, d!], 'b')).toEqual({ key: 'd', cleared: true })
    expect(follow([a!, b!, c!], [a!], 'c')).toEqual({ key: 'a', cleared: true })
  })

  it('ends with nothing once everything has cleared', () => {
    expect(follow([a!], [], 'a')).toEqual({ key: null, cleared: true })
  })

  it('answers a question, approves a go-ahead and marks a node of yours done in place; the rest opens where it is handled', () => {
    expect(actionOf(item('q', { reason: 'question' }))).toBe('answer')
    expect(actionOf(item('g', { reason: 'go-ahead' }))).toBe('approve')
    expect(actionOf(item('m', { reason: 'person' }))).toBe('mark-done')
    expect(actionOf(item('r', { reason: 'review' }))).toBe('open')
    expect(actionOf(item('q', { reason: 'question', node: null }))).toBe('open')
  })

  it('answers a runner\'s fix callout about a node in the chat, and opens a red main, which names no node (stoat#263)', () => {
    expect(actionOf(item('f', { reason: 'fix' }))).toBe('answer')
    expect(actionOf(item('main-red', { reason: 'fix', node: null }))).toBe('open')
  })
})
