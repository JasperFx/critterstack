import { describe, expect, it } from 'vitest'
import { highlightYaml, type YamlToken } from '../yamlHighlight'

const kinds = (line: YamlToken[]) => line.map((t) => `${t.kind}:${t.text}`)

describe('highlightYaml', () => {
  it('keeps every character, so the text a reader copies is the text the server sent', () => {
    const yaml = "schema: 1\nplan: coord\ncolor: '#0ea5e9'\nnodes:\n  - id: design\n    depends_on: [a, 'b, c']\n"
    const lines = highlightYaml(yaml)
    expect(lines.map((l) => l.map((t) => t.text).join(''))).toEqual(yaml.replace(/\n$/, '').split('\n'))
  })

  it('reads a key, its colon and a number', () => {
    expect(kinds(highlightYaml('schema: 1')[0])).toEqual(['key:schema', 'punct::', 'text: ', 'number:1'])
  })

  it('reads a list item that opens with a key', () => {
    expect(kinds(highlightYaml('  - id: design')[0])).toEqual([
      'text:  ', 'punct:-', 'text: ', 'key:id', 'punct::', 'text: ', 'string:design',
    ])
  })

  it('treats a quoted hash as a string, not a comment', () => {
    expect(kinds(highlightYaml("color: '#0ea5e9'")[0])).toEqual(['key:color', 'punct::', 'text: ', "string:'#0ea5e9'"])
  })

  it('splits a flow list on commas outside quotes', () => {
    expect(kinds(highlightYaml("depends_on: [a, 'b, c']")[0])).toEqual([
      'key:depends_on', 'punct::', 'text: ', 'punct:[', 'string:a', 'punct:,', 'text: ', "string:'b, c'", 'punct:]',
    ])
  })

  it('renders a comment line as a comment', () => {
    expect(kinds(highlightYaml('# exported')[0])).toEqual(['comment:# exported'])
  })

  it('reads a key with nothing after it', () => {
    expect(kinds(highlightYaml('nodes:')[0])).toEqual(['key:nodes', 'punct::'])
  })
})
