<script setup lang="ts">
import RepoIcon from '@/components/RepoIcon.vue'
import { ref } from 'vue'
import type { PlanNeeds } from '@/stores/plans-store'
import { bandName } from '@/lib/planBands'

/**
 * One thing a plan needs. An item with a node jumps to its card; off the plan's page there is no card to jump to, so with
 * `plan` it goes to that plan's page with the node open. An item with no node keeps its command.
 */
defineProps<{ item: PlanNeeds['actions'][number]['items'][number]; plan?: string }>()
const emit = defineEmits<{ jump: [node: string] }>()

const copied = ref(false)

// Typed through globalThis rather than the DOM lib, so the vitest config (`lib: []`) can check what imports this.
type Clipboard = { writeText(text: string): Promise<void> }

async function copy(command: string): Promise<void> {
  const clipboard = (globalThis as { navigator?: { clipboard?: Clipboard } }).navigator?.clipboard
  if (!clipboard) return
  await clipboard.writeText(command)
  copied.value = true
  setTimeout(() => (copied.value = false), 2000)
}
</script>

<template>
  <li class="bm-need-line">
    <!-- Which repository, before the words: a 13-repository plan has three items called "Pack --version/--feed". -->
    <span v-if="item.repository" class="bm-need-repo" data-test="need-repo" :title="item.repository"><RepoIcon :repository="item.repository" :size="12" />{{ bandName(item.repository) }}</span>
    <router-link v-if="item.node && plan" data-test="need-link" :to="{ name: 'plan-node', params: { slug: plan, nodeId: item.node } }">{{ item.label }}</router-link>
    <button v-else-if="item.node" type="button" class="bm-need-jump" data-test="need-jump" :title="`Show '${item.node}' on the board`" @click="emit('jump', item.node)">{{ item.label }}</button>
    <a v-else-if="item.link" :href="item.link" target="_blank" rel="noopener">{{ item.label }} ↗</a>
    <span v-else>{{ item.label }}</span>
    <!-- A merge that should follow an upstream PR still open: the server's words, so the order is said where the merge is offered. -->
    <span v-if="item.after" class="bm-need-after" data-test="need-after">{{ item.after }}</span>
    <span v-if="item.holds" class="bm-need-holds" data-test="need-holds" :title="`${item.holds} steps wait on it`">unblocks {{ item.holds }} step{{ item.holds === 1 ? '' : 's' }}</span>
    <a v-if="item.node && item.link" data-test="need-pr" :href="item.link" target="_blank" rel="noopener" title="Open the pull request">PR ↗</a>
    <!-- A command always on its own line under its label: wrapping only when it did not fit left some repositories on one
         line and others on two, and the eye could not tell which label a command belonged to. -->
    <span v-if="item.command" class="bm-need-command">
      <code>{{ item.command }}</code>
      <button type="button" data-test="need-copy" @click="copy(item.command)">{{ copied ? 'copied' : 'copy' }}</button>
    </span>
  </li>
</template>

<style scoped>
.bm-need-line {
  align-items: baseline;
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.bm-need-command {
  align-items: baseline;
  display: flex;
  flex-basis: 100%;
  gap: 6px;
  margin: 0 0 6px 12px;
}

.bm-need-after {
  color: var(--el-color-warning);
}

.bm-need-repo {
  flex-shrink: 0;
  padding: 0 6px;
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 999px;
  color: var(--stoat-neutral-400);
  font-size: 0.85em;
}

.bm-need-holds {
  font-size: 0.85em;
  opacity: 0.7;
}

.bm-need-line code {
  overflow-wrap: anywhere;
}

.bm-need-line a {
  color: var(--bm-link);
  text-decoration: none;
}

.bm-need-jump {
  background: none;
  border: none;
  color: var(--bm-link);
  cursor: pointer;
  font: inherit;
  padding: 0;
  text-align: left;
}

.bm-need-jump:hover,
.bm-need-line a:hover {
  text-decoration: underline;
}
</style>
