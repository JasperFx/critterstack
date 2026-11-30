<script setup lang="ts">
import { computed } from 'vue'
import { failingHref, failureWords } from '@/lib/gateSteps'
import type { FailingTest, GateFailureKind } from '@/stores/plans-store'

/**
 * A red gate step's (or a gate with no steps') kind of failure and every failing test, in the zoom view (stoat#269). Each test links
 * the `failing_spec` read of it, its specification page in the run it failed in. A test whose run carried no message (a supervised
 * suite's, until JasperFx/bobcat#825) is its name alone. Description only: nothing here decided the step.
 */
const props = defineProps<{ failure?: GateFailureKind | null; failedTests?: number | null; failing?: FailingTest[] | null }>()

const words = computed(() => failureWords({ failure: props.failure ?? null, failedTests: props.failedTests ?? null }))
const tests = computed(() => props.failing ?? [])
const unnamed = computed(() => Math.max(0, (props.failedTests ?? tests.value.length) - tests.value.length))
</script>

<template>
  <div v-if="words" class="bm-failing" :class="`is-failure-${failure}`" data-test="gate-failure">
    <div class="bm-failing-kind" data-test="failure-kind">{{ words }}</div>
    <ul v-if="tests.length" class="bm-failing-tests">
      <li v-for="test in tests" :key="`${test.runId}/${test.uid}`" data-test="failing-test">
        <a :href="failingHref(test)" target="_blank" rel="noopener" :title="`failing_spec runId=${test.runId} uid=${test.uid}`">{{ test.name }}</a>
        <span v-if="test.message" class="bm-failing-message">: {{ test.message }}</span>
      </li>
    </ul>
    <div v-if="tests.length && unnamed > 0" class="bm-failing-more" data-test="failing-more">and {{ unnamed }} more</div>
  </div>
</template>

<style scoped>
.bm-failing {
  margin: 4px 0;
  font-size: 12px;
}

.bm-failing-kind {
  color: var(--bm-state-failed);
  font-weight: 600;
}

.bm-failing.is-failure-build .bm-failing-kind {
  padding: 0 4px;
  display: inline-block;
  border-radius: 3px;
  background: repeating-linear-gradient(
    135deg,
    transparent 0 3px,
    color-mix(in srgb, var(--bm-state-failed) 22%, transparent) 3px 5px
  );
}

.bm-failing-tests {
  margin: 2px 0 0;
  padding-left: 18px;
}

.bm-failing-tests li {
  word-break: break-word;
}

.bm-failing-message,
.bm-failing-more {
  color: var(--stoat-neutral-400);
}
</style>
