/**
 * The keyboard layer (stoat#254): ONE table of every shortcut, the reader that turns key presses into a shortcut's id, and
 * the words a tooltip or the `?` overlay shows for each. Pure, so the overlay, the tooltips and the handlers cannot drift
 * apart: a key exists here or nowhere. Handlers live with the page that owns the action (`composables/useShortcuts.ts`).
 *
 * The idioms are borrowed on purpose: `j`/`k` from vim, Gmail and GitHub; `F2`, `⌥↵`, Shift Shift and "go to declaration"
 * from JetBrains; `g` then a letter from GitHub and Gmail; `?` from all of them. Browser keys stay the browser's: no `⌘F`,
 * `⌘O`, `⌘P`, `⌘B`, `⌘[` / `⌘]`, `⌘=` / `⌘−` or `⌘1–9`.
 */

export type ShortcutGroup = 'Move' | 'Find' | 'Act on a card' | 'The page' | 'The table' | 'Anywhere'

export interface Shortcut {
  id: ShortcutId
  /** Each a combo: `j`, `Shift+N`, `Alt+Enter`, `Mod+K` (⌘ on a Mac, Ctrl elsewhere), `g b` (a sequence), `Shift Shift`. */
  keys: string[]
  group: ShortcutGroup
  does: string
}

export const SHORTCUTS = [
  // Move
  { id: 'card.next', keys: ['j'], group: 'Move', does: 'Next card in reading order (band, then column, then row); under a lens, the next lit card' },
  { id: 'card.previous', keys: ['k'], group: 'Move', does: 'Previous card' },
  { id: 'card.left', keys: ['ArrowLeft'], group: 'Move', does: 'The card upstream, one column left in its band' },
  { id: 'card.right', keys: ['ArrowRight'], group: 'Move', does: 'The card downstream, one column right in its band' },
  { id: 'card.up', keys: ['ArrowUp'], group: 'Move', does: 'The card above (the row above, in the table)' },
  { id: 'card.down', keys: ['ArrowDown'], group: 'Move', does: 'The card below (the row below, in the table)' },
  { id: 'attention.next', keys: ['n', 'F2'], group: 'Move', does: 'Next card that needs you or is stuck, whatever the lens; wraps around' },
  { id: 'attention.previous', keys: ['Shift+N', 'Shift+F2'], group: 'Move', does: 'Previous card that needs you or is stuck' },
  { id: 'yours.next', keys: ['u'], group: 'Move', does: 'Next card waiting on a person: a question, a go-ahead, a partial, a merge (✋)' },
  { id: 'blocker', keys: ['b'], group: 'Move', does: 'Jump to what this card is ultimately waiting on; again for the next blocker' },
  { id: 'dependents', keys: ['Shift+B'], group: 'Move', does: 'List the cards that depend on this one' },
  { id: 'history.back', keys: ['['], group: 'Move', does: 'Back to the card you were on' },
  { id: 'history.forward', keys: [']'], group: 'Move', does: 'Forward again' },
  // Find
  { id: 'search', keys: ['/', 'Mod+K', 'Shift Shift'], group: 'Find', does: 'Search this plan for a card by id, title, issue or PR number (#5139, wolverine#5139)' },
  // Act on a card (the focused one, or the one open in its detail)
  { id: 'open', keys: ['Enter', 'o'], group: 'Act on a card', does: 'Open the card\'s detail' },
  { id: 'peek', keys: ['Space'], group: 'Act on a card', does: 'Peek: what it is, why, and what it waits on, without opening it. It follows the focus; Space again closes it' },
  { id: 'actions', keys: ['Alt+Enter'], group: 'Act on a card', does: 'Every action that applies to the card, with its key; one that does not apply says why' },
  { id: 'approve', keys: ['a'], group: 'Act on a card', does: 'Give the go-ahead (in the table, to every selected card)' },
  { id: 'withdraw', keys: ['Shift+A'], group: 'Act on a card', does: 'Withdraw the go-ahead (in the table, from every selected card)' },
  { id: 'expedite', keys: ['e'], group: 'Act on a card', does: 'Expedite, or take it back' },
  { id: 'merge', keys: ['m'], group: 'Act on a card', does: 'Switch between manual review and merge on green (turning it on asks first)' },
  { id: 'partial', keys: ['c'], group: 'Act on a card', does: 'Accept partial work (asks first)' },
  { id: 'restart', keys: ['r'], group: 'Act on a card', does: 'Restart the node through its runner (asks first)' },
  { id: 'answer', keys: ['.'], group: 'Act on a card', does: 'Answer the agent\'s question' },
  { id: 'pr', keys: ['p'], group: 'Act on a card', does: 'Open its pull request on GitHub' },
  { id: 'issue', keys: ['i'], group: 'Act on a card', does: 'Open its issue on GitHub' },
  { id: 'copy', keys: ['y'], group: 'Act on a card', does: 'Copy the node id' },
  { id: 'copy-link', keys: ['Shift+Y'], group: 'Act on a card', does: 'Copy a link that opens the node' },
  // The page
  { id: 'lens.all', keys: ['1'], group: 'The page', does: 'Lens: All' },
  { id: 'lens.you', keys: ['2'], group: 'The page', does: 'Lens: ✋ You' },
  { id: 'lens.stuck', keys: ['3'], group: 'The page', does: 'Lens: ⨯ Stuck' },
  { id: 'lens.moving', keys: ['4'], group: 'The page', does: 'Lens: ⟳ Moving' },
  { id: 'view.toggle', keys: ['t'], group: 'The page', does: 'Switch between the board and the table' },
  { id: 'band.fold', keys: ['z'], group: 'The page', does: 'Fold or open the focused card\'s repository band' },
  { id: 'bands.all', keys: ['Shift+Z'], group: 'The page', does: 'Fold every band, or open them all again' },
  { id: 'clear', keys: ['Escape'], group: 'The page', does: 'Close the peek, clear the selection, the trace and the focus, in that order' },
  // The table
  { id: 'select', keys: ['x'], group: 'The table', does: 'Select the focused row, or take it out of the selection' },
  { id: 'select.all', keys: ['Shift+X'], group: 'The table', does: 'Select every row in view, or clear the selection' },
  // Anywhere
  { id: 'help', keys: ['?'], group: 'Anywhere', does: 'These shortcuts' },
  { id: 'go.board', keys: ['g b'], group: 'Anywhere', does: 'Go to the ready board' },
  { id: 'go.plans', keys: ['g p'], group: 'Anywhere', does: 'Go to the plans' },
  { id: 'go.agents', keys: ['g a'], group: 'Anywhere', does: 'Go to the agents' },
  { id: 'go.repositories', keys: ['g r'], group: 'Anywhere', does: 'Go to the repositories' },
  { id: 'go.memories', keys: ['g m'], group: 'Anywhere', does: 'Go to the memories' },
  { id: 'go.event-model', keys: ['g e'], group: 'Anywhere', does: 'Go to the Event Model' },
] as const satisfies readonly { id: string; keys: readonly string[]; group: ShortcutGroup; does: string }[]

