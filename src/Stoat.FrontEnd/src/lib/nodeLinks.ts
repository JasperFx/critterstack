import type { NodeStatus } from '@/stores/plans-store'

/**
 * Where a node's evidence lives, when a URL is derivable from its binding. Issues and PRs
 * bind as `owner/repo#number` — GitHub redirects /issues/{n} to the PR page when the number
 * is a PR, so one URL shape covers both. Publishes bind as `nuget.org/{PackageId}` or `npmjs.org/{name}`.
 *
 * Shared by the DAG cards and the ready-board rows; anything that renders a node kind can
 * make the kind clickable with this.
 */
export function externalLink(node: Pick<NodeStatus, 'kind' | 'ref'>): string | null {
  if (node.ref === null) return null
  if ((node.kind === 'issue' || node.kind === 'pr') && node.ref.includes('#')) {
    const [repo, number] = node.ref.split('#')
    return `https://github.com/${repo}/issues/${number}`
  }
  if (node.kind === 'publish' && node.ref.startsWith('nuget.org/')) {
    return `https://www.nuget.org/packages/${node.ref.slice('nuget.org/'.length)}`
  }
  // An npm publish node (stoat#12). A scoped name keeps its slash: npmjs.com routes
  // /package/@scope/name, unlike the registry, which wants it encoded.
  if (node.kind === 'publish' && node.ref.startsWith('npmjs.org/')) {
    return `https://www.npmjs.com/package/${node.ref.slice('npmjs.org/'.length)}`
  }
  return null
}
