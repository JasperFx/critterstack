import { describe, expect, it } from 'vitest'
import { HOLD_STALE_MS, pickVoice, sentences, shouldHold } from '../browserVoice'

/** Speaking in the browser (critterstack#54): one tab holds the voice, a sentence at a time, each agent its own voice. */
describe('the browser voice', () => {
  it('lets one tab hold the voice, and another take it only once the holder has gone quiet', () => {
    const now = 1_000_000
    expect(shouldHold(null, 'b', now)).toBe(true)
    expect(shouldHold({ tab: 'a', at: now - 1_000 }, 'b', now)).toBe(false)
    expect(shouldHold({ tab: 'a', at: now - 1_000 }, 'a', now)).toBe(true)
    expect(shouldHold({ tab: 'a', at: now - HOLD_STALE_MS - 1 }, 'b', now)).toBe(true)
  })

  it('says a message a sentence at a time, none too long for Chrome', () => {
    expect(sentences('gate: the Kafka suite passed. The RabbitMQ one is next!')).toEqual(['gate: the Kafka suite passed.', 'The RabbitMQ one is next!'])
    const long = sentences(Array.from({ length: 60 }, () => 'word').join(' '), 50)
    expect(long.length).toBeGreaterThan(1)
    expect(long.every((x) => x.length <= 50)).toBe(true)
  })

  it('gives each agent its own voice when voices per agent are on, and the same one each time', () => {
    const names = ['Samantha', 'Daniel', 'Karen']
    expect(pickVoice({ speaker: 'gate', voice: 'Daniel' }, names, true)).toBe('Daniel')
    const mine = pickVoice({ speaker: 'docs', voice: 'NotHere' }, names, true)
    expect(names).toContain(mine)
    expect(pickVoice({ speaker: 'docs', voice: null }, names, true)).toBe(mine)
    expect(pickVoice({ speaker: 'docs', voice: 'Daniel' }, names, false)).toBeNull()
  })
})