export type ShortcutId = (typeof SHORTCUTS)[number]['id']

export const SHORTCUT_GROUPS: ShortcutGroup[] = ['Move', 'Find', 'Act on a card', 'The page', 'The table', 'Anywhere']

const byId = new Map<string, Shortcut>(SHORTCUTS.map((s) => [s.id, s as unknown as Shortcut]))

export function shortcut(id: ShortcutId): Shortcut {
  return byId.get(id)!
}

/** Whether this browser is on a Mac, where Mod is ⌘ and the modifiers are drawn as symbols. */
export function onMac(): boolean {
  const nav = (globalThis as { navigator?: { platform?: string; userAgent?: string } }).navigator
  return /mac|iphone|ipad/i.test(nav?.platform ?? nav?.userAgent ?? '')
}

const named: Record<string, [mac: string, other: string]> = {
  Mod: ['⌘', 'Ctrl'],
  Ctrl: ['⌃', 'Ctrl'],
  Alt: ['⌥', 'Alt'],
  Shift: ['⇧', 'Shift'],
  Enter: ['↵', 'Enter'],
  Escape: ['Esc', 'Esc'],
  Space: ['Space', 'Space'],
  ArrowUp: ['↑', '↑'],
  ArrowDown: ['↓', '↓'],
  ArrowLeft: ['←', '←'],
  ArrowRight: ['→', '→'],
}

/** One combo as a person reads it: `⌥↵` and `⇧N` on a Mac, `Alt+Enter` and `Shift+N` elsewhere; `g then b`; `⇧⇧`. */
export function formatCombo(combo: string, mac = onMac()): string {
  if (combo === 'Shift Shift') return mac ? '⇧⇧ (Shift twice)' : 'Shift Shift'
  if (combo.includes(' ')) return combo.split(' ').map((x) => formatCombo(x, mac)).join(' then ')
  const parts = combo.split('+')
  const words = parts.map((p) => named[p]?.[mac ? 0 : 1] ?? (p.length === 1 ? p : p))
  return mac ? words.join('') : words.join('+')
}

/** Every key of a shortcut, as the overlay lists them: `j`, `n or F2`. */
export function keysOf(id: ShortcutId, mac = onMac()): string {
  return shortcut(id).keys.map((k) => formatCombo(k, mac)).join(' or ')
}

/** A tooltip with its key: `Give the go-ahead (a)`. The words are the caller's; only the key comes from the table. */
export function withKey(title: string, id: ShortcutId, mac = onMac()): string {
  return `${title} (${keysOf(id, mac)})`
}

/** What a key press looks like to the reader: the KeyboardEvent fields it reads, so a test needs no DOM. */
export interface KeyPress {
  key: string
  shiftKey?: boolean
  ctrlKey?: boolean
  metaKey?: boolean
  altKey?: boolean
  target?: unknown
}

interface Combo {
  key: string
  shift: boolean
  alt: boolean
  mod: boolean
  ctrl: boolean
}

