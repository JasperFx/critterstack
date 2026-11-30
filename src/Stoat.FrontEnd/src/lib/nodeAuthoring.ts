/**
 * Node authoring on the plan page (stoat#109): add, change, remove and rewire a plan's nodes with the
 * REST twins of the MCP authoring tools. Pure, so the decisions are tested here and the dialog is a
 * thin form over them. The server validates with the parser's own rules and refuses with its messages,
 * so nothing here re-validates: a refusal comes back and is shown as it is.
 *
 * Two rules shape what an edit sends:
 * - A change to a node's own fields is a full replace (`PUT`), which CLEARS its go-ahead and its
 *   asserted-results grant (they covered what the person saw). So an edit that only rewires or only
 *   binds a number sends link / unlink / bind instead, which keep them.
 * - merge-on-green is never set here. The card's pill is the one person-only way to turn it on; a node
 *   that already has it carries it through a replace unchanged, so editing its title cannot drop it.
 */

export const NODE_KINDS = ['issue', 'pr', 'publish', 'consume', 'test-run-gate', 'slice', 'review', 'person'] as const
export type NodeKind = (typeof NODE_KINDS)[number]
export const SLICE_PATTERNS = ['command', 'view', 'automation', 'translation', 'query'] as const
export const BUMPS = ['fix', 'minor', 'major'] as const

/** What the editor opens: a new node (optionally downstream of some), or an existing one by id. */
export type NodeEditorRequest = { mode: 'add'; dependsOn?: string[] } | { mode: 'edit'; id: string }

/** One node as `GET /api/plans/{slug}` returns it: the plan's own word, not its derived status. */
export interface PlanNodeDetail {
  id: string
  kind: string
  title: string | null
  repo: string | null
  issue: number | null
  pr: number | null
  merge: string | null
  package: string | null
  feed: string | null
  bump: string | null
  version: string | null
  manifest: string | null
  /** A consume node's own branch to read its pin from (stoat#156); null defers to the repo's, then the default. */
  branch?: string | null
  slice: string | null
  pattern: string | null
  domain: string | null
  specs: string[] | null
  /** A gate's declared steps (stoat#99); cwd, env and timeout (stoat#154) as the server stores them, the timeout as hh:mm:ss. */
  steps: { id: string; title: string | null; run: string | null; cwd?: string | null; env?: Record<string, string> | null; timeout?: string | null }[] | null
  /** The author's instructions for the node, markdown (stoat#123). */
  brief?: string | null
  /** When a done gate is checked again (stoat#124): 'on-branch-change', or null. */
  reverify?: string | null
  /** The plan's shared resources it holds while it runs (stoat#101). */
  uses?: string[] | null
  /** Where its agent runs, as the plan declares it (stoat#140): 'cloud', or null. */
  agent?: string | null
  /** The model its worker asks for (stoat#178), over the run's and the plan's; null for theirs. */
  model?: string | null
  /** The skills its work uses (stoat#185), over the plan's; null for theirs. */
  skills?: string[] | null
  /** 'person' keeps the node for a person (stoat#199). */
  assignee?: string | null
  /** The real publish a local publish rehearses (stoat#220). */
  rehearses?: string | null
  /** 'machine' when the node runs alone on the machine (stoat#221). */
  exclusive?: string | null
  /** The node that moves a consume node's pin (stoat#226). */
  bumpedBy?: string | null
  dependsOn: string[]
}

export interface StepDraft {
  id: string
  title: string
  run: string
  /**
   * The step's cwd, env and timeout (stoat#154) as the editor shows them: the working directory relative to the checkout,
   * one `KEY=VALUE` per line, and a duration as an author writes one (`20m`, `1h30m`, `00:20:00`).
   */
  cwd?: string
  env?: string
  timeout?: string
}

