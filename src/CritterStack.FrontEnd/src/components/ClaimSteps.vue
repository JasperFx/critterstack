<script setup lang="ts">
import { verdictTip } from '@/lib/indicatorTips'
import IndicatorTip from '@/components/IndicatorTip.vue'
import { verdictWords } from '@/lib/runVerdict'
import { computed } from 'vue'
import type { ClaimStepView } from '@/lib/claimSteps'

/**
 * — the steps an agent declared on a node it holds, shown as what is and is not complete.
 *
 * Two kinds of claim sit side by side here and must never be mistaken for each other: the STATE is
 * the agent's word, and the EVIDENCE badge is something observable (a run carrying the step's
 * BOBCAT_RUN_TAG). Neither one moves the node's status — that still comes from GitHub, the feeds and
 * the runs — so this is a progress indicator for a person, never a second definition of done.
 */

const props = defineProps<{ steps: ClaimStepView[]; compact?: boolean }>()

const GLYPHS: Record<string, string> = {
  done: '✓',
  running: '⋯',
  failed: '✗',
  skipped: '–',
  pending: '○',
}

const done = computed(() => props.steps.filter((s) => s.state === 'done' || s.state === 'skipped').length)
</script>

<template>
  <div class="bm-steps" data-testid="claim-steps">
    <div class="bm-steps-summary" data-testid="steps-summary">
      {{ done }} of {{ steps.length }} step{{ steps.length === 1 ? '' : 's' }} done
      <span class="bm-muted">— the agent's own checklist</span>
    </div>
    <ol v-if="!compact || steps.some((s) => s.state !== 'done')" class="bm-steps-list">
      <li
        v-for="step in steps"
        :key="step.id"
        class="bm-step"
        :data-state="step.state"
        :data-step="step.id"
        data-testid="claim-step"
      >
        <IndicatorTip :tip="`${step.state}: the holder's word on this step, never a verdict`"><span class="bm-step-glyph">{{ GLYPHS[step.state] ?? '?' }}</span></IndicatorTip> <span class="bm-step-title">{{ step.title }}</span>
        <span v-if="step.gate" class="bm-step-tag" :title="`runs the ${step.gate} repository gate`">{{ step.gate }}</span>
        <span v-if="step.exitCode !== null" class="bm-step-tag" data-testid="step-exit">exit {{ step.exitCode }}</span>
        <!-- Observed, not asserted: a run carrying this step's tag. -->
        <IndicatorTip v-if="step.evidence" :tip="`Observed: the latest run tagged ${step.evidence.tag}. ${verdictTip(step.evidence.verdict)}`">
          <span
            class="bm-step-evidence"
            :data-verdict="step.evidence.verdict"
            data-testid="step-evidence"
          >run {{ step.evidence.verdict === 'none' ? 'not seen yet' : verdictWords(step.evidence.verdict) }}</span>
        </IndicatorTip>
        <IndicatorTip v-if="step.stalled" tip="Stalled: reported running and untouched for a claim's lease">
          <span class="bm-step-stalled" data-testid="step-stalled">stalled</span>
        </IndicatorTip>
        <div v-if="step.note && !compact" class="bm-step-note">{{ step.note }}</div>
      </li>
    </ol>
  </div>
</template>

<style scoped>
.bm-steps {
  margin: 4px 0 6px 18px;
  font-size: 12px;
}

.bm-steps-summary {
  color: var(--bm-menu-text);
}

.bm-steps-list {
  list-style: none;
  padding: 0;
  margin: 2px 0 0;
}

.bm-step-glyph {
  display: inline-block;
  width: 1em;
  text-align: center;
}

.bm-step[data-state='done'] .bm-step-glyph {
  color: var(--bm-state-passed);
}

.bm-step[data-state='running'] .bm-step-glyph {
  color: var(--bm-state-running);
}

.bm-step[data-state='failed'] {
  color: var(--bm-state-failed);
}

.bm-step[data-state='pending'],
.bm-step[data-state='skipped'] {
  color: var(--bm-menu-text);
}

.bm-step-tag {
  margin-left: 6px;
  padding: 0 5px;
  border-radius: 6px;
  border: 1px solid var(--bm-divider);
  font-size: 11px;
}

/* Observed evidence gets a solid badge; the agent's word is only ever the glyph and the text. */
.bm-step-evidence {
  margin-left: 6px;
  padding: 0 5px;
  border-radius: 6px;
  font-size: 11px;
  background: var(--bm-state-running-bg);
  color: var(--bm-state-running);
}

.bm-step-evidence[data-verdict='passed'] {
  background: var(--bm-state-passed-bg);
  color: var(--bm-state-passed);
}

.bm-step-evidence[data-verdict='failed'] {
  background: var(--bm-state-failed-bg);
  color: var(--bm-state-failed);
}

.bm-step-evidence[data-verdict='empty'] {
  background: var(--bm-state-retrying-bg);
  color: var(--bm-state-retrying);
}

.bm-step-evidence[data-verdict='none'] {
  background: transparent;
  color: var(--bm-menu-text);
  border: 1px dashed var(--bm-divider);
}

.bm-step-stalled {
  margin-left: 6px;
  font-size: 11px;
  color: var(--bm-state-retrying);
}

.bm-step-note {
  margin-left: 1.5em;
  color: var(--bm-menu-text);
}
</style>
