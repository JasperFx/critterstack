/**
 * A specification's body (jasperfx#1300) as given / when / then lines, for the Event Model's slice drill-down.
 *
 * The descriptor has carried each bound specification's example since JasperFx 3.18 (bobcat#861: a board import's
 * examples and a generated spec's stated calls ride the model as `body`), so the drill-down can show what a spec says
 * before it has ever run. The lines mirror `stepsOf` in `@jasperfx/event-model-vue` 0.19 and later (one refusal aside, below), so the
 * drawer here and Bobcat.Ui's drawer agree. critterstack's canvas is pinned below that release (its `SpecificationDescriptor`
 * has no `body`), so the lowering is kept here until the renderer moves; then this file gives way to the package's.
 *
 * Display only: a value is the producer's own text, a kind with no words here is shown by its name, and nothing decides
 * what a step means.
 */

export type ExampleValues = Record<string, string | number | boolean | null>

export interface GivenEventDescriptor {
  event: string
  values?: ExampleValues | null
  stream?: string | null
  tags?: ExampleValues | null
}

export interface ContextReadModelDescriptor {
  readModel: string
  values?: ExampleValues | null
  rows?: ExampleValues[] | null
}

export interface SpecificationActDescriptor {
  kind: string
  subject?: string | null
  values?: ExampleValues | null
  method?: string | null
  route?: string | null
  by?: string | null
}

export interface SpecificationOutcomeDescriptor {
  kind: string
  subject?: string | null
  values?: ExampleValues | null
  stream?: string | null
  ignoredMembers?: string[] | null
  shape?: string | null
  match?: string | null
  rows?: ExampleValues[] | null
  reason?: string | null
  refusalKind?: string | null
  mentioned?: string[] | null
  scheduled?: boolean | null
  query?: string | null
  conflicting?: string[] | null
  notConflicting?: string[] | null
}

export interface SpecificationBody {
  status?: string | null
  rule?: string | null
  note?: string | null
  givenEvents?: GivenEventDescriptor[] | null
  context?: ContextReadModelDescriptor[] | null
  clock?: string | null
  tenant?: string | null
  actor?: string | null
  act?: SpecificationActDescriptor | null
  outcomes?: SpecificationOutcomeDescriptor[] | null
}

export interface SpecificationStep {
  keyword: 'given' | 'when' | 'then'
  /** The descriptor kind behind the line (`GivenEvent`, `Context`, `Clock`, an act kind, an outcome kind). */
  kind: string
  text: string
}

/** The body a bound specification carries, when it carries one; the renderer this repository pins has no type for it. */
export function bodyOf(specification: unknown): SpecificationBody | null {
  const body = (specification as { body?: SpecificationBody | null } | null | undefined)?.body
  return body && typeof body === 'object' ? body : null
}

/** The rule a specification claims: on the binding when it says one (jasperfx#1307), else in its body. */
export function ruleOf(specification: unknown): string | null {
  const rule = (specification as { rule?: string | null } | null | undefined)?.rule
  return rule || bodyOf(specification)?.rule || null
}

function valuesText(values: ExampleValues | null | undefined): string {
  const entries = Object.entries(values ?? {})
  return entries.length === 0 ? '' : ` { ${entries.map(([name, value]) => `${name}: ${value}`).join(', ')} }`
}

function rowsText(rows: ExampleValues[] | null | undefined): string {
  const count = (rows ?? []).length
  return count === 1 ? '1 row' : `${count} rows`
}

/** The text after `when`, by act kind. */
export function actText(act: SpecificationActDescriptor): string {
  const subject = act.subject ?? ''
  switch (act.kind) {
    case 'MessageReceived':
      return `${subject}${valuesText(act.values)} received`
    case 'MessagePublished':
      return `${subject}${valuesText(act.values)} published`
    case 'HttpRequest':
      return `${act.method ?? ''} ${act.route ?? ''}${act.subject ? ` ${act.subject}` : ''}${valuesText(act.values)}`.trim()
    case 'ReadModelQueried':
      return `${subject} queried${valuesText(act.values)}`
    case 'TimeAdvances':
      return `time advances by ${act.by ?? ''}`.trim()
    case 'ForeignEventReceived':
      return `${subject}${valuesText(act.values)} arrives from outside`
    case 'ScheduledMessagesExecute':
      return 'scheduled messages execute'
    default:
      return `${act.kind}${subject ? ` ${subject}` : ''}${valuesText(act.values)}`
  }
}

