/** The icon on every step a person does: a person's node, the needs panel's "Ready for you", the ⚑ queue's person items. */
export const PersonIcon = '👤'

/**
 * A card's merge policy, as its own icons: 🔎 a person reviews and merges, 🤖 it merges on green with no person's review.
 * Never 👤, the person-step icon: an issue a person works under manual review would show one icon meaning two things.
 */
export function mergePolicyIcon(policy: string | null | undefined): string {
  return policy === 'merge-on-green' ? '🤖' : '🔎'
}
