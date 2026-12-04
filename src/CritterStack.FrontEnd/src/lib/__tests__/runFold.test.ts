import { describe, expect, it } from 'vitest'
import { foldRuns } from '../runFold'

const run = (id: string, suite: string, verdict: string, framework: string | null = null) => ({ id, suite, verdict, framework })

describe('foldRuns (critterstack#65)', () => {
  it('folds a suite’s passing runs into one line led by the newest, and keeps every other verdict on a line of its own', () => {
    const folded = foldRuns([
      run('5', 'CritterStack.ProjectedSpecs', 'passed'),
      run('4', 'CritterStack.Tests', 'failed'),
      run('3', 'CritterStack.ProjectedSpecs', 'passed'),
      run('2', 'CritterStack.ProjectedSpecs', 'passed'),
      run('1', 'CritterStack.Tests', 'running'),
    ], (x) => x)
    expect(folded.map((x) => [x.latest.id, x.count])).toEqual([['5', 3], ['4', 1], ['1', 1]])
  })

  it('never folds two frameworks of one suite together', () => {
    const folded = foldRuns([run('2', 'Core', 'passed', 'net10.0'), run('1', 'Core', 'passed', 'net11.0')], (x) => x)
    expect(folded.map((x) => x.count)).toEqual([1, 1])
  })
})
