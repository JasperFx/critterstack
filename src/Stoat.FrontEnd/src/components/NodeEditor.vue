<script setup lang="ts">
/**
 * Add, change, remove and rewire one of a plan's nodes from the plan page (stoat#109). A thin form over
 * lib/nodeAuthoring: the decisions (which calls a save makes, what it does to the run) are made and
 * tested there, and the server's own refusals are shown as they come back.
 */
import { computed, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { currentActor } from '@/lib/actor'
import {
  BUMPS, CLOUD_KINDS, NODE_KINDS, SLICE_PATTERNS, draftFromDetail, emptyDraft, planEdits, previewEdits, removalEdits, sendEdits,
  type NodeDraft, type NodeEditorRequest, type NodeState, type PlanNodeDetail,
} from '@/lib/nodeAuthoring'
import { usePlansStore, type NodeStatus } from '@/stores/plans-store'

const props = defineProps<{
  slug: string
  /** This plan's own nodes (borrowed ones are another plan's to edit). */
  nodes: NodeStatus[]
  request: NodeEditorRequest | null
}>()

const emit = defineEmits<{ close: []; saved: []; note: [id: string] }>()

const plans = usePlansStore()
const open = computed({
  get: () => props.request !== null,
  set: (value: boolean) => {
    if (!value) emit('close')
  },
})

const original = ref<NodeDraft | null>(null)
const draft = ref<NodeDraft>(emptyDraft())
const errors = ref<string[]>([])
const saving = ref(false)
const loading = ref(false)

const editing = computed(() => props.request?.mode === 'edit')
const otherIds = computed(() => props.nodes.map((n) => n.id).filter((id) => id !== draft.value.id).sort())
const status = computed(() => (editing.value ? props.nodes.find((n) => n.id === draft.value.id) : undefined))

/** This plan's dependents of a node, which a removal must unlink first. */
function dependentsOf(id: string): string[] {
  return props.nodes.filter((n) => n.dependsOn.includes(id)).map((n) => n.id).sort()
}

/** The plan's declared resources (stoat#101), what a node can say it uses. */
const resources = ref<string[]>([])

async function loadResources(): Promise<void> {
  const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}`).catch(() => null)
  const plan = response?.ok ? ((await response.json()) as { resources?: Record<string, number> | null }) : null
  resources.value = Object.keys(plan?.resources ?? {}).sort()
}

async function load(request: NodeEditorRequest | null): Promise<void> {
  errors.value = []
  if (request === null) return
  void loadResources()
  if (request.mode === 'add') {
    original.value = null
    draft.value = emptyDraft('test-run-gate', request.dependsOn ?? [])
    return
  }

  // The plan's own word on the node, not its derived status: the fields a replace must send back.
  loading.value = true
  try {
    const response = await fetch(`/api/plans/${encodeURIComponent(props.slug)}`)
    const plan = response.ok ? ((await response.json()) as { nodes: PlanNodeDetail[] }) : null
    const node = plan?.nodes.find((n) => n.id === request.id)
    if (!node) {
      errors.value = [`could not load node '${request.id}' (${response.status})`]
      return
    }
    original.value = draftFromDetail(node, dependentsOf(node.id))
    draft.value = draftFromDetail(node, dependentsOf(node.id))
  } finally {
    loading.value = false
  }
}

watch(() => props.request, (request) => void load(request), { immediate: true })

/** Another node's state, for the preview: this plan's from the page, a borrowed `plan/node` from its plan. */
function lookup(ref: string): NodeState | undefined {
  const slash = ref.indexOf('/')
  const node = slash < 0
    ? props.nodes.find((n) => n.id === ref)
    : plans.statusOf(ref.slice(0, slash))?.nodes.find((n) => n.id === ref.slice(slash + 1))
  return node ? { status: node.status, claimedBy: node.claimedBy, landing: node.landing } : undefined
}

const edits = computed(() => planEdits(original.value, draft.value))
const preview = computed(() => previewEdits(original.value, draft.value, lookup, {
  approvedBy: status.value?.approvedForAgents?.by,
  assertionsBy: status.value?.assertionsAllowed?.by,
}))

function addStep(): void {
  draft.value.steps.push({ id: '', title: '', run: '' })
}

function removeStep(index: number): void {
  draft.value.steps.splice(index, 1)
}

async function save(): Promise<void> {
  if (edits.value.length === 0) {
    emit('close')
    return
  }
  saving.value = true
  try {
    const warnings: string[] = []
    errors.value = await sendEdits(props.slug, edits.value, currentActor(), undefined, (said) => warnings.push(...said))
    if (errors.value.length === 0) emit('saved')
    // Saved anyway: a step check is a warning (stoat#122), since the checkout it read may be behind.
    if (warnings.length > 0) {
      ElMessage({ type: 'warning', showClose: true, duration: 0, message: `Saved, but check the steps: ${warnings.join(' · ')}` })
    }
  } finally {
    saving.value = false
  }
}

async function remove(): Promise<void> {
  const id = draft.value.id
  const dependents = dependentsOf(id)
  try {
    await ElMessageBox.confirm(
      dependents.length === 0
        ? `'${id}' leaves the plan. Its history stays on the plan's stream.`
        : `${dependents.map((d) => `'${d}'`).join(', ')} depend${dependents.length === 1 ? 's' : ''} on '${id}'. `
          + `Their dependency on it is removed first, then '${id}' leaves the plan. A node in another plan that depends on it is refused.`,
      `Remove '${id}'?`,
      { confirmButtonText: 'Remove', cancelButtonText: 'Keep', type: 'warning', autofocus: false },
    )
  } catch {
    return
  }

  saving.value = true
  try {
    errors.value = await sendEdits(props.slug, removalEdits(id, dependents), currentActor())
    if (errors.value.length === 0) emit('saved')
  } finally {
    saving.value = false
  }
}

