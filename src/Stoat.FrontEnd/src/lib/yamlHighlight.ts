/**
 * A YAML highlighter for the plan export (stoat#65) — tokens, not HTML, so the view renders
 * spans and nothing the server sent is ever parsed as markup. It is deliberately a line-at-a-time
 * reader of the shapes a plan document uses (keys, list items, flow lists, quoted and plain
 * scalars, comments), not a YAML parser: a line it does not recognise renders as plain text,
 * which is the right failure for a viewer.
 */
export type YamlTokenKind = 'key' | 'punct' | 'string' | 'number' | 'literal' | 'comment' | 'text'

export interface YamlToken {
  kind: YamlTokenKind
  text: string
}

const KEY = /^([A-Za-z0-9_][A-Za-z0-9_.-]*)(:)(?=\s|$)/
const NUMBER = /^-?\d+(\.\d+)*$/
const LITERAL = /^(true|false|null|~)$/

export function highlightYaml(yaml: string): YamlToken[][] {
  const lines = yaml.replace(/\n$/, '').split('\n')
  return lines.map(highlightLine)
}

function highlightLine(line: string): YamlToken[] {
  const tokens: YamlToken[] = []
  const indent = line.match(/^\s*/)![0]
  if (indent) tokens.push({ kind: 'text', text: indent })
  let rest = line.slice(indent.length)

  if (rest.startsWith('#')) return [...tokens, { kind: 'comment', text: rest }]

  if (rest === '-' || rest.startsWith('- ')) {
    tokens.push({ kind: 'punct', text: '-' })
    rest = rest.slice(1)
    const gap = rest.match(/^\s*/)![0]
    if (gap) tokens.push({ kind: 'text', text: gap })
    rest = rest.slice(gap.length)
  }

  const key = rest.match(KEY)
  if (key) {
    tokens.push({ kind: 'key', text: key[1]! }, { kind: 'punct', text: ':' })
    rest = rest.slice(key[0].length)
    const gap = rest.match(/^\s*/)![0]
    if (gap) tokens.push({ kind: 'text', text: gap })
    rest = rest.slice(gap.length)
  }

  if (rest) tokens.push(...value(rest))
  return tokens
}

function value(text: string): YamlToken[] {
  if (text.startsWith('#')) return [{ kind: 'comment', text }]
  if (text.startsWith('[') && text.endsWith(']')) return flowList(text)
  return [scalar(text)]
}

function flowList(text: string): YamlToken[] {
  const tokens: YamlToken[] = [{ kind: 'punct', text: '[' }]
  const inner = text.slice(1, -1)
  // Split on commas outside quotes — a quoted item may carry one.
  const items: string[] = []
  let current = ''
  let quote: string | null = null
  for (const ch of inner) {
    if (quote) {
      if (ch === quote) quote = null
    } else if (ch === '"' || ch === "'") {
      quote = ch
    } else if (ch === ',') {
      items.push(current)
      current = ''
      continue
    }
    current += ch
  }
  if (current || items.length > 0) items.push(current)

  items.forEach((item, index) => {
    if (index > 0) tokens.push({ kind: 'punct', text: ',' })
    const lead = item.match(/^\s*/)![0]
    if (lead) tokens.push({ kind: 'text', text: lead })
    const body = item.trim()
    if (body) tokens.push(scalar(body))
  })

  tokens.push({ kind: 'punct', text: ']' })
  return tokens
}

function scalar(text: string): YamlToken {
  if (/^(['"]).*\1$/.test(text)) return { kind: 'string', text }
  if (NUMBER.test(text)) return { kind: 'number', text }
  if (LITERAL.test(text)) return { kind: 'literal', text }
  return { kind: 'string', text }
}
