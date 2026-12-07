<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { applyTheme, nextTheme, pageRoot, readTheme, saveTheme, systemMedia, THEME_ICONS, THEME_LABELS, themeTitle, type MediaLike, type ThemeChoice } from '@/lib/theme'

/**
 * Light, Dark or System, beside ⓘ in the top bar (critterstack#73). One control that steps through the three, remembered in this
 * browser. System follows the computer's setting, and moves when it does. The run console's bar has the same control, on the same key.
 */
const choice = ref<ThemeChoice>(readTheme())
const prefersDark = ref(false)

let media: MediaLike | null = null
function follow(): void {
  prefersDark.value = media?.matches ?? false
  const root = pageRoot()
  if (root) applyTheme(root, choice.value, prefersDark.value)
}

onMounted(() => {
  media = systemMedia()
  media?.addEventListener?.('change', follow)
  follow()
})
onUnmounted(() => media?.removeEventListener?.('change', follow))

function step(): void {
  choice.value = nextTheme(choice.value)
  saveTheme(choice.value)
  follow()
}
</script>

<template>
  <button
    type="button"
    class="bm-theme-toggle"
    data-testid="theme-toggle"
    :data-theme-choice="choice"
    :title="themeTitle(choice, prefersDark)"
    :aria-label="themeTitle(choice, prefersDark)"
    @click="step"
  >
    {{ THEME_ICONS[choice] }}<span class="bm-theme-word">{{ THEME_LABELS[choice] }}</span>
  </button>
</template>

<style scoped>
.bm-theme-toggle {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  border: 1px solid var(--cs-neutral-800);
  border-radius: 4px;
  background: var(--cs-surface);
  color: var(--cs-neutral-300);
  font: inherit;
  font-size: 12px;
  padding: 1px 6px;
  cursor: pointer;
}

.bm-theme-toggle:hover {
  border-color: var(--cs-accent-600);
  color: var(--cs-accent-300);
}

@media (max-width: 1279px) {
  .bm-theme-word {
    display: none;
  }
}
</style>
