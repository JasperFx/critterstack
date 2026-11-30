/**
 * The command a person pastes to open a session on a node (stoat#186). Stoat launches nothing: this is the same kind of line as the
 * resume button, for a node nobody has started. Run it from a checkout of the node's repository.
 */
export function startCommand(plan: string, node: { id: string; skills?: string[] | null }): string {
  const skills = node.skills?.length ? ` Load the skills it names first: ${node.skills.join(', ')}.` : ''
  const prompt = `Work critterstack node ${plan}/${node.id}. Read it with get_node, then claim it with claim_node.${skills}`
  return `claude '${prompt.split("'").join("'\\''")}'`
}
