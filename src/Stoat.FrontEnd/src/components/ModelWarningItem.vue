<script setup lang="ts">
/**
 * One thing an Event Model tool could not decide (stoat#91): its code, what it said, the flag or line that settles it,
 * the evidence, and a person's dismissal. Dismissing asks why, since the next reader wants to know.
 */
import { ref } from 'vue'
import { ElMessage, ElMessageBox } from 'element-plus'
import { currentActor } from '@/lib/actor'
import { dismissWarning, evidenceLine, restoreWarning, toolLabel, type ModelWarningView } from '@/lib/modelWarnings'

const props = defineProps<{ view: ModelWarningView }>()
const emit = defineEmits<{ changed: [] }>()
const busy = ref(false)

async function dismiss(): Promise<void> {
  let reason: string
  try {
    const reply = await ElMessageBox.prompt(
      'It stays listed as dismissed while the tool still reports it, and comes back if it is fixed and then returns.',
      `Dismiss ${props.view.warning.code}?`,
      { confirmButtonText: 'Dismiss', cancelButtonText: 'Cancel', inputPlaceholder: 'Why it is fine (optional)' },
    )
    reason = (reply as { value: string }).value ?? ''
  } catch {
    return
  }
  busy.value = true
  const sent = await dismissWarning(props.view.warning.key, currentActor(), reason.trim() || null)
  busy.value = false
  if (!sent.ok) ElMessage.error(`Not dismissed: ${sent.reason}`)
  emit('changed')
}

async function restore(): Promise<void> {
  busy.value = true
  const sent = await restoreWarning(props.view.warning.key)
  busy.value = false
  if (!sent.ok) ElMessage.error(`Not restored: ${sent.reason}`)
  emit('changed')
}

async function copy(text: string): Promise<void> {
  const clipboard = (globalThis as { navigator?: { clipboard?: { writeText(text: string): Promise<void> } } }).navigator?.clipboard
  try {
    if (!clipboard) throw new Error('no clipboard')
    await clipboard.writeText(text)
    ElMessage.success('Copied')
  } catch {
    ElMessage.error('Could not copy')
  }
}
</script>

<template>
  <div class="bm-mw" :class="{ 'is-dismissed': view.dismissed }" data-testid="model-warning" :data-code="view.warning.code">
    <div class="bm-mw-head">
      <el-tag size="small" :type="view.dismissed ? 'info' : 'warning'" class="bm-mw-code">{{ view.warning.code }}</el-tag>
      <span class="bm-mw-tool" :title="`${view.warning.kind} from ${toolLabel(view.warning.tool)}, reported ${new Date(view.reportedAt).toLocaleString()}`">
        {{ toolLabel(view.warning.tool) }}
      </span>
      <span class="bm-mw-spacer" />
      <el-button v-if="!view.dismissed" size="small" text :loading="busy" data-testid="dismiss-warning" @click="dismiss">dismiss</el-button>
      <el-button v-else size="small" text :loading="busy" data-testid="restore-warning" @click="restore">restore</el-button>
    </div>
    <p class="bm-mw-message">{{ view.warning.message }}</p>
    <div v-if="view.warning.fix" class="bm-mw-fix">
      <span class="bm-mw-label">fix:</span>
      <code>{{ view.warning.fix }}</code>
      <el-button size="small" text @click="copy(view.warning.fix!)">copy</el-button>
    </div>
    <div v-if="view.warning.path" class="bm-mw-path"><span class="bm-mw-label">in:</span> <code>{{ view.warning.path }}</code></div>
    <div v-if="evidenceLine(view.warning)" class="bm-mw-evidence">{{ evidenceLine(view.warning) }}</div>
    <div v-if="view.dismissed" class="bm-mw-dismissed" data-testid="dismissed-by">
      dismissed by {{ view.dismissed.by }}<template v-if="view.dismissed.reason">: {{ view.dismissed.reason }}</template>
    </div>
  </div>
</template>

<style scoped>
.bm-mw {
  border-left: 3px solid var(--bm-state-retrying);
  padding: 4px 0 4px 10px;
  margin-bottom: 12px;
  font-size: 13px;
}

.bm-mw.is-dismissed {
  border-left-color: var(--stoat-neutral-600);
}

.bm-mw.is-dismissed .bm-mw-message {
  opacity: 0.7;
}

.bm-mw-head {
  display: flex;
  align-items: center;
  gap: 8px;
}

.bm-mw-tool {
  font-size: 12px;
  opacity: 0.7;
}

.bm-mw-spacer {
  flex: 1;
}

.bm-mw-message {
  margin: 4px 0;
}

.bm-mw-fix,
.bm-mw-path,
.bm-mw-evidence,
.bm-mw-dismissed {
  font-size: 12px;
  margin-top: 2px;
}

.bm-mw-label {
  opacity: 0.7;
}

.bm-mw-evidence,
.bm-mw-dismissed {
  opacity: 0.75;
}
</style>
