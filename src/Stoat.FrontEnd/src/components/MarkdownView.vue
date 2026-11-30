<script lang="ts">
import { defineComponent, h, type VNode } from 'vue'
import { marked, type Token, type Tokens } from 'marked'

/**
 * Markdown, rendered as Vue nodes from marked's token tree (stoat#73). Only the lexer is used:
 * nothing a memory says ever reaches the page as HTML, so an agent-written body cannot inject
 * markup however it is phrased. Raw HTML in the source renders as the literal text it is.
 */

/** Links leave for the web or stay on the page; anything else (javascript:, data:) renders as text. */
export function safeHref(href: string): string | null {
  return /^(https?:|mailto:|\/|#)/i.test(href.trim()) ? href : null
}

function inline(tokens: Token[] | undefined): (VNode | string)[] {
  return (tokens ?? []).map((token) => {
    switch (token.type) {
      case 'strong':
        return h('strong', inline((token as Tokens.Strong).tokens))
      case 'em':
        return h('em', inline((token as Tokens.Em).tokens))
      case 'del':
        return h('del', inline((token as Tokens.Del).tokens))
      case 'codespan':
        return h('code', (token as Tokens.Codespan).text)
      case 'br':
        return h('br')
      case 'link': {
        const link = token as Tokens.Link
        const href = safeHref(link.href)
        return href
          ? h('a', { href, title: link.title ?? undefined, target: '_blank', rel: 'noopener' }, inline(link.tokens))
          : h('span', inline(link.tokens))
      }
      case 'image': {
        const image = token as Tokens.Image
        const href = safeHref(image.href)
        return href ? h('a', { href, target: '_blank', rel: 'noopener' }, image.text || href) : image.text
      }
      case 'checkbox':
        return h('input', { type: 'checkbox', checked: (token as Tokens.Checkbox).checked, disabled: true })
      case 'text': {
        const text = token as Tokens.Text
        return text.tokens ? h('span', inline(text.tokens)) : text.text
      }
      default:
        // escape, html and anything newer: the text as written.
        return 'text' in token ? String(token.text) : token.raw
    }
  })
}

function block(token: Token): VNode | null {
  switch (token.type) {
    case 'heading': {
      const heading = token as Tokens.Heading
      return h(`h${Math.min(heading.depth + 2, 6)}`, inline(heading.tokens))
    }
    case 'paragraph':
      return h('p', inline((token as Tokens.Paragraph).tokens))
    case 'text': {
      const text = token as Tokens.Text
      return h('p', text.tokens ? inline(text.tokens) : text.text)
    }
    case 'code': {
      const code = token as Tokens.Code
      return h('pre', { 'data-lang': code.lang || undefined }, [h('code', code.text)])
    }
    case 'blockquote':
      return h('blockquote', (token as Tokens.Blockquote).tokens.map(block))
    case 'hr':
      return h('hr')
    case 'list': {
      const list = token as Tokens.List
      return h(list.ordered ? 'ol' : 'ul', { start: list.ordered && list.start !== '' ? list.start : undefined },
        list.items.map((item) => h('li', { class: item.task ? 'is-task' : undefined }, item.tokens.map((child) =>
          // A tight list item's text is inline; a loose one's is a paragraph.
          child.type === 'text' || child.type === 'checkbox' ? inline([child]) : block(child)))))
    }
    case 'table': {
      const table = token as Tokens.Table
      return h('table', [
        h('thead', h('tr', table.header.map((cell) => h('th', inline(cell.tokens))))),
        h('tbody', table.rows.map((row) => h('tr', row.map((cell) => h('td', inline(cell.tokens)))))),
      ])
    }
    case 'space':
      return null
    default:
      return h('p', 'text' in token ? String(token.text) : token.raw)
  }
}

export default defineComponent({
  name: 'MarkdownView',
  props: { source: { type: String, required: true } },
  setup(props) {
    return () => h('div', { class: 'bm-markdown' }, marked.lexer(props.source).map(block))
  },
})
</script>

<style scoped>
.bm-markdown {
  font-size: 14px;
  line-height: 1.6;
  color: var(--stoat-neutral-200);
}

.bm-markdown :deep(h3),
.bm-markdown :deep(h4),
.bm-markdown :deep(h5),
.bm-markdown :deep(h6) {
  margin: 1.2em 0 0.4em;
  color: var(--stoat-coat);
}

.bm-markdown :deep(p) {
  margin: 0 0 0.8em;
}

.bm-markdown :deep(code) {
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 12.5px;
  padding: 1px 4px;
  border-radius: 4px;
  background: var(--stoat-surface-soft);
}

.bm-markdown :deep(pre) {
  overflow-x: auto;
  padding: 10px 12px;
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 6px;
  background: var(--stoat-surface-soft);
}

.bm-markdown :deep(pre code) {
  padding: 0;
  background: none;
}

.bm-markdown :deep(a) {
  color: var(--bm-link);
}

.bm-markdown :deep(blockquote) {
  margin: 0 0 0.8em;
  padding-left: 12px;
  border-left: 3px solid var(--stoat-accent-700);
  color: var(--stoat-neutral-400);
}

.bm-markdown :deep(ul),
.bm-markdown :deep(ol) {
  margin: 0 0 0.8em;
  padding-left: 1.4em;
}

.bm-markdown :deep(li.is-task) {
  list-style: none;
  margin-left: -1.2em;
}

.bm-markdown :deep(table) {
  border-collapse: collapse;
  margin-bottom: 0.8em;
}

.bm-markdown :deep(th),
.bm-markdown :deep(td) {
  padding: 4px 10px;
  border: 1px solid var(--stoat-neutral-800);
}
</style>
