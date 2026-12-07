/**
 * What every status indicator means, said once (critterstack#68): every page wraps its dots, badges, chips, pills and coloured words in
 * `IndicatorTip` with one of these. Each says what the state is and, where it isn't obvious, why the thing is in it. Pure.
 */

const STATUS: Record<string, string> = {
  open: 'open: the issue is open, and no pull request closes it yet',
  'pr-open': 'pr-open: an open PR closes this issue; it is waiting on a merge, not on an agent',
  done: 'done: observed finished (the issue closed, the PR merged, the gate proved, the package shipped)',
  failing: 'failing: it failed, and the agent holding it is still working on it',
  failed: 'failed: its evidence says it failed',
  running: 'running: its run is in flight now',
  waiting: 'waiting: nothing to act on yet; it waits on its dependencies or on an observation',
  unrealized: 'unrealized: nothing to observe yet (an issue nobody has filed and bound, or a slice with no specs)',
  unknown: 'unknown: critterstack cannot see its evidence right now (GitHub or the run console did not answer)',
  missing: 'missing: the reference points at nothing; fix the plan',
  partial: 'partial: its worker said it left part of the work undone; a person accepts it or sends it back',
  findings: 'findings: a review or a red gate found problems a person decides on',
  fixing: 'fixing: accepted findings are being fixed by their own nodes',
  stale: 'stale: its pass no longer counts (a dirty tree, or a person asked to verify it again)',
  abandoned: 'abandoned: its PR was closed without merging',
  merged: 'merged: its pull request merged',
  closed: 'closed: closed without merging',
  draft: 'draft: its pull request is a draft, not ready for review',
  'pr-merged': 'pr-merged: its PR merged; the issue closes next',
}

/** A node's status pill. */
export function statusTip(status: string, why?: string | null): string {
  const said = STATUS[status] ?? status
  return why ? `${said}. ${why}` : said
}

const STANCE: Record<string, string> = {
  you: 'Needs you: something here waits on a person',
  broken: 'Broken: stuck on the agent side, and nothing will move it until someone does',
  held: 'Held: ready, but a control keeps it back (a machine resource, an exclusive reservation)',
  moving: 'Moving: an agent is on it, or its run or CI is in flight',
  waiting: 'Waiting: healthy, on its dependencies or for an agent to claim it',
}

/** A card's or a row's stance glyph. */
export function stanceTip(stance: string, why?: string | null): string {
  const said = STANCE[stance] ?? stance
  return why ? `${said}: ${why}` : said
}

const HEALTH: Record<string, string> = {
  held: 'held: its agent session is running',
  stalled: 'stalled: its agent session is alive but idle while holding it',
  orphaned: 'orphaned: its agent session is gone; the claim holds until its lease runs out',
  unknown: 'unknown: the session behind the claim cannot be read',
  unlinked: 'unlinked: no session on this machine could be tied to the claim',
}

/** A claim's health badge or dot. */
export function claimHealthTip(health: string, reason?: string | null): string {
  const said = HEALTH[health] ?? health
  return reason ? `${said} (${reason})` : said
}

const SESSION: Record<string, string> = {
  running: 'running: the agent is working (a tool call or a turn in flight)',
  idle: 'idle: the agent is alive and waiting for its next prompt',
  'awaiting-input': 'awaiting input: the agent is stopped on a prompt only a person can answer',
  stopped: 'stopped: the agent session has ended',
  unknown: 'unknown: the session cannot be read',
  gone: 'gone: the session has ended',
}

/** A session's state badge. */
export function sessionStateTip(state: string): string {
  return SESSION[state] ?? state
}

const VERDICT: Record<string, string> = {
  passed: 'passed: the run finished green',
  failed: 'failed: the run finished red, or its publisher stopped without finishing',
  running: 'running: the run is in flight',
  orphaned: 'orphaned: its publisher stopped without finishing',
  empty: 'no tests ran: it finished, and nothing passed, failed or was retried, so it proves nothing',
  none: 'not seen yet: no run carries this tag',
}

/** A run's verdict word or dot. */
export function verdictTip(verdict: string): string {
  return VERDICT[verdict] ?? verdict
}

/** Observed or asserted, as the Activity and the Timeline mark it. */
export function provenanceTip(provenance: string): string {
  return provenance === 'observed' ? 'Observed: critterstack saw it' : 'Asserted: an agent or a person said so'
}

/** The `ready` badge. */
export function readyTip(detail?: string | null): string {
  return `ready: every dependency is done, and nothing holds it${detail ? `. ${detail}` : ''}`
}

const NEED: Record<string, string> = {
  question: 'A question waits for your answer',
  'fix-base': 'Its merge turned the default branch red',
  merge: 'A pull request ready for your review and merge',
  'merge-refused': 'critterstack stopped a merge an agent asked for: look at the PR, merge it yourself or have the agent ask again',
  partial: 'Partial work to accept or send back',
  findings: 'Findings to accept or reject',
  person: 'A step a person does',
  publish: 'A real publish only a person does',
  bump: 'A pin to bump to a shipped package',
  align: 'A version to align',
  bind: 'An issue to file and bind',
}

/** A need chip. */
export function needTip(need: string): string {
  return NEED[need] ?? need
}
