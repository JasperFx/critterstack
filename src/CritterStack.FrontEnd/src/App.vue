<script setup lang="ts">
import IndicatorTip from '@/components/IndicatorTip.vue'
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useSignalR } from '@/composables/useSignalR'
import { useConnectionStore } from '@/stores/connection-store'
import { pageDocs } from '@/lib/docs'
import AboutDialog from '@/components/AboutDialog.vue'
import ThemeToggle from '@/components/ThemeToggle.vue'
import VoiceToggle from '@/components/VoiceToggle.vue'
import ActorName from '@/components/ActorName.vue'
import NeedsHumanAlert from '@/components/NeedsHumanAlert.vue'
import AgentChat from '@/components/AgentChat.vue'
import { useChatStore } from '@/stores/chat-store'
import { useMemoriesStore } from '@/stores/memories-store'
import { loadRepoIcons } from '@/lib/repoIcons'

const connectionStore = useConnectionStore()
const route = useRoute()
const { connect } = useSignalR()
// One chat for the whole app, opened from the alert, the ready board's strip or a card's question.
const chat = useChatStore()
// The Memories tab shows once the store holds a memory (critterstack#57); /memories stays routable.
const memories = useMemoriesStore()

const showAbout = ref(false)
// The topbar's Docs link: the guide the current page is about (CritterWatch's docsLink, used everywhere).
const docs = computed(() => pageDocs(route.path))

onMounted(() => {
  void connect()
  void memories.checkAny()
  // Repository icons: a cue beside a repository's name wherever it is shown. Refreshed now and then, since the server finds them in the background.
  void loadRepoIcons()
  setInterval(() => void loadRepoIcons(), 10 * 60 * 1000)
})

const onPlans = computed(() => route.path.startsWith('/plans'))
const onAgents = computed(() => route.path.startsWith('/agents'))
const onEventModel = computed(() => route.path.startsWith('/event-model'))
const onMemories = computed(() => route.path.startsWith('/memories'))
const onRepositories = computed(() => route.path.startsWith('/repositories'))
const onTimeline = computed(() => route.path.startsWith('/timeline'))
const onBoard = computed(
  () =>
    !onPlans.value && !onAgents.value && !onEventModel.value && !onMemories.value && !onRepositories.value && !onTimeline.value,
)

/** The live connection's dot (critterstack#68): whether the page hears the server's pushes. */
function connectionTip(status: string): string {
  return status === 'connected'
    ? 'Connected: the page hears the server\'s pushes live'
    : status === 'connecting' || status === 'reconnecting'
      ? `${status}: the page will catch up when it is back`
      : `${status}: no live updates; the page polls what it can`
}
</script>

<template>
  <div class="bm-app">
    <header class="bm-topbar">
      <div class="bm-brand">
        <img src="/jasperfx-avatar.png" alt="" class="bm-brand-mark" />
        <span class="bm-brand-word">critterstack</span>
      </div>
      <nav class="bm-tabs">
        <router-link to="/" class="bm-tab" :class="{ 'is-active': onBoard }">Ready</router-link>
        <router-link to="/plans" class="bm-tab" :class="{ 'is-active': onPlans }">Plans</router-link>
        <router-link to="/agents" class="bm-tab" :class="{ 'is-active': onAgents }">Agents</router-link>
        <router-link to="/timeline" class="bm-tab" :class="{ 'is-active': onTimeline }">Timeline</router-link>
        <router-link to="/repositories" class="bm-tab" :class="{ 'is-active': onRepositories }">Repositories</router-link>
        <!-- The run console's pages are Bobcat.Ui's own SPA on this origin: a page load, not a route. -->
        <a href="/runs" class="bm-tab" data-testid="runs-tab">Runs</a>
        <router-link v-if="memories.any || onMemories" to="/memories" class="bm-tab" :class="{ 'is-active': onMemories }" data-testid="memories-tab">Memories</router-link>
        <router-link to="/event-model" class="bm-tab" :class="{ 'is-active': onEventModel }">Event Model</router-link>
      </nav>
      <!-- what waits on a person, reachable from every page. -->
      <NeedsHumanAlert class="bm-topbar-alert" />
      <ActorName />
      <a :href="docs.href" target="_blank" rel="noopener" class="bm-topbar-docs" :title="`Docs: ${docs.title}`" data-testid="page-docs">Docs ↗</a>
      <VoiceToggle />
      <ThemeToggle />
      <button type="button" class="bm-about-trigger" title="About critterstack" aria-label="About critterstack" data-testid="about-trigger" @click="showAbout = true">ⓘ</button>
      <!-- below 1280px the word gives way to its dot, and the tooltip keeps it. -->
      <IndicatorTip :tip="connectionTip(connectionStore.status)" placement="bottom">
        <div class="bm-connection" :data-status="connectionStore.status" data-testid="connection">
          <span class="bm-connection-dot" aria-hidden="true"></span>
          <span class="bm-connection-word">{{ connectionStore.status }}</span>
        </div>
      </IndicatorTip>
    </header>
    <main class="bm-main">
      <router-view />
    </main>
    <AboutDialog :open="showAbout" @close="showAbout = false" />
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
  /* A light plate under the avatar on the dark ground (critterstack#73); nothing on the light one. */
  border-radius: 4px;
  background: var(--cs-mark-plate);
}

/* The wordmark is the coat, not the accent — the accent is a line, not a flood. */
.bm-brand-word {
  font-size: 15px;
  font-weight: 500;
  letter-spacing: -0.02em;
  color: var(--cs-coat);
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
.bm-about-trigger:hover {
  color: var(--cs-coat);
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
  color: var(--cs-coat);
  background: var(--bm-menu-hover);
}

/* Active is accent text over an accent underline — a line, on brand. */
.bm-tab.is-active {
  color: var(--bm-menu-active-text);
  box-shadow: inset 0 -2px 0 var(--cs-accent);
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
 * At a 1,024px window the bar wanted 1,224px once the machine controls joined it (#236), so Docs, ⓘ and the connection
 * spilled past the edge. Below 1280px the tabs and gaps tighten and the connection is its dot; the ⚑ and the machine's count never go.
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