/** A step's env as editable text: one `KEY=VALUE` per line, in the order the server sent it. */
export function envText(env: Record<string, string> | null | undefined): string {
  return Object.entries(env ?? {}).map(([key, value]) => `${key}=${value}`).join('\n')
}

/**
 * A step's env from the editor's text. A line with no `=` is sent with no value, so the server's own refusal names it
 * ("has no value") rather than the line vanishing; blank lines are nothing.
 */
export function envFromText(text: string | undefined): Record<string, string | null> {
  const env: Record<string, string | null> = {}
  for (const raw of (text ?? '').split('\n')) {
    const line = raw.trim()
    if (!line) continue
    const at = line.indexOf('=')
    if (at < 0) env[line] = null
    else env[line.slice(0, at).trim()] = line.slice(at + 1)
  }
  return env
}

/** The wire's `hh:mm:ss` (or `d.hh:mm:ss`) as an author writes it: `20m`, `1h30m`, `1d2h`; anything else as it came. */
export function durationText(wire: string | null | undefined): string {
  const match = wire?.match(/^(?:(\d+)\.)?(\d+):(\d+):(\d+)$/)
  if (!match) return wire ?? ''
  const units: [string | undefined, string][] = [[match[1], 'd'], [match[2], 'h'], [match[3], 'm'], [match[4], 's']]
  const spelled = units.filter(([value]) => Number(value ?? 0) > 0).map(([value, unit]) => `${Number(value)}${unit}`).join('')
  return spelled || '0s'
}

export interface NodeDraft {
  id: string
  kind: NodeKind
  title: string
  repo: string
  /** The issue number for an issue node, the PR number for a pr node. */
  number: number | null
  package: string
  feed: string
  bump: string
  version: string
  manifest: string
  /** A consume node's branch to read its pin from (stoat#156); blank defers to the repo's declared branch, then the default. */
  branch: string
  pattern: string
  slice: string
  /** Bound spec identities, one `{Feature}/{Scenario}` per line. */
  specs: string
  domain: string
  steps: StepDraft[]
  /** The author's instructions, markdown, any kind (stoat#123): what the runner puts in the agent's prompt. */
  brief: string
  /** A gate that verifies the whole branch re-arms when the integration branch moves (stoat#124). */
  reverify: boolean
  /** The plan's shared resources it holds while it runs (stoat#101): the runner never overfills one. */
  uses: string[]
  /** The plan itself keeps this node for a cloud agent, `agent: cloud` (stoat#140). A person's ☁ mark is separate. */
  cloud: boolean
  /** The skills its work uses (stoat#185). Carried through a replace, not edited here yet. */
  skills: string[]
  /** 'person' keeps the node for a person (stoat#199). Carried through a replace too. */
  assignee: string
  /** The model this node's worker asks for (stoat#178); blank for the run's, the plan's or the launcher's default. */
  model: string
  /** A local publish's real publish (stoat#220). Carried through a replace, not edited here yet. */
  rehearses: string
  /** 'machine' when the node runs alone on the machine (stoat#221). Carried through a replace, not edited here yet. */
  exclusive: string
  /** The node that moves a consume node's pin (stoat#226). Carried through a replace, not edited here yet. */
  bumpedBy: string
  dependsOn: string[]
  /** This plan's nodes that depend on this one: rewired with link / unlink on THEM. */
  neededBy: string[]
  /** Carried through a replace, never edited here (only the pill turns merge-on-green on). */
  merge: string | null
}

/** What the plan page knows about another node, for the preview. */
export interface NodeState {
  status: string
  claimedBy?: string | null
  /** Done, with its closing PR still open (stoat#261): not done for what depends on it. */
  landing?: { pr: number } | null
}

export type PlanEdit =
  | { kind: 'add'; spec: NodeSpecWire }
  | { kind: 'replace'; spec: NodeSpecWire }
  | { kind: 'bind'; node: string; repo: string | null; issue: number | null; pr: number | null }
  | { kind: 'link'; node: string; dependsOn: string }
  | { kind: 'unlink'; node: string; dependsOn: string }
  | { kind: 'remove'; node: string }

