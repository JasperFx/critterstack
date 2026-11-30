<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useSignalR } from '@/composables/useSignalR'
import { useConnectionStore } from '@/stores/connection-store'
import { pageDocs } from '@/lib/docs'
import AboutDialog from '@/components/AboutDialog.vue'
import ActorName from '@/components/ActorName.vue'
import { bobcatUiHref } from '@/lib/bobcatUi'
import NeedsHumanAlert from '@/components/NeedsHumanAlert.vue'
import MachineControls from '@/components/MachineControls.vue'
import AgentChat from '@/components/AgentChat.vue'
import { useChatStore } from '@/stores/chat-store'
import ShortcutsOverlay from '@/components/ShortcutsOverlay.vue'
import { shortcutHelpOpen, useShortcuts } from '@/composables/useShortcuts'
import { withKey } from '@/lib/keyboard'
import { loadRepoIcons } from '@/lib/repoIcons'

const connectionStore = useConnectionStore()
const route = useRoute()
const { connect } = useSignalR()
// stoat#141: one chat for the whole app, opened from the alert, the ready board's strip or a runner's question.
const chat = useChatStore()

const showAbout = ref(false)
// The topbar's Docs link: the guide the current page is about (CritterWatch's docsLink, used everywhere).
const docs = computed(() => pageDocs(route.path))

onMounted(() => {
  void connect()
  // Repository icons: a cue beside a repository's name wherever it is shown. Refreshed now and then, since the server finds them in the background.
  void loadRepoIcons()
  setInterval(() => void loadRepoIcons(), 10 * 60 * 1000)
})

// stoat#254: the keys every page has. `?` lists them all; `g` then a letter goes to a page (GitHub's and Gmail's idiom).
const router = useRouter()
useShortcuts({
  help: () => { shortcutHelpOpen.value = !shortcutHelpOpen.value },
  'go.board': () => router.push('/'),
  'go.plans': () => router.push('/plans'),
  'go.agents': () => router.push('/agents'),
  'go.repositories': () => router.push('/repositories'),
  'go.memories': () => router.push('/memories'),
  'go.event-model': () => router.push('/event-model'),
})
const shortcutsTitle = withKey('Keyboard shortcuts', 'help')

const onPlans = computed(() => route.path.startsWith('/plans'))
const onAgents = computed(() => route.path.startsWith('/agents'))
const onRuns = computed(() => route.path.startsWith('/runs'))
const onEventModel = computed(() => route.path.startsWith('/event-model'))
const onMemories = computed(() => route.path.startsWith('/memories'))
const onRepositories = computed(() => route.path.startsWith('/repositories'))
const onBoard = computed(
  () =>
    !onPlans.value && !onAgents.value && !onRuns.value && !onEventModel.value && !onMemories.value && !onRepositories.value,
)
</script>

<template>
  <div class="bm-app">
    <header class="bm-topbar">
      <div class="bm-brand">
        <img src="/mark.svg" alt="" class="bm-brand-mark" />
        <span class="bm-brand-word">Stoat</span>
      </div>
      <nav class="bm-tabs">
        <router-link to="/" class="bm-tab" :class="{ 'is-active': onBoard }">Ready</router-link>
        <router-link to="/plans" class="bm-tab" :class="{ 'is-active': onPlans }">Plans</router-link>
        <router-link to="/agents" class="bm-tab" :class="{ 'is-active': onAgents }">Agents</router-link>
        <router-link to="/repositories" class="bm-tab" :class="{ 'is-active': onRepositories }">Repositories</router-link>
        <!-- The run board is `bobcat ui`'s (stoat#128). -->
        <a :href="bobcatUiHref('/runs')" target="_blank" rel="noopener" class="bm-tab" :class="{ 'is-active': onRuns }">Runs ↗</a>
        <router-link to="/memories" class="bm-tab" :class="{ 'is-active': onMemories }">Memories</router-link>
        <router-link to="/event-model" class="bm-tab" :class="{ 'is-active': onEventModel }">Event Model</router-link>
      </nav>
      <!-- stoat#141: what waits on a person, reachable from every page. -->
      <!-- stoat#236: the machine (agents running now, its hold and session limit), not any one plan's. -->
      <MachineControls class="bm-topbar-machine" />
      <NeedsHumanAlert class="bm-topbar-alert" />
      <ActorName />
      <a :href="docs.href" target="_blank" rel="noopener" class="bm-topbar-docs" :title="`Docs: ${docs.title}`" data-testid="page-docs">Docs ↗</a>
      <button type="button" class="bm-about-trigger bm-keys-trigger" :title="shortcutsTitle" aria-label="Keyboard shortcuts" data-testid="shortcuts-trigger" @click="shortcutHelpOpen = true">⌨</button>
      <button type="button" class="bm-about-trigger" title="About Stoat" aria-label="About Stoat" data-testid="about-trigger" @click="showAbout = true">ⓘ</button>
      <!-- stoat#239: below 1280px the word gives way to its dot, and the tooltip keeps it. -->
      <div class="bm-connection" :data-status="connectionStore.status" :title="connectionStore.status" data-testid="connection">
        <span class="bm-connection-dot" aria-hidden="true"></span>
        <span class="bm-connection-word">{{ connectionStore.status }}</span>
      </div>
    </header>
    <main class="bm-main">
      <router-view />
    </main>
    <AboutDialog :open="showAbout" @close="showAbout = false" />
    <ShortcutsOverlay :open="shortcutHelpOpen" @close="shortcutHelpOpen = false" />
    <AgentChat
      v-if="chat.target"
      :plan="chat.target.plan"
      :node="chat.target.node"
      :open="!!chat.target"
      @close="chat.close()"
    />
  </div>
