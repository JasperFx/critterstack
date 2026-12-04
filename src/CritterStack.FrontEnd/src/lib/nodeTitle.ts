/**
 * The title a node shows (critterstack#34). A node whose plan gives it no `title:` carries its id as its title, and an
 * issue or pr node's card read `wv-6128-kafka-listener-recovery` long after the sweep had observed the issue's real title.
 * It shows the observed title once there is one, with the id beside it for deep links, and the id alone before that.
 */
export interface Titled {
  id: string
  title: string
  observedTitle?: string | null
}

/** The node's own title when its plan gave it one; else the observed issue's or PR's title; else its id. */
export function shownTitle(node: Titled): string {
  return titleIsObserved(node) ? node.observedTitle!.trim() : node.title
}

/** Whether the shown title is GitHub's observed one, standing in for a title the plan left out. */
export function titleIsObserved(node: Titled): boolean {
  return node.title === node.id && (node.observedTitle?.trim() ?? '') !== ''
}

/** The tooltip on a shown title: the title, and the node's id when the title is GitHub's. */
export function titleTooltip(node: Titled): string {
  return titleIsObserved(node) ? `${shownTitle(node)}\n${node.id} (title observed on GitHub)` : node.title
}
