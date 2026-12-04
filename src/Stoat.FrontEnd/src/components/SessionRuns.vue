<script setup lang="ts">
import { verdictTip } from '@/lib/indicatorTips'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { verdictWords } from '@/lib/runVerdict'
import GateProgressBar from '@/components/GateProgressBar.vue'
import { formatRelative } from '@/composables/time'
import { gateProgress, type LiveRunProgress } from '@/lib/gateProgress'
import { consoleHref } from '@/lib/runConsole'
import { useRunsStore } from '@/stores/runs-store'
import { computed } from 'vue'
import { foldRuns } from '@/lib/runFold'

/**
 * A session's Bobcat runs (critterstack#17), strongest link first, each saying how it was tied to the session: one Bobcat
 * stamped with the session (`CLAUDE_CODE_SESSION_ID`) is its own; one tagged for a node it holds speaks for its work; one from
 * its checkout is only inferred. A run in flight carries its live bar, from the runs store (SignalR) when the page has heard
 * of it, else the server's count. Each links to the run on the console, which is another page on this origin.
 */
export interface SessionRun {
  run: {
    runId: string; suite: string; branch: string | null; verdict: string; failed: number | null; startedAt: string | null; finishedAt: string | null
    /** The target framework it ran, when its unit tag or command says (critterstack#50): what tells two runs of one suite apart. */
    framework?: string | null
  }
  link: 'session' | 'claim' | 'inferred'
  progress?: LiveRunProgress | null
  tag?: string | null
  href?: string | null
}

const props = defineProps<{ runs: SessionRun[]; compact?: boolean; now?: number }>()

/** A suite that passed again and again is one line (critterstack#65); a running, red or empty run keeps its own. */
const lines = computed(() => foldRuns(props.runs, (x) => x.run))

const store = useRunsStore()

// A run this session started is the ordinary case and says nothing (critterstack#65); one tied to it some other way is worth noticing.
const LINK_WORDS: Record<string, string | null> = {
  session: null,
  claim: 'for a node it holds',
  inferred: 'inferred from its checkout',
}

function bar(entry: SessionRun) {
  return entry.run.verdict === 'running' ? gateProgress(store.runById(entry.run.runId), entry.progress ?? null) : null
}

function when(at: string | null | undefined): string {
  return formatRelative(at) ?? ''
}
</script>

<template>
  <div class="bm-session-runs" :class="{ 'is-compact': compact }">
    <div v-for="{ latest: entry, count } in lines" :key="entry.run.runId" class="bm-session-run" data-testid="session-run">
      <a :href="entry.href ?? consoleHref(`/runs/${entry.run.runId}`)" class="bm-agent-run" :data-verdict="entry.run.verdict">
        <IndicatorTip :tip="verdictTip(entry.run.verdict)">
          <span class="bm-agent-run-verdict">{{ count > 1 ? `last ${verdictWords(entry.run.verdict)}` : verdictWords(entry.run.verdict) }}</span>
        </IndicatorTip>
        <span class="bm-agent-run-suite">{{ entry.run.suite }}<span v-if="count > 1" class="bm-agent-run-count" data-testid="run-count"> ×{{ count }}</span></span>
        <span v-if="entry.run.framework" class="bm-agent-run-framework" data-testid="run-framework">{{ entry.run.framework }}</span>
        <span v-if="entry.tag" class="bm-agent-run-tag" :title="`BOBCAT_RUN_TAG ${entry.tag}`">{{ entry.tag }}</span>
        <span v-if="entry.run.failed" class="bm-agent-run-failed">{{ entry.run.failed }} failed</span>
        <span class="bm-agent-when">{{ when(entry.run.finishedAt ?? entry.run.startedAt) }}</span>
        <span v-if="LINK_WORDS[entry.link]" class="bm-agent-run-link" :data-link="entry.link">{{ LINK_WORDS[entry.link] }}</span>
      </a>
      <GateProgressBar v-if="bar(entry)" :progress="bar(entry)!" :now="now" />
    </div>
  </div>
</template>

<style scoped>
.bm-agent-run-framework {
  font-family: var(--el-font-family-mono, monospace);
  font-size: 11px;
  color: var(--stoat-neutral-400);
}

.bm-session-run + .bm-session-run {
  margin-top: 2px;
}

.bm-agent-run {
  display: flex;
  align-items: baseline;
  gap: 10px;
  padding: 3px 0;
  color: inherit;
  text-decoration: none;
  font-size: 13px;
}

.is-compact .bm-agent-run {
  font-size: 12px;
}

.bm-agent-run:hover .bm-agent-run-suite {
  color: var(--bm-link);
}

.bm-agent-run-verdict {
  width: 64px;
  flex: none;
  color: var(--stoat-neutral-400);
}

.bm-agent-run[data-verdict='passed'] .bm-agent-run-verdict {
  color: var(--bm-state-passed);
}

.bm-agent-run[data-verdict='failed'] .bm-agent-run-verdict,
.bm-agent-run[data-verdict='orphaned'] .bm-agent-run-verdict,
.bm-agent-run-failed {
  color: var(--bm-state-failed);
}

.bm-agent-run[data-verdict='empty'] .bm-agent-run-verdict {
  color: var(--bm-state-retrying);
}

.bm-agent-run[data-verdict='running'] .bm-agent-run-verdict {
  color: var(--bm-state-running);
}

.bm-agent-run-tag {
  font-family: var(--bm-font-mono, monospace);
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-agent-when {
  color: var(--stoat-neutral-500);
  font-size: 11px;
}

.bm-agent-run-link {
  margin-left: auto;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-agent-run-link[data-link='inferred'] {
  font-style: italic;
}
</style>
