import { describe, expect, it } from 'vitest'
import {
  clearsGrants, draftFromDetail, emptyDraft, normalizeBrief, planEdits, previewEdits, removalEdits, sendEdits, specFromDraft,
  type NodeState, type PlanNodeDetail,
} from '../nodeAuthoring'

function detail(overrides: Partial<PlanNodeDetail> = {}): PlanNodeDetail {
  return {
    id: 'fix', kind: 'issue', title: 'Fix it', repo: 'JasperFx/wolverine', issue: 7, pr: null, merge: null,
    package: null, feed: null, bump: null, version: null, manifest: null, slice: null, pattern: null, domain: null,
    specs: null, steps: null, dependsOn: ['core'], ...overrides,
  }
}

const states: Record<string, NodeState> = {
  core: { status: 'done' },
  pass: { status: 'waiting' },
  marten: { status: 'running', claimedBy: 'stoat-runner' },
  postgres: { status: 'done' },
  sqlserver: { status: 'waiting' },
}
const lookup = (ref: string) => states[ref]

describe('node authoring', () => {
  describe('shared resources (stoat#101)', () => {
    it('sends what a node uses, sorted, and reads it back so an unchanged save sends nothing', () => {
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'marten', uses: ['sqlserver', 'postgres'] }))
        .toMatchObject({ uses: ['postgres', 'sqlserver'] })
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'core' })).not.toHaveProperty('uses')

      const original = draftFromDetail(detail({ kind: 'test-run-gate', issue: null, repo: null, uses: ['postgres'] }), [])
      expect(original.uses).toEqual(['postgres'])
      expect(planEdits(original, { ...original })).toEqual([])
    })
  })

  describe('re-verifying a gate (stoat#124)', () => {
    it('a whole-branch gate says so, and only a gate sends it', () => {
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'branch-green', reverify: true })).toMatchObject({ reverify: 'on-branch-change' })
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'slice-green' })).not.toHaveProperty('reverify')
      expect(specFromDraft({ ...emptyDraft('slice'), id: 's', pattern: 'command', reverify: true })).not.toHaveProperty('reverify')
    })

    it('reads back from the plan, so saving it unchanged sends nothing', () => {
      const original = draftFromDetail(detail({ kind: 'test-run-gate', issue: null, repo: null, reverify: 'on-branch-change' }), [])
      expect(original.reverify).toBe(true)
      expect(planEdits(original, { ...original })).toEqual([])
    })
  })

  describe('a node kept for a cloud agent (stoat#140)', () => {
    it('sends agent: cloud on a kind the runner launches, and never on another', () => {
      expect(specFromDraft({ ...emptyDraft('issue'), id: 'polecat', repo: 'JasperFx/bobcat', number: 565, cloud: true })).toMatchObject({ agent: 'cloud' })
      expect(specFromDraft({ ...emptyDraft('issue'), id: 'polecat', repo: 'JasperFx/bobcat', number: 565 })).not.toHaveProperty('agent')
      expect(specFromDraft({ ...emptyDraft('publish'), id: 'ship', package: 'Bobcat', bump: 'minor', cloud: true })).not.toHaveProperty('agent')
    })

    it('reads back from the plan, so saving it unchanged sends nothing', () => {
      const original = draftFromDetail(detail({ agent: 'cloud' }), [])
      expect(original.cloud).toBe(true)
      expect(planEdits(original, { ...original })).toEqual([])
    })
  })

  describe('a node\'s own worker model (stoat#178)', () => {
    it('is sent on a kind the runner launches, never on another, and read back so an unchanged save sends nothing', () => {
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'hard', model: ' claude-opus-5-5 ' })).toMatchObject({ model: 'claude-opus-5-5' })
      expect(specFromDraft({ ...emptyDraft('test-run-gate'), id: 'easy', model: '' })).not.toHaveProperty('model')
      expect(specFromDraft({ ...emptyDraft('publish'), id: 'ship', package: 'Bobcat', bump: 'minor', model: 'opus' })).not.toHaveProperty('model')

      const original = draftFromDetail(detail({ model: 'claude-opus-5-5' }), [])
      expect(original.model).toBe('claude-opus-5-5')
      expect(planEdits(original, { ...original })).toEqual([])
    })
  })

  describe('a local pack and the real publish it rehearses (stoat#217, #220)', () => {
    it('carries the repository and the rehearsal through a replace, so an edit never drops the replay', () => {
      const draft = { ...emptyDraft('publish'), id: 'jfx-pack', package: 'JasperFx', feed: 'local', repo: 'JasperFx/jasperfx', rehearses: 'rel-jasperfx' }
      expect(specFromDraft(draft)).toMatchObject({ repo: 'JasperFx/jasperfx', rehearses: 'rel-jasperfx' })
      expect(specFromDraft({ ...draft, rehearses: '' })).not.toHaveProperty('rehearses')
    })
  })

  describe('a pin another node moves (stoat#226)', () => {
    it('carries bumped_by through a replace, so an edit never sets the runner opening a second PR', () => {
      const original = draftFromDetail(detail({ kind: 'consume', issue: null, repo: 'JasperFx/wolverine', package: 'Weasel.Core', bumpedBy: 'wv-release-pr' }), [])
      expect(specFromDraft({ ...original, title: 'Renamed' })).toMatchObject({ bumpedBy: 'wv-release-pr' })
      expect(specFromDraft({ ...original, bumpedBy: '' })).not.toHaveProperty('bumpedBy')
    })
  })

  describe('a node that runs alone on the machine (stoat#221)', () => {
    it('carries exclusive through a replace, so an edit from the page never makes it share the machine', () => {
      const original = draftFromDetail(detail({ kind: 'test-run-gate', issue: null, exclusive: 'machine' }), [])
      expect(specFromDraft({ ...original, title: 'Renamed' })).toMatchObject({ exclusive: 'machine' })
      expect(specFromDraft({ ...original, exclusive: '' })).not.toHaveProperty('exclusive')
    })
  })

  describe('the branch a consume node\'s pin is read from (stoat#156)', () => {
    it('is sent for a consume node, and read back so an unchanged save sends nothing', () => {
      const take = { ...emptyDraft('consume'), id: 'take', repo: 'JasperFx/wolverine', package: 'JasperFx', branch: 'net11' }
      expect(specFromDraft(take)).toMatchObject({ branch: 'net11' })
      expect(specFromDraft({ ...take, branch: '  ' })).not.toHaveProperty('branch')
      expect(specFromDraft({ ...emptyDraft('issue'), id: 'fix', repo: 'JasperFx/wolverine', branch: 'net11' })).not.toHaveProperty('branch')

      // A YAML-authored branch survives an edit from the page: a replace clears what it leaves out.
      const original = draftFromDetail(detail({ kind: 'consume', issue: null, package: 'JasperFx', branch: 'net11' }), [])
      expect(original.branch).toBe('net11')
      expect(planEdits(original, { ...original })).toEqual([])
      expect(planEdits(original, { ...original, title: 'Take JasperFx' })).toEqual([
        { kind: 'replace', spec: expect.objectContaining({ branch: 'net11' }) },
      ])
    })
  })

  describe('a node\'s brief (stoat#123)', () => {
    it('is sent on any kind, normalized the way the server stores it', () => {
      const gate = { ...emptyDraft('test-run-gate'), id: 'pass', brief: 'Fix #5035 first.  \r\n\r\n- keep it at 5 minutes\r\n' }
      expect(specFromDraft(gate)).toMatchObject({ brief: 'Fix #5035 first.\n\n- keep it at 5 minutes' })
      expect(specFromDraft({ ...gate, brief: '  \n ' })).not.toHaveProperty('brief')
      expect(normalizeBrief('  indented first line\n')).toBe('  indented first line')
    })

    it('opened and saved unchanged sends nothing, so it never clears a go-ahead', () => {
      const original = draftFromDetail(detail({ brief: 'Only the lanes.\nNot the board.' }), [])
      expect(original.brief).toBe('Only the lanes.\nNot the board.')
      expect(planEdits(original, { ...original, brief: 'Only the lanes.  \r\nNot the board.\n' })).toEqual([])
    })

    it('a new brief is a replace, which clears the go-ahead: new instructions are new work', () => {
      const original = draftFromDetail(detail({ brief: null }), [])
      const edits = planEdits(original, { ...original, brief: 'Read the retro first.' })

      expect(edits).toHaveLength(1)
      expect(edits[0]).toMatchObject({ kind: 'replace', spec: { brief: 'Read the retro first.' } })
      expect(clearsGrants(edits)).toBe(true)
    })
  })

  describe('the spec a draft sends', () => {
    it('sends only the fields its kind takes, and leaves blanks out', () => {
      const gate = { ...emptyDraft('test-run-gate', ['core']), id: 'pass', title: 'Pass steps', package: 'stray' }
      gate.steps = [{ id: 'core', title: 'CoreTests', run: 'dotnet test' }, { id: ' ', title: '', run: '' }, { id: 'pg', title: '', run: '' }]

      expect(specFromDraft(gate)).toEqual({
        id: 'pass', kind: 'test-run-gate', title: 'Pass steps',
        steps: [{ id: 'core', title: 'CoreTests', run: 'dotnet test' }, { id: 'pg' }],
        dependsOn: ['core'],
      })
    })

    it('carries a gate’s repo and a step’s cwd, env and timeout through a replace, so editing a title never drops them (stoat#154)', () => {
      const original = draftFromDetail(detail({
        kind: 'test-run-gate', repo: 'JasperFx/wolverine',
        steps: [{ id: 'http', title: null, run: 'dotnet test', cwd: 'src/Http', env: { CI_JOB_NAME: 'http' }, timeout: '00:20:00' }],
      }), [])

      expect(specFromDraft({ ...original, title: 'HTTP green' })).toMatchObject({
        kind: 'test-run-gate', repo: 'JasperFx/wolverine', title: 'HTTP green',
        steps: [{ id: 'http', run: 'dotnet test', cwd: 'src/Http', env: { CI_JOB_NAME: 'http' }, timeout: '20m' }],
      })
      expect(planEdits(original, { ...original })).toEqual([])
    })

    it('edits a step’s cwd, env and timeout as text, one KEY=VALUE per line (handoff 2026-10-22)', () => {
      const original = draftFromDetail(detail({
        kind: 'test-run-gate',
        steps: [{ id: 'http', title: null, run: 'dotnet test', cwd: 'src/Http', env: { A: '1', CONN: 'Host=x;Port=5433' }, timeout: '01:30:00' }],
      }), [])
      expect(original.steps[0]).toMatchObject({ cwd: 'src/Http', env: 'A=1\nCONN=Host=x;Port=5433', timeout: '1h30m' })

      const draft = { ...original, steps: [{ ...original.steps[0]!, cwd: ' src/Core ', env: 'A=2\n\n  B = two words \nBROKEN', timeout: '45m' }] }
      expect(specFromDraft(draft).steps).toEqual([
        // A line with no '=' goes with no value, so the server's refusal names it.
        { id: 'http', run: 'dotnet test', cwd: 'src/Core', env: { A: '2', B: ' two words', BROKEN: null }, timeout: '45m' },
      ])
      expect(planEdits(original, draft)).toMatchObject([{ kind: 'replace' }])

      // A step's command alone is a change too: the comparison once saw only top-level keys inside a step.
      const rerun = { ...original, steps: [{ ...original.steps[0]!, run: 'dotnet test -f net10.0' }] }
      expect(planEdits(original, rerun)).toMatchObject([{ kind: 'replace' }])

      const cleared = { ...original, steps: [{ ...original.steps[0]!, cwd: '', env: '', timeout: '' }] }
      expect(specFromDraft(cleared).steps).toEqual([{ id: 'http', run: 'dotnet test' }])
    })

    it('reads a slice’s specs one per line, and a publish’s bump', () => {
      const slice = { ...emptyDraft('slice'), id: 'propose', pattern: 'command', specs: 'Booking/Propose\n\n Booking/Refused \n' }
      expect(specFromDraft(slice)).toEqual({ id: 'propose', kind: 'slice', pattern: 'command', specs: ['Booking/Propose', 'Booking/Refused'] })

      const publish = { ...emptyDraft('publish'), id: 'ship', package: 'WolverineFx', bump: 'minor' }
      expect(specFromDraft(publish)).toEqual({ id: 'ship', kind: 'publish', package: 'WolverineFx', bump: 'minor' })
    })

    it('carries a person’s merge-on-green through a replace, so editing a title never drops it', () => {
      const draft = draftFromDetail(detail({ merge: 'merge-on-green' }), [])
      draft.title = 'Retitled'
      expect(specFromDraft(draft).merge).toBe('merge-on-green')
      // ...and a new node never has it: only the pill turns it on.
      expect(specFromDraft({ ...emptyDraft('issue'), id: 'new', repo: 'o/r' }).merge).toBeUndefined()
    })
  })

  describe('the calls a save makes', () => {
    it('adds the node, then links each node that is to need it', () => {
      const draft = { ...emptyDraft('test-run-gate', ['core']), id: 'pass', neededBy: ['sqlserver', 'mysql'] }

      expect(planEdits(null, draft)).toEqual([
        { kind: 'add', spec: { id: 'pass', kind: 'test-run-gate', dependsOn: ['core'] } },
        { kind: 'link', node: 'sqlserver', dependsOn: 'pass' },
        { kind: 'link', node: 'mysql', dependsOn: 'pass' },
      ])
    })

    it('rewires with link and unlink, never a replace, so the node keeps its grants', () => {
      const original = draftFromDetail(detail({ dependsOn: ['core', 'old'] }), ['marten'])
      const draft = { ...original, dependsOn: ['core', 'pass'], neededBy: [] }

      const edits = planEdits(original, draft)
      expect(edits).toEqual([
        { kind: 'link', node: 'fix', dependsOn: 'pass' },
        { kind: 'unlink', node: 'fix', dependsOn: 'old' },
        { kind: 'unlink', node: 'marten', dependsOn: 'fix' },
      ])
      expect(clearsGrants(edits)).toBe(false)
    })

    it('binds a new number without a replace', () => {
      const original = draftFromDetail(detail({ issue: null }), [])
      const edits = planEdits(original, { ...original, number: 5017 })

      expect(edits).toEqual([{ kind: 'bind', node: 'fix', repo: 'JasperFx/wolverine', issue: 5017, pr: null }])
    })

    it('replaces the node when its own fields change, carrying its dependencies in the replace', () => {
      const original = draftFromDetail(detail(), [])
      const edits = planEdits(original, { ...original, title: 'Fix it properly', dependsOn: ['core', 'pass'] })

      expect(edits).toEqual([{ kind: 'replace', spec: { id: 'fix', kind: 'issue', title: 'Fix it properly', repo: 'JasperFx/wolverine', issue: 7, dependsOn: ['core', 'pass'] } }])
      expect(clearsGrants(edits)).toBe(true)
    })

    it('changes nothing when nothing changed', () => {
      const original = draftFromDetail(detail({ title: 'fix' }), ['marten'])
      expect(planEdits(original, { ...original })).toEqual([])
    })

    it('removes a node by unlinking its dependents first, which the server otherwise refuses', () => {
      expect(removalEdits('pass', ['sqlserver', 'mysql'])).toEqual([
        { kind: 'unlink', node: 'sqlserver', dependsOn: 'pass' },
        { kind: 'unlink', node: 'mysql', dependsOn: 'pass' },
        { kind: 'remove', node: 'pass' },
      ])
    })
  })

  describe('what the save does to the run, said first', () => {
    it('says a new node is ready at once when its upstreams are done, and who will wait on it', () => {
      const draft = { ...emptyDraft('test-run-gate', ['core']), id: 'pass', neededBy: ['sqlserver'] }

      expect(previewEdits(null, draft, lookup)).toEqual({
        notes: ["'pass' will be ready as soon as it is added", "'sqlserver' will wait on 'pass'"],
        warnings: [],
      })
    })

    it('warns when a new upstream goes under an agent already working a node, or under a done one', () => {
      const draft = { ...emptyDraft('test-run-gate', ['core']), id: 'pass', neededBy: ['marten', 'postgres'] }

      expect(previewEdits(null, draft, lookup).warnings).toEqual([
        "an agent is working 'marten' now, and it was launched without 'pass'",
        "'postgres' is already done: it will not run again with 'pass'",
      ])
    })

    it('says a node waits on a new upstream, and becomes ready when its last pending one is unlinked', () => {
      const original = { ...draftFromDetail(detail({ id: 'sqlserver', kind: 'test-run-gate', issue: null, repo: null, dependsOn: ['core'] }), []) }
      expect(previewEdits(original, { ...original, dependsOn: ['core', 'pass'] }, lookup).notes).toEqual(["'sqlserver' will wait on 'pass'"])

      const waiting = { ...original, dependsOn: ['core', 'pass'] }
      expect(previewEdits(waiting, { ...waiting, dependsOn: ['core'] }, lookup).notes).toEqual(["'sqlserver' becomes ready"])
    })

    it('never says a node is ready on an upstream still landing its PR (stoat#261)', () => {
      const landing = (ref: string) => (ref === 'core' ? { status: 'done', landing: { pr: 790 } } : lookup(ref))
      const draft = { ...emptyDraft('test-run-gate', ['core']), id: 'pass' }

      expect(previewEdits(null, draft, landing).notes).toEqual(["'pass' will wait on 'core'"])
    })

    it('warns that a replace clears the go-ahead, and says nothing of it for a rewire', () => {
      const original = draftFromDetail(detail(), [])
      const grants = { approvedBy: 'jeremy' }

      expect(previewEdits(original, { ...original, title: 'New' }, lookup, grants).warnings)
        .toEqual(["saving replaces 'fix', which clears the go-ahead jeremy gave it"])
      expect(previewEdits(original, { ...original, dependsOn: ['core', 'pass'] }, lookup, grants).warnings).toEqual([])
    })
  })

  describe('sending', () => {
    it('sends each call to its route as the person, and stops at a refusal with its own words', async () => {
      const calls: { url: string; method: string; body: unknown }[] = []
      const send = async (url: string, init: RequestInit) => {
        calls.push({ url, method: init.method!, body: init.body ? JSON.parse(String(init.body)) : undefined })
        return url.includes('/mysql/')
          ? new Response(JSON.stringify({ errors: ["node 'mysql' would depend on itself"] }), { status: 400 })
          : new Response('{}', { status: 200 })
      }

      const errors = await sendEdits('outbox', [
        { kind: 'add', spec: { id: 'pass', kind: 'test-run-gate' } },
        { kind: 'link', node: 'mysql', dependsOn: 'pass' },
        { kind: 'link', node: 'oracle', dependsOn: 'pass' },
      ], 'jeremy', send)

      expect(errors).toEqual(["node 'mysql' would depend on itself"])
      expect(calls).toEqual([
        { url: '/api/plans/outbox/nodes', method: 'POST', body: { node: { id: 'pass', kind: 'test-run-gate' }, by: 'jeremy' } },
        { url: '/api/plans/outbox/nodes/mysql/depends-on', method: 'POST', body: { dependsOn: 'pass', by: 'jeremy' } },
      ])
    })

    it('hands on the step warnings a saved node came back with, and saves anyway (stoat#122)', async () => {
      const send = async () =>
        new Response(JSON.stringify({ slug: 'outbox', warnings: ['pass/http: src/Http.Tests/Http.Tests.csproj targets net10.0, not net9.0'] }), { status: 200 })
      const warned: string[] = []

      const errors = await sendEdits('outbox', [{ kind: 'replace', spec: { id: 'pass', kind: 'test-run-gate' } }], 'jeremy', send,
        (said) => warned.push(...said))

      expect(errors).toEqual([])
      expect(warned).toEqual(['pass/http: src/Http.Tests/Http.Tests.csproj targets net10.0, not net9.0'])
    })

    it('unlinks and removes with the query the routes read', async () => {
      const urls: string[] = []
      const send = async (url: string, init: RequestInit) => {
        urls.push(`${init.method} ${url}`)
        return new Response('{}', { status: 200 })
      }

      await sendEdits('outbox', removalEdits('pass', ['other/plan-node']), 'jeremy', send)

      expect(urls).toEqual([
        'DELETE /api/plans/outbox/nodes/other%2Fplan-node/depends-on?dependsOn=pass&by=jeremy',
        'DELETE /api/plans/outbox/nodes/pass?by=jeremy',
      ])
    })
  })
})