</template>

<style scoped>
.bm-app {
  min-height: 100vh;
  display: flex;
  flex-direction: column;
}

.bm-topbar {
  display: flex;
  align-items: stretch;
  gap: 16px;
  height: 52px;
  padding: 0 20px;
  border-bottom: 1px solid var(--bm-divider);
}

.bm-brand {
  display: flex;
  align-items: center;
  gap: 10px;
}

.bm-brand-mark {
  width: 22px;
  height: 22px;
}

/* The wordmark is the coat, not the accent — the accent is a line, not a flood. */
.bm-brand-word {
  font-size: 15px;
  font-weight: 500;
  letter-spacing: -0.02em;
  color: var(--stoat-coat);
}

.bm-topbar-docs,
.bm-about-trigger {
  align-self: center;
  white-space: nowrap;
  font-size: 13px;
  color: var(--bm-menu-text);
  text-decoration: none;
  background: none;
  border: 0;
  cursor: pointer;
}

.bm-topbar-docs:hover,
.bm-keys-trigger {
  /* ⌨ is drawn a third the size of ⓘ in the system fonts; at 13px it read as a dash. */
  font-size: 22px;
  line-height: 1;
}

.bm-about-trigger:hover {
  color: var(--stoat-coat);
}

.bm-tabs {
  display: flex;
  align-items: stretch;
}

.bm-tab {
  display: inline-flex;
  align-items: center;
  padding: 0 12px;
  white-space: nowrap;
  font-size: 13px;
  color: var(--bm-menu-text);
  text-decoration: none;
}

.bm-tab:hover {
  color: var(--stoat-coat);
  background: var(--bm-menu-hover);
}

/* Active is accent text over an accent underline — a line, on brand. */
.bm-tab.is-active {
  color: var(--bm-menu-active-text);
  box-shadow: inset 0 -2px 0 var(--stoat-accent);
}

.bm-topbar-alert {
  margin-left: auto;
}

.bm-connection {
  display: flex;
  align-items: center;
  gap: 6px;
  margin-left: 0;
  align-self: center;
  white-space: nowrap;
  font-size: 12px;
  color: var(--bm-menu-text);
}

.bm-connection-dot {
  display: none;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: currentColor;
}

/*
 * stoat#239: at a 1,024px window the bar wanted 1,224px once the machine controls joined it (#236), so Docs, ⓘ and the connection
 * spilled past the edge. Below 1280px the tabs and gaps tighten and the connection is its dot; the ⚑ and the machine hold never go.
 */
@media (max-width: 1279px) {
  .bm-topbar {
    gap: 10px;
    padding: 0 12px;
  }

  .bm-tab {
    padding: 0 7px;
  }

  .bm-connection-dot {
    display: inline-block;
  }

  .bm-connection-word {
    display: none;
  }
}

.bm-connection[data-status='connected'] {
  color: var(--bm-state-passed);
}

.bm-connection[data-status='disconnected'],
.bm-connection[data-status='error'] {
  color: var(--bm-state-failed);
}

.bm-main {
  flex: 1;
  padding: 20px;
}
</style>
