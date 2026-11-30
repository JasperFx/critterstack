import type { NodeStatus } from '@/stores/plans-store'
import type { ShortcutId } from '@/lib/keyboard'
import { externalLink } from '@/lib/nodeLinks'

/**
 * What a person can do to one card from the keyboard (stoat#252): the `⌥↵` menu and each action's key read this one list, so a
 * key never does what the card's own button would not. Every predicate is the card's own (the button's `v-if`); an action that
 * does not apply carries the reason, which the key says in a toast and the menu shows greyed out. Pure.
 */
export interface NodeActionContext {
  node: NodeStatus
  /** Another plan's card drawn here: its controls are its own plan's. */
  borrowed: boolean
  /** A live runner holds it or gave up on it (the page's `restartable`). */
  restartable: boolean
  /** The card shows its merge-policy pill (the page's `hasMergePolicy`). */
  hasMergePolicy: boolean
  /** Its merge turned the base red, nothing fixes it yet, and no runner is up there to propose the fix (stoat#260, `offersBaseFix`). */
  offersBaseFix?: boolean
}

export type NodeActionId = ShortcutId | 'done' | 'edit' | 'note' | 'send-back' | 'accept-stale' | 'take-back-stale' | 'base-fix'

export interface NodeAction {
  id: NodeActionId
  label: string
  enabled: boolean
  /** Why it does not apply, when it does not. */
  why: string | null
  /** The key the action has, when it has one: the menu lists it and the key runs it. */
  key: ShortcutId | null
}

function on(id: NodeActionId, label: string, key: ShortcutId | null = null): NodeAction {
  return { id, label, enabled: true, why: null, key }
}

function off(id: NodeActionId, label: string, why: string, key: ShortcutId | null = null): NodeAction {
  return { id, label, enabled: false, why, key }
}

/** The PR a card's `p` opens: its open PR first, else its newest, else one its issue names. */
export function prLink(node: Pick<NodeStatus, 'kind' | 'ref' | 'prs' | 'openPrs'>): string | null {
  if (node.kind === 'pr') return externalLink(node)
  const prs = node.prs ?? []
  const open = prs.find((p) => p.state === 'open' || p.state === 'draft') ?? prs[prs.length - 1]
  if (open) return open.url
  if (node.ref?.includes('#') && node.openPrs?.length) return `https://github.com/${node.ref.split('#')[0]}/pull/${node.openPrs[0]}`
  return null
}

/** The issue a card's `i` opens. */
export function issueLink(node: Pick<NodeStatus, 'kind' | 'ref'>): string | null {
  return node.kind === 'issue' ? externalLink(node) : null
}

function goAheadWhy(node: NodeStatus, borrowed: boolean): string | null {
  if (borrowed) return `it is ${node.plan}'s card: give its go-ahead on that plan`
  if (node.kind !== 'issue') return 'only an issue node takes a go-ahead'
  if (node.forPerson) return 'a person does this node, so no agent needs a go-ahead'
  if (node.status === 'done') return 'it is done'
  return null
}

export function nodeActions(context: NodeActionContext): NodeAction[] {
  const { node, borrowed } = context
  const actions: NodeAction[] = [on('open', 'Open the detail', 'open'), on('peek', 'Peek', 'peek')]

  const goAhead = goAheadWhy(node, borrowed)
  if (goAhead) actions.push(off('approve', 'Give the go-ahead', goAhead, 'approve'))
  else if (node.approvedForAgents) actions.push(off('approve', 'Give the go-ahead', `${node.approvedForAgents.by} already gave it`, 'approve'))
  else actions.push(on('approve', 'Give the go-ahead', 'approve'))

  if (goAhead) actions.push(off('withdraw', 'Withdraw the go-ahead', goAhead, 'withdraw'))
  else if (!node.approvedForAgents) actions.push(off('withdraw', 'Withdraw the go-ahead', 'it has no go-ahead to withdraw', 'withdraw'))
  else actions.push(on('withdraw', 'Withdraw the go-ahead', 'withdraw'))

  if (borrowed) actions.push(off('expedite', 'Expedite', `it is ${node.plan}'s card`, 'expedite'))
  else if (node.expedited) actions.push(on('expedite', 'Take the expedite back', 'expedite'))
  else if (node.expeditable) actions.push(on('expedite', 'Expedite', 'expedite'))
  else actions.push(off('expedite', 'Expedite', 'only a node a runner launches, not yet done, can be expedited', 'expedite'))

  if (context.hasMergePolicy) {
    actions.push(on('merge', node.merge === 'merge-on-green' ? 'Back to manual review' : 'Merge on green', 'merge'))
  } else {
    actions.push(off('merge', 'Merge policy', borrowed ? `it is ${node.plan}'s card` : 'it opens no PR that is still open to merge', 'merge'))
  }

  if (borrowed) actions.push(off('partial', 'Accept partial work', `it is ${node.plan}'s card`, 'partial'))
  else if (node.status === 'partial') actions.push(on('partial', `Accept ${node.partial?.label ?? 'partial work'}`, 'partial'))
  else if (node.partialAccepted) actions.push(off('partial', 'Accept partial work', `${node.partialAccepted.by} already accepted it`, 'partial'))
  else actions.push(off('partial', 'Accept partial work', 'no worker reported leaving anything out', 'partial'))
  if (!borrowed && node.partialAccepted) actions.push(on('send-back', 'Send the partial work back'))

  // A gate's pass on a dirty tree, or behind its release branch (stoat#256): the card's own button, no key.
  if (node.kind === 'test-run-gate' && (node.stalePass || node.stalePassAccepted)) {
    if (borrowed) actions.push(off('accept-stale', 'Accept the stale pass as it stands', `it is ${node.plan}'s card`))
    else if (node.stalePassAccepted) actions.push(on('take-back-stale', 'Take back accepting the stale pass'))
    else actions.push(on('accept-stale', 'Accept the stale pass as it stands'))
  }

  actions.push(context.restartable
    ? on('restart', 'Restart through its runner', 'restart')
    : off('restart', 'Restart', 'no connected runner is running it or gave up on it', 'restart'))

  actions.push(node.question
    ? on('answer', `Answer ${node.question.agent}'s question`, 'answer')
    : off('answer', 'Answer the question', 'no agent is asking anything', 'answer'))

  // The fix-base need's button (stoat#260), with no key: it adds a node, which a person does on purpose.
  if (!borrowed && context.offersBaseFix) actions.push(on('base-fix', 'Add the node that fixes the red base'))

  if (node.forPerson && !borrowed && (node.markedDone || node.ready)) {
    actions.push(on('done', node.markedDone ? 'Take back "done"' : 'Mark done'))
  }

  actions.push(prLink(node) ? on('pr', 'Open the pull request', 'pr') : off('pr', 'Open the pull request', 'it has no pull request', 'pr'))
  actions.push(issueLink(node) ? on('issue', 'Open the issue', 'issue') : off('issue', 'Open the issue', node.kind === 'issue' ? 'it is not bound to an issue yet' : `a ${node.kind} node has no issue`, 'issue'))
  actions.push(on('copy', 'Copy the node id', 'copy'), on('copy-link', 'Copy a link to it', 'copy-link'))
  if (!borrowed) actions.push(on('edit', 'Edit, rewire or remove it'), on('note', 'Add a note'))
  return actions
}

/** The action a key names on this card, enabled or not. */
export function actionFor(actions: NodeAction[], key: ShortcutId): NodeAction | undefined {
  return actions.find((a) => a.key === key)
}
