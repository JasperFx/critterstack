<script setup lang="ts">
/**
 * A repository's own icon beside its name, a cue to tell repositories apart at a glance. Draws nothing for a
 * repository without one, and nothing when the image fails, so a name never sits beside a broken image.
 */
import { computed, ref, watch } from 'vue'
import { repoIconUrl, repoIcons } from '@/lib/repoIcons'

const props = withDefaults(defineProps<{ repository: string | null | undefined; size?: number }>(), { size: 14 })

const url = computed(() => repoIconUrl(repoIcons.value, props.repository))
const failed = ref(false)
watch(url, () => { failed.value = false })
</script>

<template>
  <img
    v-if="url && !failed"
    class="bm-repo-icon"
    data-test="repo-icon"
    :src="url"
    alt=""
    aria-hidden="true"
    :width="size"
    :height="size"
    @error="failed = true"
  />
</template>

<style scoped>
.bm-repo-icon {
  display: inline-block;
  flex-shrink: 0;
  vertical-align: -2px;
  object-fit: contain;
  border-radius: 2px;
  margin-right: 4px;
  /* A repository's favicon is drawn for a light ground: on the dark one it sits on a light plate (critterstack#73). */
  background: var(--cs-mark-plate);
}
</style>