/** The `NodeSpec` wire body: only the fields that apply to the kind. */
export type NodeSpecWire = Record<string, unknown> & { id: string; kind: string }

export function emptyDraft(kind: NodeKind = 'test-run-gate', dependsOn: string[] = []): NodeDraft {
  return {
    id: '', kind, title: '', repo: '', number: null, package: '', feed: '', bump: '', version: '', manifest: '', branch: '',
    pattern: '', slice: '', specs: '', domain: '', steps: [], brief: '', reverify: false, uses: [], cloud: false, skills: [], assignee: '', model: '', rehearses: '', exclusive: '', bumpedBy: '', dependsOn: [...dependsOn], neededBy: [], merge: null,
  }
}

export function draftFromDetail(node: PlanNodeDetail, neededBy: string[]): NodeDraft {
  const kind = (NODE_KINDS as readonly string[]).includes(node.kind) ? (node.kind as NodeKind) : 'test-run-gate'
  return {
    id: node.id,
    kind,
    title: node.title && node.title !== node.id ? node.title : '',
    repo: node.repo ?? '',
    number: kind === 'pr' ? node.pr : kind === 'issue' ? node.issue : null,
    package: node.package ?? '',
    feed: node.feed ?? '',
    bump: node.bump ?? '',
    version: node.version ?? '',
    manifest: node.manifest ?? '',
    branch: node.branch ?? '',
    pattern: node.pattern ?? '',
    slice: node.slice && node.slice !== node.id ? node.slice : '',
    specs: (node.specs ?? []).join('\n'),
    domain: node.domain ?? '',
    steps: (node.steps ?? []).map((s) => ({
      id: s.id, title: s.title ?? '', run: s.run ?? '', cwd: s.cwd ?? '', env: envText(s.env), timeout: durationText(s.timeout),
    })),
    brief: node.brief ?? '',
    reverify: node.reverify === 'on-branch-change',
    uses: [...(node.uses ?? [])].sort(),
    cloud: node.agent === 'cloud',
    model: node.model ?? '',
    skills: [...(node.skills ?? [])],
    assignee: node.assignee ?? '',
    rehearses: node.rehearses ?? '',
    exclusive: node.exclusive ?? '',
    bumpedBy: node.bumpedBy ?? '',
    dependsOn: [...node.dependsOn],
    neededBy: [...neededBy].sort(),
    merge: node.merge,
  }
}

/** The kinds the plan runner launches, and so the ones a cloud agent can be kept for (stoat#140). */
export const CLOUD_KINDS: readonly string[] = ['issue', 'slice', 'test-run-gate', 'review']

const text = (value: string) => (value.trim().length > 0 ? value.trim() : undefined)

/**
 * A brief as the server stores it (`PlanParser.NormalizeBrief`): `\n` line endings, no trailing whitespace on a
 * line or at the end, blank as none. The same rule on both sides, or opening a node and saving it unchanged
 * would send a replace, and a replace clears the go-ahead.
 */
export function normalizeBrief(value: string): string | undefined {
  const brief = value.replace(/\r\n?/g, '\n').split('\n').map((line) => line.trimEnd()).join('\n').trimEnd()
  return brief.trim().length > 0 ? brief : undefined
}

