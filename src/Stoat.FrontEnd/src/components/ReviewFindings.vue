<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import MarkdownView from '@/components/MarkdownView.vue'
import { currentActor } from '@/lib/actor'
import {
  acceptFinding, GateFixKinds, proposedFixId, proposedFixKind, rejectFinding, signOffReview, type FixEdits, type ReviewFinding, type ReviewRecord,
} from '@/lib/reviews'

/**
 * A review node's findings, for a person to decide (stoat#125): accept one (optionally editing the fix node it becomes),
 * reject one with a reason, or sign off a review that found nothing. Nothing here is reachable by an agent.
 *
 * A red test-run gate's findings too (stoat#270): its worker's diagnosis, one finding per cause with its evidence. Accepting one
 * makes an unbound issue in the repository it suggests (its brief carrying the evidence), or a person's step for an environment,
 * and the gate waits on it. A gate is never signed off: its runs decide it.
 */
const props = defineProps<{ slug: string; node: string; review: ReviewRecord | null; open: boolean; kind?: string }>()
const emit = defineEmits<{ close: []; changed: [] }>()

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })
const edits = reactive<Record<string, FixEdits>>({})
const busy = ref(false)
const gate = computed(() => props.kind === 'test-run-gate')

watch(() => props.review, (review) => {
  for (const finding of review?.findings ?? []) {
    edits[finding.id] ??= gate.value
      ? { id: proposedFixId(props.node, finding.id), title: finding.title, brief: finding.brief, kind: proposedFixKind(finding), repo: finding.repository ?? '' }
      : { id: proposedFixId(props.node, finding.id), title: finding.title, brief: finding.brief }
  }
}, { immediate: true })

async function act(work: () => Promise<{ ok: true } | { ok: false; reason: string }>): Promise<void> {
  busy.value = true
  try {
    const done = await work()
    if (!done.ok) ElMessage.error(done.reason)
    else emit('changed')
  } finally {
    busy.value = false
  }
}

function accept(finding: ReviewFinding): Promise<void> {
  const edited = edits[finding.id]!
  // A gate's proposed brief carries the evidence (stoat#270): an unedited brief is left to the server so the failing tests ride along.
  const sent = gate.value && edited.brief === finding.brief ? { ...edited, brief: '' } : edited
  return act(() => acceptFinding(props.slug, props.node, finding.id, sent, currentActor()))
}

async function reject(finding: ReviewFinding): Promise<void> {
  let reason: string
  try {
    reason = ((await ElMessageBox.prompt(`Why is '${finding.title}' not worth fixing?`, 'Reject this finding', {
      confirmButtonText: 'Reject', cancelButtonText: 'Keep it', inputPlaceholder: 'Already handled in …',
    })) as { value: string }).value
  } catch {
    return
  }
  await act(() => rejectFinding(props.slug, props.node, finding.id, reason, currentActor()))
}

function signOff(): Promise<void> {
  return act(() => signOffReview(props.slug, props.node, currentActor()))
}
</script>