/** "+ downstream": a new node that depends on this one. */
function addDownstream(): void {
  const id = draft.value.id
  original.value = null
  draft.value = emptyDraft('test-run-gate', [id])
  errors.value = []
}

defineExpose({ draft, original, edits, preview, save, remove, addDownstream, addStep })
</script>

<template>
  <el-dialog
    v-model="open"
    :title="original ? `Edit '${original.id}'` : 'Add a node'"
    width="680px"
    :close-on-click-modal="false"
    class="bm-node-editor"
  >
    <div v-if="loading" class="bm-node-editor-loading">Loading the node…</div>
    <el-form v-else label-position="top" class="bm-node-editor-form" @submit.prevent>
      <div class="bm-node-editor-row">
        <el-form-item label="Id" class="bm-node-editor-id">
          <el-input v-model="draft.id" :disabled="!!original" placeholder="lower-case-kebab" />
        </el-form-item>
        <el-form-item label="Kind" class="bm-node-editor-kind">
          <el-select v-model="draft.kind" :disabled="!!original">
            <el-option v-for="kind in NODE_KINDS" :key="kind" :label="kind" :value="kind" />
          </el-select>
        </el-form-item>
      </div>

      <el-form-item label="Title (what an agent is told the node is)">
        <el-input v-model="draft.title" type="textarea" :autosize="{ minRows: 1, maxRows: 4 }" :placeholder="draft.id || 'defaults to the id'" />
      </el-form-item>

      <!-- stoat#123: the author's instructions, any kind. The runner puts them in the agent's prompt under the title. -->
      <el-form-item label="Brief (markdown: your instructions to the agent, under the title)">
        <el-input
          v-model="draft.brief"
          type="textarea"
          class="bm-node-editor-brief"
          :autosize="{ minRows: 2, maxRows: 12 }"
          placeholder="What to do and how — what a gate or slice has no issue to say. Never changes what done means."
        />
      </el-form-item>

      <div v-if="draft.kind === 'test-run-gate'" class="bm-node-editor-row">
        <el-form-item label="Repository (where its steps run; optional)">
          <el-input v-model="draft.repo" placeholder="owner/name, or the plan's alias" />
        </el-form-item>
      </div>

      <div v-if="draft.kind === 'issue' || draft.kind === 'pr'" class="bm-node-editor-row">
        <el-form-item label="Repository">
          <el-input v-model="draft.repo" placeholder="owner/name, or the plan's alias" />
        </el-form-item>
        <el-form-item :label="draft.kind === 'issue' ? 'Issue number' : 'PR number'">
          <el-input-number v-model="draft.number" :min="1" :controls="false" placeholder="unbound" />
        </el-form-item>
      </div>
      <div v-if="draft.merge === 'merge-on-green'" class="bm-node-editor-note">
        Auto-merge stays as it is; switch it with the card's pill.
      </div>

      <div v-if="draft.kind === 'publish'" class="bm-node-editor-row">
        <el-form-item label="Package"><el-input v-model="draft.package" /></el-form-item>
        <el-form-item label="Feed"><el-input v-model="draft.feed" placeholder="nuget.org" /></el-form-item>
        <el-form-item label="Bump">
          <el-select v-model="draft.bump" clearable>
            <el-option v-for="bump in BUMPS" :key="bump" :label="bump" :value="bump" />
          </el-select>
        </el-form-item>
        <el-form-item label="Or an exact version"><el-input v-model="draft.version" /></el-form-item>
      </div>

      <div v-if="draft.kind === 'consume'" class="bm-node-editor-row">
        <el-form-item label="Repository"><el-input v-model="draft.repo" /></el-form-item>
        <el-form-item label="Package"><el-input v-model="draft.package" /></el-form-item>
        <el-form-item label="Manifest"><el-input v-model="draft.manifest" placeholder="Directory.Packages.props" /></el-form-item>
        <el-form-item label="Branch"><el-input v-model="draft.branch" placeholder="the repo's, else the default branch" /></el-form-item>
      </div>

      <div v-if="draft.kind === 'slice'">
        <div class="bm-node-editor-row">
          <el-form-item label="Pattern">
            <el-select v-model="draft.pattern">
              <el-option v-for="pattern in SLICE_PATTERNS" :key="pattern" :label="pattern" :value="pattern" />
            </el-select>
          </el-form-item>
          <el-form-item label="Slice"><el-input v-model="draft.slice" :placeholder="draft.id || 'defaults to the id'" /></el-form-item>
          <el-form-item label="Domain"><el-input v-model="draft.domain" /></el-form-item>
        </div>
        <el-form-item label="Specs ({Feature}/{Scenario}, one per line)">
          <el-input v-model="draft.specs" type="textarea" :autosize="{ minRows: 2, maxRows: 8 }" />
        </el-form-item>
      </div>

      <el-form-item v-if="draft.kind === 'test-run-gate'" label="Steps (the gate is done when every one passes)">
        <div class="bm-node-editor-steps">
          <div v-for="(step, index) in draft.steps" :key="index" class="bm-node-editor-step-block" data-test="step-editor">
            <div class="bm-node-editor-step">
              <el-input v-model="step.id" placeholder="id" class="bm-node-editor-step-id" />
              <el-input v-model="step.title" placeholder="title" class="bm-node-editor-step-title" />
              <el-input v-model="step.run" placeholder="command, e.g. dotnet test --project …" class="bm-node-editor-step-run" />
              <el-button text type="danger" title="Remove this step" @click="removeStep(index)">✕</el-button>
            </div>
            <!-- Where and how long it runs, and its environment (stoat#154): the plan's word, which gate exec applies. -->
            <div class="bm-node-editor-step bm-node-editor-step-more">
              <el-input v-model="step.cwd" placeholder="cwd, relative to the checkout" class="bm-node-editor-step-cwd" data-test="step-cwd" />
              <el-input v-model="step.timeout" placeholder="timeout: 20m, 1h30m" class="bm-node-editor-step-timeout" data-test="step-timeout" />
              <el-input v-model="step.env" type="textarea" :autosize="{ minRows: 1, maxRows: 6 }" placeholder="env: KEY=VALUE per line"
                class="bm-node-editor-step-env" data-test="step-env" />
            </div>
          </div>
          <el-button size="small" @click="addStep">+ step</el-button>
        </div>
      </el-form-item>

      <el-form-item v-if="draft.kind === 'test-run-gate'" class="bm-node-editor-reverify">
        <el-checkbox v-model="draft.reverify">
          Verify again whenever the integration branch carries something it did not pass on (a whole-branch check)
        </el-checkbox>
      </el-form-item>

      <el-form-item v-if="CLOUD_KINDS.includes(draft.kind)" class="bm-node-editor-cloud">
        <el-checkbox v-model="draft.cloud">
          Keep it for a cloud agent (agent: cloud): the plan runner never takes a local slot for it
        </el-checkbox>
      </el-form-item>

      <el-form-item v-if="CLOUD_KINDS.includes(draft.kind)" label="Worker model (blank: the run's, the plan's, or claude-sonnet-5-5)">
        <el-input v-model="draft.model" placeholder="e.g. claude-opus-5-5 for a hard node" class="bm-node-editor-model" />
      </el-form-item>

      <el-form-item v-if="resources.length > 0" label="Uses (shared resources it holds while it runs)">
        <el-select v-model="draft.uses" multiple placeholder="none" class="bm-node-editor-uses">
          <el-option v-for="name in resources" :key="name" :label="name" :value="name" />
        </el-select>
      </el-form-item>

      <div class="bm-node-editor-row">
        <el-form-item label="Depends on">
          <el-select v-model="draft.dependsOn" multiple filterable allow-create default-first-option placeholder="nodes, or plan/node">
            <el-option v-for="id in otherIds" :key="id" :label="id" :value="id" />
          </el-select>
        </el-form-item>
        <el-form-item label="Needed by (these will depend on it)">
          <el-select v-model="draft.neededBy" multiple filterable placeholder="this plan's nodes">
            <el-option v-for="id in otherIds" :key="id" :label="id" :value="id" />
          </el-select>
        </el-form-item>
      </div>

      <div v-if="preview.notes.length || preview.warnings.length" class="bm-node-editor-preview">
        <div v-for="note in preview.notes" :key="note" class="bm-node-editor-preview-note">{{ note }}</div>
        <div v-for="warning in preview.warnings" :key="warning" class="bm-node-editor-preview-warning">⚠ {{ warning }}</div>
      </div>

      <div v-if="errors.length" class="bm-node-editor-errors">
        <div v-for="error in errors" :key="error">{{ error }}</div>
      </div>
    </el-form>

    <template #footer>
      <div class="bm-node-editor-footer">
        <div>
          <el-button v-if="original" type="danger" plain :disabled="saving" @click="remove">Remove…</el-button>
          <el-button v-if="original" :disabled="saving" title="A new node that depends on this one" @click="addDownstream">+ downstream</el-button>
          <el-button v-if="original" :disabled="saving" title="A note on this node, as your word: it moves no status (stoat#119)" @click="emit('note', original.id)">+ note</el-button>
        </div>
        <div>
          <el-button :disabled="saving" @click="emit('close')">Cancel</el-button>
          <el-button type="primary" :loading="saving" :disabled="loading || !draft.id.trim()" @click="save">
            {{ original ? (edits.length ? 'Save' : 'Close') : 'Add' }}
          </el-button>
        </div>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-node-editor-row {
  display: flex;
  gap: 12px;
}

.bm-node-editor-row > * {
  flex: 1;
  min-width: 0;
}

.bm-node-editor-id {
  flex: 2;
}

.bm-node-editor-steps {
  display: flex;
  flex-direction: column;
  gap: 6px;
  width: 100%;
}

.bm-node-editor-step {
  display: flex;
  gap: 6px;
  align-items: center;
}

.bm-node-editor-step-block {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.bm-node-editor-step-more {
  align-items: flex-start;
  padding-left: 116px;
}

.bm-node-editor-step-cwd {
  flex: 0 0 200px;
}

.bm-node-editor-step-timeout {
  flex: 0 0 140px;
}

.bm-node-editor-step-env {
  flex: 1;
}

.bm-node-editor-step-id {
  flex: 0 0 110px;
}

.bm-node-editor-step-title {
  flex: 0 0 140px;
}

.bm-node-editor-step-run {
  flex: 1;
}

.bm-node-editor-note {
  margin: -8px 0 12px;
  font-size: 12px;
  color: var(--stoat-neutral-400);
}

.bm-node-editor-preview {
  margin-top: 4px;
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--stoat-surface-soft);
  font-size: 12px;
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.bm-node-editor-preview-note {
  color: var(--stoat-neutral-300);
}

.bm-node-editor-preview-warning {
  color: var(--bm-state-retrying);
}

.bm-node-editor-errors {
  margin-top: 8px;
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--bm-state-failed-bg);
  color: var(--bm-state-failed);
  font-size: 12px;
}

.bm-node-editor-footer {
  display: flex;
  justify-content: space-between;
}

.bm-node-editor-loading {
  color: var(--stoat-neutral-400);
}
</style>