/** The draft as the server's `NodeSpec`: the fields its kind takes, blanks left out. */
export function specFromDraft(draft: NodeDraft): NodeSpecWire {
  const spec: NodeSpecWire = { id: draft.id.trim(), kind: draft.kind }
  const set = (key: string, value: unknown) => {
    if (value !== undefined && value !== null) spec[key] = value
  }

  set('title', text(draft.title))
  set('brief', normalizeBrief(draft.brief))
  switch (draft.kind) {
    case 'issue':
    case 'pr':
      set('repo', text(draft.repo))
      set(draft.kind === 'issue' ? 'issue' : 'pr', draft.number ?? undefined)
      set('merge', draft.merge ?? undefined)
      break
    case 'publish':
      set('package', text(draft.package))
      set('feed', text(draft.feed))
      set('bump', text(draft.bump))
      set('version', text(draft.version))
      // Carried through a replace (stoat#217, #220): the checkout that packs it, and the real publish it rehearses.
      set('repo', text(draft.repo))
      set('rehearses', text(draft.rehearses))
      break
    case 'consume':
      set('repo', text(draft.repo))
      set('package', text(draft.package))
      set('manifest', text(draft.manifest))
      // Carried through a replace like the manifest (stoat#156): a replace clears whatever it leaves out.
      set('branch', text(draft.branch))
      // And the node that moves the pin (stoat#226): dropped, the runner would open a pin-bump PR beside the release PR.
      set('bumpedBy', text(draft.bumpedBy))
      break
    case 'test-run-gate': {
      // A gate may name the repository its steps run in (stoat#154).
      set('repo', text(draft.repo))
      const steps = draft.steps
        .filter((s) => s.id.trim().length > 0)
        .map((s) => {
          const step: Record<string, unknown> = { id: s.id.trim() }
          if (text(s.title)) step.title = s.title.trim()
          if (text(s.run)) step.run = s.run.trim()
          // Always sent as they stand (stoat#154): a replace that dropped them would silently change the gate.
          if (text(s.cwd ?? '')) step.cwd = s.cwd!.trim()
          const env = envFromText(s.env)
          if (Object.keys(env).length > 0) step.env = env
          if (text(s.timeout ?? '')) step.timeout = s.timeout!.trim()
          return step
        })
      if (steps.length > 0) spec.steps = steps
      if (draft.reverify) spec.reverify = 'on-branch-change'
      break
    }
    case 'slice': {
      set('pattern', text(draft.pattern))
      set('slice', text(draft.slice))
      set('domain', text(draft.domain))
      const specs = draft.specs.split('\n').map((x) => x.trim()).filter((x) => x.length > 0)
      if (specs.length > 0) spec.specs = specs
      break
    }
  }
  if (draft.uses.length > 0) spec.uses = [...draft.uses].sort()
  if (draft.cloud && CLOUD_KINDS.includes(draft.kind)) spec.agent = 'cloud'
  // Carried through a replace (stoat#178): a node that asked for a bigger model keeps it when edited from the page.
  if (CLOUD_KINDS.includes(draft.kind)) set('model', text(draft.model))
  // Carried too (stoat#185): a change replaces the node wholesale, so leaving these out would quietly drop them.
  if (CLOUD_KINDS.includes(draft.kind) && draft.skills.length > 0) spec.skills = [...draft.skills]
  if (CLOUD_KINDS.includes(draft.kind)) set('assignee', text(draft.assignee))
  // Carried too (stoat#221): an exclusive node edited from the page must not quietly start sharing the machine.
  if (CLOUD_KINDS.includes(draft.kind)) set('exclusive', text(draft.exclusive))
  if (draft.dependsOn.length > 0) spec.dependsOn = [...draft.dependsOn]
  return spec
}

function withoutDependencies(spec: NodeSpecWire): string {
  const { dependsOn: _, ...rest } = spec
  return canonical(rest)
}

function withoutNumber(spec: NodeSpecWire): string {
  const { dependsOn: _d, issue: _i, pr: _p, ...rest } = spec
  return canonical(rest)
}

/**
 * A spec as one string with every object's keys sorted, at every depth. `JSON.stringify(x, keys)` takes its key list as an
 * allowlist for NESTED objects too, so a step's `run`, `env` or `timeout` never reached the comparison and an edit to one
 * alone saved nothing.
 */
function canonical(value: unknown): string {
  return JSON.stringify(value, (_key, inner: unknown) =>
    inner && typeof inner === 'object' && !Array.isArray(inner)
      ? Object.fromEntries(Object.entries(inner as Record<string, unknown>).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)))
      : inner)
}