/** The text after `then`, by outcome kind. */
export function outcomeText(outcome: SpecificationOutcomeDescriptor): string {
  const subject = outcome.subject ?? ''
  switch (outcome.kind) {
    case 'EventEmitted': {
      const ignoring = (outcome.ignoredMembers ?? []).length > 0 ? ` ignoring ${outcome.ignoredMembers!.join(', ')}` : ''
      return `${subject}${valuesText(outcome.values)}${outcome.stream ? ` on ${outcome.stream}` : ''}${ignoring}`
    }
    case 'ReadModel':
      switch (outcome.shape) {
        case 'None':
          return `no ${subject}`
        case 'Rows':
          return `${subject} ${outcome.match === 'Subset' ? 'containing' : 'exactly'} ${rowsText(outcome.rows)}`
        case 'Single':
          return `${subject} exists`
        default:
          return `${subject}${valuesText(outcome.values)}`
      }
    case 'Refusal': {
      const mentioning = (outcome.mentioned ?? []).length > 0 ? ` mentioning ${outcome.mentioned!.join(', ')}` : ''
      const kind = outcome.refusalKind && outcome.refusalKind !== 'Refused' ? ` (${outcome.refusalKind})` : ''
      // The one place the words differ from the renderer's: a refusal that names no reason reads "refused (ProblemDetails)"
      // rather than "refused:  (ProblemDetails)", which is how a generated HTTP refusal arrives.
      return outcome.reason ? `refused: ${outcome.reason}${kind}${mentioning}` : `refused${kind}${mentioning}`
    }
    case 'MessageCaused':
      return `${subject}${valuesText(outcome.values)} ${outcome.scheduled ? 'scheduled' : 'sent'}`
    case 'BoundaryExpectation': {
      const parts = [`boundary ${outcome.query ?? ''}`.trim()]
      if ((outcome.conflicting ?? []).length > 0) parts.push(`conflicts with ${outcome.conflicting!.join(', ')}`)
      if ((outcome.notConflicting ?? []).length > 0) parts.push(`not with ${outcome.notConflicting!.join(', ')}`)
      return parts.join('; ')
    }
    case 'NothingEmitted':
      return 'nothing emitted'
    default:
      return `${outcome.kind}${subject ? ` ${subject}` : ''}${valuesText(outcome.values)}`
  }
}

/**
 * The example as given / when / then lines: the context first (tenant, clock, actor), then the prior events and the
 * read models in the body's order, the one act, and every outcome.
 */
export function stepsOf(body: SpecificationBody | null | undefined): SpecificationStep[] {
  if (!body) return []
  const steps: SpecificationStep[] = []
  if (body.tenant) steps.push({ keyword: 'given', kind: 'Tenant', text: `tenant ${body.tenant}` })
  if (body.clock) steps.push({ keyword: 'given', kind: 'Clock', text: `the clock at ${body.clock}` })
  if (body.actor) steps.push({ keyword: 'given', kind: 'Actor', text: `actor ${body.actor}` })
  for (const given of body.givenEvents ?? []) {
    const tagged = Object.keys(given.tags ?? {}).length > 0 ? ` tagged${valuesText(given.tags)}` : ''
    steps.push({
      keyword: 'given',
      kind: 'GivenEvent',
      text: `${given.event}${valuesText(given.values)}${given.stream ? ` on ${given.stream}` : ''}${tagged}`,
    })
  }
  for (const context of body.context ?? []) {
    steps.push({
      keyword: 'given',
      kind: 'Context',
      text: context.rows ? `${context.readModel} with ${rowsText(context.rows)}` : `${context.readModel}${valuesText(context.values)}`,
    })
  }
  if (body.act) steps.push({ keyword: 'when', kind: body.act.kind, text: actText(body.act) })
  for (const outcome of body.outcomes ?? []) steps.push({ keyword: 'then', kind: outcome.kind, text: outcomeText(outcome) })
  return steps
}

/**
 * The steps with the keyword written once per run of the same keyword, as a spec reads aloud: the second and later
 * givens read `and`. The kind stays the step's own.
 */
export function readAloud(steps: SpecificationStep[]): (SpecificationStep & { said: string })[] {
  return steps.map((step, i) => ({
    ...step,
    said: i > 0 && steps[i - 1]!.keyword === step.keyword ? 'and' : step.keyword,
  }))
}

/**
 * The canvas card kind a step's subject is drawn as, so the drawer's swatch is the colour of the sticky the reader just
 * clicked past: prior and emitted events are events, an act that sends something is a command, a read is a read model.
 * Null for a step with no sticky of its own (a refusal, the clock, nothing emitted).
 */
export function cardKindOf(step: SpecificationStep): 'Event' | 'Command' | 'Message' | 'ReadModel' | null {
  switch (step.kind) {
    case 'GivenEvent':
    case 'EventEmitted':
    case 'ForeignEventReceived':
      return 'Event'
    case 'MessageReceived':
    case 'MessagePublished':
    case 'HttpRequest':
      return 'Command'
    case 'MessageCaused':
      return 'Message'
    case 'Context':
    case 'ReadModel':
    case 'ReadModelQueried':
      return 'ReadModel'
    default:
      return null
  }
}
