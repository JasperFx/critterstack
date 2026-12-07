<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { currentActor } from '@/lib/actor'
import { loadVoice, MUTE_MINUTES, muteVoice, turnVoice, unmuteVoice, voiceIcon, voiceTitle, type VoiceStatus } from '@/lib/voice'

/**
 * Spoken updates in the top bar (critterstack#53): on or off, and "mute for an hour" while on. A person's control at this machine; the
 * server refuses it to anything else. Reads the server's state every minute, since a person may switch it from the command line too.
 */
const status = ref<VoiceStatus | null>(null)

async function refresh(): Promise<void> {
  status.value = (await loadVoice()) ?? status.value
}

async function toggle(): Promise<void> {
  status.value = (await turnVoice(!status.value?.on, currentActor())) ?? status.value
}

async function mute(): Promise<void> {
  status.value = (status.value?.mutedUntil ? await unmuteVoice(currentActor()) : await muteVoice(MUTE_MINUTES, currentActor())) ?? status.value
}

let timer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  void refresh()
  timer = setInterval(() => void refresh(), 60_000)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
})
</script>

<template>
  <span class="bm-voice" data-testid="voice">
    <button
      type="button"
      class="bm-voice-toggle"
      data-testid="voice-toggle"
      :data-on="status?.on ? 'true' : 'false'"
      :aria-pressed="status?.on ? 'true' : 'false'"
      :title="voiceTitle(status)"
      :aria-label="voiceTitle(status)"
      @click="toggle"
    >{{ voiceIcon(status) }}</button>
    <button
      v-if="status?.on"
      type="button"
      class="bm-voice-mute"
      data-testid="voice-mute"
      :title="status.mutedUntil ? 'Unmute spoken updates' : 'Mute spoken updates for an hour'"
      @click="mute"
    >{{ status.mutedUntil ? 'unmute' : 'mute 1h' }}</button>
  </span>
</template>

<style scoped>
.bm-voice {
  display: inline-flex;
  align-items: center;
  gap: 2px;
}

.bm-voice-toggle,
.bm-voice-mute {
  border: 1px solid var(--cs-neutral-800);
  border-radius: 4px;
  background: var(--cs-surface);
  color: var(--cs-neutral-300);
  font: inherit;
  font-size: 12px;
  padding: 1px 6px;
  cursor: pointer;
}

.bm-voice-toggle:hover,
.bm-voice-mute:hover {
  border-color: var(--cs-accent-600);
  color: var(--cs-accent-300);
}
</style>