const added = (before: string[], after: string[]) => after.filter((x) => !before.includes(x))

/**
 * The calls one save makes, in order. Adding: the node (with its own dependencies), then a link on each
 * node that is to need it. Changing: a full replace only when the node's own fields changed; a number
 * alone is a bind and an edge alone a link or unlink, so neither clears the node's grants.
 */
export function planEdits(original: NodeDraft | null, draft: NodeDraft): PlanEdit[] {
  const spec = specFromDraft(draft)
  const edits: PlanEdit[] = []

  if (original === null) {
    edits.push({ kind: 'add', spec })
  } else {
    const before = specFromDraft(original)
    if (withoutDependencies(before) !== withoutDependencies(spec)) {
      if (withoutNumber(before) === withoutNumber(spec) && (draft.kind === 'issue' || draft.kind === 'pr')) {
        edits.push({
          kind: 'bind', node: draft.id, repo: text(draft.repo) ?? null,
          issue: draft.kind === 'issue' ? draft.number : null, pr: draft.kind === 'pr' ? draft.number : null,
        })
      } else {
        // A replace carries the dependencies itself.
        edits.push({ kind: 'replace', spec })
      }
    }

    if (!edits.some((x) => x.kind === 'replace')) {
      for (const dependency of added(original.dependsOn, draft.dependsOn)) edits.push({ kind: 'link', node: draft.id, dependsOn: dependency })
      for (const dependency of added(draft.dependsOn, original.dependsOn)) edits.push({ kind: 'unlink', node: draft.id, dependsOn: dependency })
    }
  }

  const neededBefore = original?.neededBy ?? []
  for (const dependent of added(neededBefore, draft.neededBy)) edits.push({ kind: 'link', node: dependent, dependsOn: draft.id })
  for (const dependent of added(draft.neededBy, neededBefore)) edits.push({ kind: 'unlink', node: dependent, dependsOn: draft.id })

  return edits
}

/** Does saving replace or rebind the node, which clears its go-ahead and asserted-results grant? */
export function clearsGrants(edits: PlanEdit[]): boolean {
  return edits.some((x) => x.kind === 'replace' || x.kind === 'bind')
}

/** Removing a node: its dependents in this plan are unlinked first, then the node goes. The server
 * refuses a removal while anything still depends on it, so the person confirms the unlinking. */
export function removalEdits(nodeId: string, dependents: string[]): PlanEdit[] {
  return [...dependents.map((d): PlanEdit => ({ kind: 'unlink', node: d, dependsOn: nodeId })), { kind: 'remove', node: nodeId }]
}

const busy = (state: NodeState | undefined) => state !== undefined && (state.status === 'running' || !!state.claimedBy)
const done = (state: NodeState | undefined) => state?.status === 'done'
/** Done as a dependency: a done node still landing its PR (stoat#261) is not, so what depends on it waits. */
const doneForDependents = (state: NodeState | undefined) => done(state) && !state?.landing

/**
 * What the save does to the run, said before it happens: which node becomes ready, which waits on
 * which, and the warnings — an upstream added under an agent already working a node (it was launched
 * without it), an upstream added to a done node (it will not run again), and grants a replace clears.
 */
