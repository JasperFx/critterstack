<script setup lang="ts">
/** About critterstack: the version, and where the docs and the release notes are. */
import { ref, watch } from 'vue'
import { loadAbout, type AboutStatus } from '@/lib/about'

const props = defineProps<{ open: boolean }>()
const emit = defineEmits<{ close: [] }>()

const about = ref<AboutStatus | null>(null)
const loading = ref(false)

watch(
  () => props.open,
  async (open) => {
    if (!open) return
    loading.value = true
    about.value = await loadAbout()
    loading.value = false
  },
  { immediate: true },
)
</script>

<template>
  <el-dialog :model-value="open" title="About critterstack" width="520px" data-testid="about-dialog" @close="emit('close')">
    <p v-if="loading && !about" class="bm-about-muted">Asking the server…</p>
    <p v-else-if="!about" class="bm-about-muted" data-testid="about-unavailable">This server does not say (it predates the About dialog).</p>
    <template v-else>
      <el-descriptions :column="1" border size="small">
        <el-descriptions-item label="Version"><span data-testid="about-version">{{ about.version }}</span></el-descriptions-item>
      </el-descriptions>

      <ul class="bm-about-links">
        <li><a :href="about.docs" target="_blank" rel="noopener noreferrer" data-testid="about-docs">Documentation</a></li>
        <li><a :href="about.releaseNotes" target="_blank" rel="noopener noreferrer" data-testid="about-release-notes">Release notes</a></li>
      </ul>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-about-muted {
  color: var(--stoat-neutral-400);
}

.bm-about-links {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 18px;
  margin: 14px 0 0;
  padding: 0;
  list-style: none;
  font-size: 13px;
}
</style>
