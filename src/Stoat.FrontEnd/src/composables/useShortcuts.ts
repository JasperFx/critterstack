import { onMounted, onUnmounted, ref } from 'vue'
import { createKeyReader, type KeyPress, type KeyReader, type ShortcutId } from '@/lib/keyboard'

/**
 * The one keyboard listener (stoat#254). A page registers handlers for the shortcuts it owns, by id from `lib/keyboard.ts`;
 * the listener reads each key press once and hands the id to the newest active scope that handles it. So the plan page,
 * the app shell's `?` and `g` keys, and whatever page comes next never each add their own `keydown` listener.
 *
 * A handler returns `false` to say "not mine after all", and the press goes on down the scopes and to the browser.
 * Nothing fires while a dialog other than the node detail is open (a confirm, the search, the overlay, the ⚑ queue): each
 * of those takes its own keys.
 */
export type ShortcutHandlers = Partial<Record<ShortcutId, (press: KeyPress) => unknown>>

interface Scope {
  handlers: ShortcutHandlers
  active: () => boolean
}

const scopes: Scope[] = []
let reader: KeyReader | null = null
let installed = false

/** The `?` overlay's state, so any page can open it and the app shell renders it. */
export const shortcutHelpOpen = ref(false)

/** Whether a modal other than the node detail (`bm-node-zoom`) stands over the page. */
export function modalOpen(root: { querySelectorAll?: (selector: string) => ArrayLike<Element> } | undefined = globalThis.document): boolean {
  if (!root?.querySelectorAll) return false
  const overlays = Array.from(root.querySelectorAll('.el-overlay')) as HTMLElement[]
  return overlays.some((overlay) => overlay.style?.display !== 'none' && !overlay.querySelector('.bm-node-zoom'))
}

/** Hands one shortcut to the scopes, newest first. True when one took it. */
export function dispatch(id: ShortcutId, press: KeyPress): boolean {
  for (let i = scopes.length - 1; i >= 0; i--) {
    const scope = scopes[i]!
    const handler = scope.handlers[id]
    if (!handler || !scope.active()) continue
    if (handler(press) !== false) return true
  }
  return false
}

/**
 * Whether a dialog stood open when the key was pressed: read in the capture phase, before Element Plus's own Esc handler on the
 * document closes it, or the Esc that closed a dialog would close the page's next layer too.
 */
let modalAtPress = false

function onCapture(): void {
  modalAtPress = modalOpen()
}

function onDown(event: KeyboardEvent): void {
  const id = reader!.down(event, Date.now())
  if (id === null) return
  if ((modalAtPress || modalOpen()) && id !== 'help') return
  if (dispatch(id, event)) event.preventDefault()
}

function onUp(event: KeyboardEvent): void {
  const id = reader!.up(event, Date.now())
  if (id === null || modalOpen()) return
  dispatch(id, event)
}

function install(): void {
  if (installed || typeof window === 'undefined') return
  reader = createKeyReader()
  window.addEventListener('keydown', onCapture, true)
  window.addEventListener('keydown', onDown)
  window.addEventListener('keyup', onUp)
  installed = true
}

/** Register a page's handlers while it is mounted. `active` is asked on each press (a page with a dialog of its own open says no). */
export function useShortcuts(handlers: ShortcutHandlers, active: () => boolean = () => true): void {
  const scope: Scope = { handlers, active }
  onMounted(() => {
    install()
    scopes.push(scope)
  })
  onUnmounted(() => {
    const at = scopes.indexOf(scope)
    if (at >= 0) scopes.splice(at, 1)
  })
}