export function previewEdits(
  original: NodeDraft | null,
  draft: NodeDraft,
  lookup: (ref: string) => NodeState | undefined,
  grants: { approvedBy?: string | null; assertionsBy?: string | null } = {},
): { notes: string[]; warnings: string[] } {
  const notes: string[] = []
  const warnings: string[] = []
  const id = draft.id.trim() || 'the new node'
  const self = original ? lookup(draft.id) : undefined
  const pending = (refs: string[]) => refs.filter((r) => !doneForDependents(lookup(r)))

  if (original === null) {
    const waiting = pending(draft.dependsOn)
    notes.push(waiting.length === 0 ? `'${id}' will be ready as soon as it is added` : `'${id}' will wait on ${waiting.map((x) => `'${x}'`).join(', ')}`)
  } else {
    for (const dependency of added(original.dependsOn, draft.dependsOn)) {
      if (done(self)) warnings.push(`'${id}' is already done: adding '${dependency}' will not run it again`)
      else if (busy(self)) warnings.push(`an agent is working '${id}' now, and it was launched without '${dependency}'`)
      else if (!doneForDependents(lookup(dependency))) notes.push(`'${id}' will wait on '${dependency}'`)
    }
    const removedSome = added(draft.dependsOn, original.dependsOn).length > 0
    if (removedSome && !done(self) && !busy(self) && pending(draft.dependsOn).length === 0) notes.push(`'${id}' becomes ready`)
  }

  const thisDone = doneForDependents(self)
  for (const dependent of added(original?.neededBy ?? [], draft.neededBy)) {
    const state = lookup(dependent)
    if (done(state)) warnings.push(`'${dependent}' is already done: it will not run again with '${id}'`)
    else if (busy(state)) warnings.push(`an agent is working '${dependent}' now, and it was launched without '${id}'`)
    else if (!thisDone) notes.push(`'${dependent}' will wait on '${id}'`)
  }

  if (original !== null && clearsGrants(planEdits(original, draft))) {
    if (grants.approvedBy) warnings.push(`saving replaces '${id}', which clears the go-ahead ${grants.approvedBy} gave it`)
    if (grants.assertionsBy) warnings.push(`saving replaces '${id}', which clears the asserted-results grant ${grants.assertionsBy} gave it`)
  }

  return { notes, warnings }
}

/** Send the edits in order, stopping at the first refusal; the refusal's own messages come back. */
export async function sendEdits(
  slug: string,
  edits: PlanEdit[],
  by: string,
  send: (url: string, init: RequestInit) => Promise<Response> = (url, init) => fetch(url, init),
  /** What the server found wrong with a gate step it kept (stoat#122): warnings, never refusals. */
  onWarnings: (warnings: string[]) => void = () => {},
): Promise<string[]> {
  const plan = `/api/plans/${encodeURIComponent(slug)}/nodes`
  const node = (id: string) => `${plan}/${encodeURIComponent(id)}`
  const json = (method: string, body: unknown): RequestInit => ({ method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })

  for (const edit of edits) {
    const [url, init]: [string, RequestInit] =
      edit.kind === 'add' ? [plan, json('POST', { node: edit.spec, by })]
        : edit.kind === 'replace' ? [node(edit.spec.id), json('PUT', { node: edit.spec, by })]
          : edit.kind === 'bind' ? [`${node(edit.node)}/bind`, json('POST', { repo: edit.repo, issue: edit.issue, pr: edit.pr, by })]
            : edit.kind === 'link' ? [`${node(edit.node)}/depends-on`, json('POST', { dependsOn: edit.dependsOn, by })]
              : edit.kind === 'unlink'
                ? [`${node(edit.node)}/depends-on?dependsOn=${encodeURIComponent(edit.dependsOn)}&by=${encodeURIComponent(by)}`, { method: 'DELETE' }]
                : [`${node(edit.node)}?by=${encodeURIComponent(by)}`, { method: 'DELETE' }]

    const response = await send(url, init)
    if (!response.ok) {
      const refusal = (await response.json().catch(() => null)) as { errors?: string[]; message?: string } | null
      return refusal?.errors?.length ? refusal.errors : [refusal?.message ?? `${init.method} ${url} failed (${response.status})`]
    }

    if (edit.kind === 'add' || edit.kind === 'replace') {
      const saved = (await response.json().catch(() => null)) as { warnings?: string[] | null } | null
      if (saved?.warnings?.length) onWarnings(saved.warnings)
    }
  }

  return []
}