<template>
  <el-dialog v-model="visible" :title="gate ? `Findings on gate '${node}'` : `Review '${node}'`" width="760px" class="bm-review-findings">
    <div v-if="!review?.submitted" class="bm-review-empty">No review has been submitted yet.</div>
    <template v-else>
      <p v-if="review.summary" class="bm-review-summary">{{ review.summary }}</p>
      <p v-if="gate" class="bm-review-who">Diagnosed by {{ review.agent }}. A finding becomes plan work only when you accept it, and the gate then waits on it.</p>
      <p v-else class="bm-review-who">Reviewed by {{ review.agent }}. A finding becomes plan work only when you accept it.</p>

      <div v-if="review.findings.length === 0 && !gate" class="bm-review-nothing">
        <span v-if="review.signedOffBy">It found nothing; signed off by {{ review.signedOffBy }}.</span>
        <template v-else>
          <span>It found nothing. A review is done only when a person says so.</span>
          <el-button type="primary" size="small" :loading="busy" class="bm-review-sign-off" @click="signOff">Sign it off</el-button>
        </template>
      </div>

      <div v-for="finding in review.findings" :key="finding.id" class="bm-review-finding" :data-decision="finding.decision ?? 'open'">
        <div class="bm-review-finding-head">
          <span class="bm-review-finding-id">{{ finding.id }}</span>
          <span v-if="finding.severity" class="bm-review-finding-severity">{{ finding.severity }}</span>
          <span v-if="finding.cause" class="bm-review-finding-cause">{{ finding.cause }}</span>
          <strong class="bm-review-finding-title">{{ finding.title }}</strong>
          <span v-if="finding.decision === 'accepted'" class="bm-review-decided">accepted by {{ finding.by }} → {{ finding.nodeId }}</span>
          <span v-else-if="finding.decision === 'rejected'" class="bm-review-decided">rejected by {{ finding.by }}{{ finding.reason ? `: ${finding.reason}` : '' }}</span>
        </div>
        <div v-if="finding.evidence" class="bm-review-evidence">
          <span v-if="finding.evidence.step">step {{ finding.evidence.step }}</span>
          <span v-if="finding.evidence.framework">{{ finding.evidence.framework }}</span>
          <span v-if="finding.evidence.rerun">re-run alone: {{ finding.evidence.rerun }}</span>
          <ul v-if="finding.evidence.failingTests?.length" class="bm-review-failing">
            <li v-for="test in finding.evidence.failingTests" :key="test"><code>{{ test }}</code></li>
          </ul>
        </div>
        <MarkdownView v-if="finding.decision !== null" :source="finding.brief" class="bm-review-brief" />
        <div v-else class="bm-review-edit">
          <el-input v-model="edits[finding.id]!.id" size="small" class="bm-review-fix-id" placeholder="fix node id" />
          <el-input v-model="edits[finding.id]!.title" size="small" class="bm-review-fix-title" placeholder="title" />
          <el-input v-model="edits[finding.id]!.brief" type="textarea" :autosize="{ minRows: 2, maxRows: 10 }" class="bm-review-fix-brief" />
          <div v-if="gate" class="bm-review-fix-kind">
            <el-radio-group v-model="edits[finding.id]!.kind" size="small">
              <el-radio-button v-for="kind in GateFixKinds" :key="kind" :value="kind">{{ kind === 'person' ? 'a person does it' : 'an issue' }}</el-radio-button>
            </el-radio-group>
            <el-input v-if="edits[finding.id]!.kind !== 'person'" v-model="edits[finding.id]!.repo" size="small" class="bm-review-fix-repo" placeholder="owner/repository" />
          </div>
          <div class="bm-review-actions">
            <el-button size="small" type="primary" :loading="busy" class="bm-review-accept" @click="accept(finding)">{{ gate ? (edits[finding.id]!.kind === 'person' ? 'Accept as a person\'s step' : 'Accept as an issue') : 'Accept as a fix node' }}</el-button>
            <el-button size="small" :disabled="busy" class="bm-review-reject" @click="reject(finding)">Reject…</el-button>
          </div>
        </div>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-review-summary,
.bm-review-who {
  margin: 0 0 8px;
  color: var(--stoat-neutral-400);
}

.bm-review-nothing {
  display: flex;
  align-items: center;
  gap: 12px;
}

.bm-review-finding {
  margin: 10px 0;
  padding: 8px 10px;
  border: 1px solid var(--stoat-neutral-800);
  border-left: 3px solid var(--bm-state-retrying);
  border-radius: 4px;
}

.bm-review-finding[data-decision='accepted'] {
  border-left-color: var(--bm-state-passed);
}

.bm-review-finding[data-decision='rejected'] {
  border-left-color: var(--stoat-neutral-600);
  opacity: 0.75;
}

.bm-review-finding-head {
  display: flex;
  align-items: baseline;
  gap: 8px;
  margin-bottom: 6px;
}

.bm-review-finding-id,
.bm-review-finding-severity,
.bm-review-finding-cause,
.bm-review-evidence,
.bm-review-decided {
  font-size: 12px;
  color: var(--stoat-neutral-500);
}

.bm-review-edit {
  display: grid;
  gap: 6px;
}

.bm-review-evidence {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 12px;
  margin-bottom: 6px;
}

.bm-review-failing {
  flex-basis: 100%;
  margin: 0;
  padding-left: 18px;
}

.bm-review-fix-kind {
  display: flex;
  align-items: center;
  gap: 8px;
}

.bm-review-actions {
  display: flex;
  gap: 8px;
}
</style>
