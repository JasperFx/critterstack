import { describe, expect, it } from 'vitest'
import { actText, bodyOf, cardKindOf, outcomeText, readAloud, ruleOf, stepsOf, type SpecificationBody } from '../specificationBody'

/**
 * A specification's body as given / when / then lines. The words are `stepsOf`'s in @jasperfx/event-model-vue 0.19+ (but a reasonless refusal),
 * so the drill-down here and Bobcat.Ui's drawer say the same thing; the cases below pin each kind's line.
 */
describe('a specification body as given / when / then', () => {
  it('reads a board example: the prior event, the command received, the event emitted', () => {
    // The shape the CritterCrush board import pushes for AcceptDogSurrender.
    const body: SpecificationBody = {
      status: 'Normal',
      givenEvents: [{ event: 'SurrenderRequestReviewed', values: {}, stream: null, tags: {} }],
      context: [],
      act: { kind: 'MessageReceived', subject: 'AcceptDogSurrender', values: {} },
      outcomes: [{ kind: 'EventEmitted', subject: 'DogSurrenderAccepted', values: {} }],
    }

    expect(stepsOf(body)).toEqual([
      { keyword: 'given', kind: 'GivenEvent', text: 'SurrenderRequestReviewed' },
      { keyword: 'when', kind: 'MessageReceived', text: 'AcceptDogSurrender received' },
      { keyword: 'then', kind: 'EventEmitted', text: 'DogSurrenderAccepted' },
    ])
  })

  it('puts the context first, then events and read models, and writes the values the board gave', () => {
    const steps = stepsOf({
      tenant: 'north',
      clock: '2026-12-02T09:00',
      actor: 'Staff',
      givenEvents: [{ event: 'DogListed', values: { name: 'Rex', age: 3 }, stream: 'dog-1', tags: { shelter: 's1' } }],
      context: [{ readModel: 'Kennels', rows: [{ id: 1 }, { id: 2 }] }, { readModel: 'Shelter', values: { active: true } }],
    })

    expect(steps.map((s) => s.text)).toEqual([
      'tenant north',
      'the clock at 2026-12-02T09:00',
      'actor Staff',
      'DogListed { name: Rex, age: 3 } on dog-1 tagged { shelter: s1 }',
      'Kennels with 2 rows',
      'Shelter { active: true }',
    ])
  })

  it('says each act kind in its own words', () => {
    expect(actText({ kind: 'HttpRequest', method: 'POST', route: '/api/dogs', subject: 'AddDogListing', values: { name: 'Rex' } })).toBe(
      'POST /api/dogs AddDogListing { name: Rex }',
    )
    expect(actText({ kind: 'MessagePublished', subject: 'Ping' })).toBe('Ping published')
    expect(actText({ kind: 'ReadModelQueried', subject: 'Dogs' })).toBe('Dogs queried')
    expect(actText({ kind: 'TimeAdvances', by: '3 days' })).toBe('time advances by 3 days')
    expect(actText({ kind: 'ForeignEventReceived', subject: 'PaymentCleared' })).toBe('PaymentCleared arrives from outside')
    expect(actText({ kind: 'ScheduledMessagesExecute' })).toBe('scheduled messages execute')
    expect(actText({ kind: 'SomethingNew', subject: 'X' })).toBe('SomethingNew X')
  })

  it('says each outcome kind in its own words', () => {
    expect(outcomeText({ kind: 'EventEmitted', subject: 'DogAdopted', ignoredMembers: ['At'] })).toBe('DogAdopted ignoring At')
    expect(outcomeText({ kind: 'ReadModel', subject: 'Dog', shape: 'None' })).toBe('no Dog')
    expect(outcomeText({ kind: 'ReadModel', subject: 'Dogs', shape: 'Rows', match: 'Subset', rows: [{}] })).toBe('Dogs containing 1 row')
    expect(outcomeText({ kind: 'ReadModel', subject: 'Dog', shape: 'Single' })).toBe('Dog exists')
    expect(outcomeText({ kind: 'Refusal', reason: 'shelter not verified', refusalKind: 'ProblemDetails', mentioned: ['ShelterId'] })).toBe(
      'refused: shelter not verified (ProblemDetails) mentioning ShelterId',
    )
    expect(outcomeText({ kind: 'Refusal', reason: 'no', refusalKind: 'Refused' })).toBe('refused: no')
    // A generated HTTP refusal names no reason.
    expect(outcomeText({ kind: 'Refusal', reason: null, refusalKind: 'ProblemDetails' })).toBe('refused (ProblemDetails)')
    expect(outcomeText({ kind: 'MessageCaused', subject: 'Reminder', scheduled: true })).toBe('Reminder scheduled')
    expect(outcomeText({ kind: 'MessageCaused', subject: 'Notify' })).toBe('Notify sent')
    expect(outcomeText({ kind: 'BoundaryExpectation', query: 'dog:1', conflicting: ['DogAdopted'], notConflicting: ['DogFed'] })).toBe(
      'boundary dog:1; conflicts with DogAdopted; not with DogFed',
    )
    expect(outcomeText({ kind: 'NothingEmitted' })).toBe('nothing emitted')
  })

  it('reads a run of the same keyword aloud with "and"', () => {
    const said = readAloud(
      stepsOf({
        givenEvents: [{ event: 'A' }, { event: 'B' }],
        act: { kind: 'MessageReceived', subject: 'C' },
        outcomes: [{ kind: 'EventEmitted', subject: 'D' }, { kind: 'NothingEmitted' }],
      }),
    ).map((s) => `${s.said} ${s.text}`)

    expect(said).toEqual(['given A', 'and B', 'when C received', 'then D', 'and nothing emitted'])
  })

  it('colours a step as the canvas draws its subject', () => {
    expect(cardKindOf({ keyword: 'given', kind: 'GivenEvent', text: '' })).toBe('Event')
    expect(cardKindOf({ keyword: 'when', kind: 'HttpRequest', text: '' })).toBe('Command')
    expect(cardKindOf({ keyword: 'then', kind: 'ReadModel', text: '' })).toBe('ReadModel')
    expect(cardKindOf({ keyword: 'then', kind: 'MessageCaused', text: '' })).toBe('Message')
    expect(cardKindOf({ keyword: 'then', kind: 'Refusal', text: '' })).toBeNull()
  })

  it('finds no body on a spec bound by identity alone, and the rule on the binding before the body', () => {
    expect(bodyOf({ identity: 'F/S' })).toBeNull()
    expect(stepsOf(null)).toEqual([])
    expect(ruleOf({ identity: 'F/S', rule: 'on the binding', body: { rule: 'in the body' } })).toBe('on the binding')
    expect(ruleOf({ identity: 'F/S', body: { rule: 'in the body' } })).toBe('in the body')
  })
})
