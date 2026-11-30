<script setup lang="ts">
import { computed, ref } from 'vue'
import { highlightYaml } from '@/lib/yamlHighlight'

/**
 * A read-only YAML document with copy and download (stoat#65). The document is tokenized and
 * rendered as spans — never injected as HTML — so it can show anything the server sends.
 */
const props = defineProps<{ yaml: string; fileName: string }>()

const lines = computed(() => highlightYaml(props.yaml))

const copied = ref(false)
let copiedTimer: ReturnType<typeof setTimeout> | null = null

async function copy(): Promise<void> {
  await navigator.clipboard.writeText(props.yaml)
  copied.value = true
  if (copiedTimer !== null) clearTimeout(copiedTimer)
  copiedTimer = setTimeout(() => (copied.value = false), 2000)
}

function download(): void {
  const url = URL.createObjectURL(new Blob([props.yaml], { type: 'application/yaml' }))
  const link = document.createElement('a')
  link.href = url
  link.download = props.fileName
  link.click()
  URL.revokeObjectURL(url)
}
</script>

<template>
  <div class="bm-yaml">
    <div class="bm-yaml-actions">
      <el-button size="small" @click="copy">{{ copied ? 'Copied' : 'Copy' }}</el-button>
      <el-button size="small" @click="download">Download {{ fileName }}</el-button>
    </div>
    <pre class="bm-yaml-body"><code><span v-for="(line, index) in lines" :key="index" class="bm-yaml-line"><span class="bm-yaml-gutter">{{ index + 1 }}</span><span v-for="(token, t) in line" :key="t" :class="`bm-yaml-${token.kind}`">{{ token.text }}</span>
</span></code></pre>
  </div>
</template>

<style scoped>
.bm-yaml {
  border: 1px solid var(--stoat-neutral-800);
  border-radius: 8px;
  background: var(--stoat-surface-soft);
}

.bm-yaml-actions {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
  padding: 8px 12px;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-yaml-body {
  margin: 0;
  padding: 12px 0;
  overflow-x: auto;
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: 13px;
  line-height: 1.55;
  color: var(--stoat-neutral-300);
}

.bm-yaml-gutter {
  display: inline-block;
  width: 3.5em;
  padding-right: 1em;
  text-align: right;
  color: var(--stoat-neutral-700);
  user-select: none;
}

.bm-yaml-key {
  color: var(--stoat-accent-300);
}

.bm-yaml-punct {
  color: var(--stoat-neutral-600);
}

.bm-yaml-string {
  color: var(--stoat-coat);
}

.bm-yaml-number,
.bm-yaml-literal {
  color: var(--bm-state-retrying);
}

.bm-yaml-comment {
  color: var(--stoat-neutral-600);
  font-style: italic;
}
</style>
