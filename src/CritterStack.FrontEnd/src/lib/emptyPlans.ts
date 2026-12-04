import { docsLink } from '@/lib/docs'

/**
 * What the ready board and the plans list say when there are no plans: one sentence for both, so a new user is told the
 * same thing wherever they land first (found walking the docs as a new user, 2026-10-27, when the two disagreed).
 */
export const noPlansYet =
  'No plans yet. Ask your agent to start one (create_plan), or import a plan document (PUT /api/plans/{slug}): see "Start a plan" in the guide.'

export const startAPlanGuide = docsLink('guide/first-agent#_3-start-a-plan')
