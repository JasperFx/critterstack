import { describe, expect, it } from 'vitest'
import { foldRuns } from '../runFold'

const run = (id: string, suite: string, verdict: string, framework: string | null = null) => ({ id, suite, verdict, framework })

describe('foldRuns (critterstack#65, #74)', () => {
  it('folds a suite’s runs in a row with the same outcome, whatever it is, led by the newest', () => {
    const folded = foldRuns([
      run('6', 'CoreTests', 'passed'),
      run('5', 'CoreTests', 'empty'),
      run('4', 'CoreTests', 'empty'),
      run('3', 'CoreTests', 'empty'),
      run('2', 'CoreTests', 'empty'),
      run('1', 'CoreTests', 'passed'),
    ], (x) => x)
    expect(folded.map((x) => [x.latest.id, x.count])).toEqual([['6', 1], ['5', 4], ['1', 1]])
  })

  it('keeps a failed, running or orphaned run on a line of its own, and folds only runs that follow one another', () => {
    const folded = foldRuns([
      run('5', 'Core', 'failed'),
      run('4', 'Core', 'failed'),
      run('3', 'Core', 'passed'),
      run('2', 'Http', 'passed'),
      run('1', 'Core', 'passed'),
    ], (x) => x)
    expect(folded.map((x) => [x.latest.id, x.count])).toEqual([['5', 1], ['4', 1], ['3', 1], ['2', 1], ['1', 1]])
  })

  it('never folds two frameworks of one suite together', () => {
    const folded = foldRuns([run('2', 'Core', 'passed', 'net10.0'), run('1', 'Core', 'passed', 'net11.0')], (x) => x)
    expect(folded.map((x) => x.count)).toEqual([1, 1])
  })
})
