<script setup lang="ts">
import { computed } from 'vue'
import { EVENT_MODEL_PALETTE } from '@jasperfx/event-model-vue'
import { cardKindOf, readAloud, stepsOf, type SpecificationBody } from '@/lib/specificationBody'

/**
 * A specification as it is written, before or without a run: the given / when / then its body states
 * (jasperfx#1300). The Event Model's slice drill-down shows it for every bound specification that carries a body,
 * the board's examples and the generated specs alike; what a run observed is `SpecificationView`'s.
 */
const props = defineProps<{ body: SpecificationBody; rule?: string | null }>()

const steps = computed(() => readAloud(stepsOf(props.body)))
const status = computed(() => (props.body.status && props.body.status !== 'Normal' ? props.body.status : null))

function swatch(kind: ReturnType<typeof cardKindOf>): string | undefined {
  return kind ? EVENT_MODEL_PALETTE[kind] : undefined
}
</script>

<template>
  <div class="bm-preview" data-testid="spec-preview">
    <div v-if="status || rule" class="bm-preview-head">
      <el-tag v-if="status" size="small" type="info" data-testid="spec-preview-status">{{ status.toLowerCase() }}</el-tag>
      <span v-if="rule" class="bm-preview-rule" data-testid="spec-preview-rule">Rule: {{ rule }}</span>
    </div>
    <ol class="bm-preview-steps">
      <li
        v-for="(step, i) in steps"
        :key="i"
        class="bm-preview-step"
        :data-keyword="step.keyword"
        :data-kind="step.kind"
        data-testid="spec-preview-step"
      >
        <span class="bm-preview-keyword">{{ step.said }}</span>
        <span
          class="bm-preview-swatch"
          :class="{ 'is-empty': !cardKindOf(step) }"
          :style="{ background: swatch(cardKindOf(step)) }"
          :title="cardKindOf(step) ?? undefined"
        />
        <span class="bm-preview-text">{{ step.text }}</span>
      </li>
    </ol>
    <p v-if="steps.length === 0" class="bm-preview-empty" data-testid="spec-preview-empty">
      This specification states no steps the model can show.
    </p>
    <p v-if="body.note" class="bm-preview-note">{{ body.note }}</p>
  </div>
</template>

<style scoped>
.bm-preview {
  border-left: 3px solid var(--bm-divider);
  padding: 2px 0 2px 10px;
  margin: 4px 0 8px;
}

.bm-preview-head {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-bottom: 4px;
  font-size: 13px;
}

.bm-preview-rule {
  font-style: italic;
}

.bm-preview-steps {
  list-style: none;
  margin: 0;
  padding: 0;
  font-size: 13px;
  line-height: 1.6;
}

.bm-preview-step {
  display: flex;
  align-items: baseline;
  gap: 6px;
}

.bm-preview-keyword {
  flex: 0 0 44px;
  text-align: right;
  font-weight: 600;
  text-transform: capitalize;
}

.bm-preview-step[data-keyword='then'] .bm-preview-keyword {
  color: var(--bm-primary);
}

.bm-preview-swatch {
  flex: 0 0 10px;
  width: 10px;
  height: 10px;
  border-radius: 2px;
  border: 1px solid var(--cs-outline-soft);
  align-self: center;
}

.bm-preview-swatch.is-empty {
  border-color: transparent;
}

.bm-preview-text {
  word-break: break-word;
}

.bm-preview-empty,
.bm-preview-note {
  font-size: 12px;
  opacity: 0.75;
  margin: 4px 0 0;
}
</style>
