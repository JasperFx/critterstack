import { describe, expect, it } from 'vitest'
import { startCommand } from '@/lib/startCommand'

describe('startCommand', () => {
  it('names the node and its skills', () => {
    expect(startCommand('board', { id: 'import', skills: ['a', 'b'] })).toBe(
      "claude 'Work critterstack node board/import. Read it with get_node, then claim it with claim_node. Load the skills it names first: a, b.'",
    )
  })

  it('says nothing about skills for a node with none', () => {
    expect(startCommand('board', { id: 'import', skills: null })).not.toContain('skills')
  })

  it('keeps a quote from ending the shell string', () => {
    expect(startCommand("o'brien", { id: 'x' })).toContain("o'\\''brien")
  })
})
