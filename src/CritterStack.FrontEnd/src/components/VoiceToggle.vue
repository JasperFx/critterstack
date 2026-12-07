<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { currentActor } from '@/lib/actor'
import { BrowserVoice, canSpeak } from '@/lib/browserVoice'
import { loadVoice, MUTE_MINUTES, muteVoice, setVoiceEvents, turnVoice, unmuteVoice, VOICE_EVENT_KINDS, voiceIcon, voiceTitle, type VoiceStatus } from '@/lib/voice'

/**
 * Spoken updates in the top bar (critterstack#53, #54): on or off, "mute for an hour" while on, which supervisor events are said with no agent
 * asking, and speaking in this browser in place of the machine. A person's controls at this machine; the server refuses them to anything else.
 * Reads the server's state every minute, since a person may switch it from the command line too.
 */
const status = ref<VoiceStatus | null>(null)
const here = ref<BrowserVoice | null>(null)
const browserCanSpeak = canSpeak()

async function refresh(): Promise<void> {
  status.value = (await loadVoice()) ?? status.value
}

async function toggle(): Promise<void> {
  status.value = (await turnVoice(!status.value?.on, currentActor())) ?? status.value
}

async function mute(): Promise<void> {
  status.value = (status.value?.mutedUntil ? await unmuteVoice(currentActor()) : await muteVoice(MUTE_MINUTES, currentActor())) ?? status.value
}

async function sayEvent(kind: string, on: boolean): Promise<void> {
  const kinds = new Set(status.value?.events ?? [])
  if (on) kinds.add(kind)
  else kinds.delete(kind)
  status.value = (await setVoiceEvents(VOICE_EVENT_KINDS.map((x) => x.kind).filter((x) => kinds.has(x)), currentActor())) ?? status.value
}

/** The click is the browser's permission to speak, once per page load. */
async function speakHere(): Promise<void> {
  if (here.value) {
    await here.value.stop()
    here.value = null
  } else {
    here.value = new BrowserVoice()
    await here.value.start((status.value?.voices?.length ?? 0) > 0)
  }
  await refresh()
}

let timer: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  void refresh()
  timer = setInterval(() => void refresh(), 60_000)
})
onUnmounted(() => {
  if (timer !== null) clearInterval(timer)
  void here.value?.stop()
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
    <template v-if="status?.on">
      <button
        type="button"
        class="bm-voice-mute"
        data-testid="voice-mute"
        :title="status.mutedUntil ? 'Unmute spoken updates' : 'Mute spoken updates for an hour'"
        @click="mute"
      >{{ status.mutedUntil ? 'unmute' : 'mute 1h' }}</button>
      <details class="bm-voice-more" data-testid="voice-more">
        <summary title="What is said, and where">▾</summary>
        <div class="bm-voice-menu">
          <p>Also say, with no agent asking:</p>
          <label v-for="item in VOICE_EVENT_KINDS" :key="item.kind" :data-testid="`voice-event-${item.kind}`">
            <input type="checkbox" :checked="status.events?.includes(item.kind)" @change="sayEvent(item.kind, ($event.target as unknown as { checked: boolean }).checked)" />
            {{ item.label }}
          </label>
          <button
            v-if="browserCanSpeak"
            type="button"
            class="bm-voice-here"
            data-testid="voice-here"
            :aria-pressed="here ? 'true' : 'false'"
            :title="here ? 'Give the voice back to this machine' : 'Speak in this browser while this page is open, in place of the machine'"
            @click="speakHere"
          >{{ here ? 'speaking in this browser ✓' : 'speak in this browser' }}</button>
          <p v-if="status.quietHours" class="bm-voice-quiet">quiet hours {{ status.quietHours }}</p>
        </div>
      </details>
    </template>
  </span>
</template>

<style scoped>
.bm-voice {
  position: relative;
  display: inline-flex;
  align-items: center;
  gap: 2px;
}

.bm-voice-toggle,
.bm-voice-mute,
.bm-voice-here {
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
.bm-voice-mute:hover,
.bm-voice-here:hover {
  border-color: var(--cs-accent-600);
  color: var(--cs-accent-300);
}

.bm-voice-more summary {
  cursor: pointer;
  font-size: 12px;
  color: var(--cs-neutral-400);
  list-style: none;
  padding: 0 4px;
}

.bm-voice-menu {
  position: absolute;
  right: 0;
  top: 24px;
  z-index: 20;
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 240px;
  padding: 8px 10px;
  border: 1px solid var(--cs-neutral-800);
  border-radius: 4px;
  background: var(--cs-surface);
  box-shadow: var(--cs-shadow-overlay);
  font-size: 12px;
  color: var(--cs-neutral-200);
}

.bm-voice-menu p {
  margin: 0;
  color: var(--cs-neutral-400);
}
</style>