function parse(token: string): Combo {
  const parts = token.split('+')
  const key = parts.pop()!
  return {
    key: key === 'Space' ? ' ' : key,
    shift: parts.includes('Shift'),
    alt: parts.includes('Alt'),
    mod: parts.includes('Mod'),
    ctrl: parts.includes('Ctrl'),
  }
}

/** A printable key that is not a letter or a digit (`?`, `/`, `.`, `[`): Shift is how a layout spells it, so it is ignored. */
function isSymbol(key: string): boolean {
  return key.length === 1 && !/[a-z0-9 ]/i.test(key)
}

function matches(combo: Combo, press: KeyPress, mac: boolean): boolean {
  const key = press.key.length === 1 ? press.key.toLowerCase() : press.key
  const wanted = combo.key.length === 1 ? combo.key.toLowerCase() : combo.key
  if (key !== wanted) return false
  if (!isSymbol(combo.key) && !!press.shiftKey !== combo.shift) return false
  if (!!press.altKey !== combo.alt) return false
  const modKey = mac ? !!press.metaKey : !!press.ctrlKey
  const otherKey = mac ? !!press.ctrlKey : !!press.metaKey
  if (modKey !== (combo.mod || (!mac && combo.ctrl))) return false
  if (otherKey !== (mac && combo.ctrl)) return false
  return true
}

/** Whether a key press was typed into something that takes text: then only Esc is the page's. */
export function isTyping(target: unknown): boolean {
  const element = target as { tagName?: string; isContentEditable?: boolean } | null | undefined
  const tag = element?.tagName?.toLowerCase()
  return tag === 'input' || tag === 'textarea' || tag === 'select' || !!element?.isContentEditable
}

/** Whether Enter or Space on this target already means something: a button, a link, a checkbox. */
function isControl(target: unknown): boolean {
  const element = target as { tagName?: string; getAttribute?: (name: string) => string | null } | null | undefined
  const tag = element?.tagName?.toLowerCase()
  return tag === 'button' || tag === 'a' || tag === 'summary' || element?.getAttribute?.('role') === 'button'
}

/** How long a `g` waits for its second key, and two Shifts for each other. */
export const SEQUENCE_MS = 1500
export const DOUBLE_SHIFT_MS = 400

export interface KeyReader {
  /** The shortcut a keydown completes, or null (a `g` that starts a sequence is null too). */
  down(press: KeyPress, now: number): ShortcutId | null
  /** Shift Shift completes on the second Shift's release. */
  up(press: KeyPress, now: number): ShortcutId | null
}

/**
 * The reader: key presses in, shortcut ids out. It knows nothing of handlers, so it is the same on every page; a page
 * decides what an id does. Never fires while typing (bar Esc), and leaves Enter and Space to a focused button or link.
 */
export function createKeyReader(shortcuts: readonly Shortcut[] = SHORTCUTS as unknown as Shortcut[], mac = onMac()): KeyReader {
  const singles = shortcuts.flatMap((s) => s.keys.filter((k) => !k.includes(' ')).map((k) => ({ id: s.id, combo: parse(k) })))
  const sequences = shortcuts.flatMap((s) => s.keys.filter((k) => k.includes(' ') && k !== 'Shift Shift')
    .map((k) => ({ id: s.id, first: parse(k.split(' ')[0]!), second: parse(k.split(' ')[1]!) })))
  const doubleShift = shortcuts.find((s) => s.keys.includes('Shift Shift'))?.id ?? null

  let pending: { at: number } | null = null
  let shiftClean = false
  let lastShiftUp = -Infinity

  return {
    down(press, now) {
      const bare = !press.ctrlKey && !press.metaKey && !press.altKey
      shiftClean = press.key === 'Shift' && bare
      if (press.key === 'Shift' || press.key === 'Meta' || press.key === 'Control' || press.key === 'Alt') return null
      if (isTyping(press.target)) {
        pending = null
        return press.key === 'Escape' ? singles.find((x) => x.combo.key === 'Escape')?.id ?? null : null
      }

      if (pending !== null) {
        const started = pending.at
        pending = null
        if (now - started <= SEQUENCE_MS) {
          const done = sequences.find((x) => matches(x.second, press, mac))
          if (done) return done.id
        }
      }
      if (sequences.some((x) => matches(x.first, press, mac))) {
        pending = { at: now }
        return null
      }

      const hit = singles.find((x) => matches(x.combo, press, mac))
      if (!hit) return null
      if ((hit.combo.key === 'Enter' || hit.combo.key === ' ') && !hit.combo.alt && isControl(press.target)) return null
      return hit.id
    },
    up(press, now) {
      if (press.key !== 'Shift' || !shiftClean || doubleShift === null || isTyping(press.target)) {
        shiftClean = false
        return null
      }
      shiftClean = false
      if (now - lastShiftUp <= DOUBLE_SHIFT_MS) {
        lastShiftUp = -Infinity
        return doubleShift
      }
      lastShiftUp = now
      return null
    },
  }
}
