<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { usePlansStore } from '@/stores/plans-store'
import { archiveConsequences, archivePlan } from '@/lib/planArchive'
import { currentActor } from '@/lib/actor'

/**
 * Archiving one plan, behind a modal confirmation (critterstack#76): it names the plan by title and slug, says what archiving does and
 * what still depends on the plan, and archives only on "Archive". The existing route does the work.
 */
const props = defineProps<{ plan: { slug: string; title: string } | null }>()
const emit = defineEmits<{ close: []; archived: [slug: string] }>()

const plans = usePlansStore()
const busy = ref(false)
const refused = ref<string | null>(null)

watch(() => props.plan?.slug, () => {
  refused.value = null
  busy.value = false
})

const consequences = computed(() => (props.plan ? archiveConsequences(props.plan.slug, plans.statuses) : null))

async function confirm(): Promise<void> {
  if (!props.plan) return
  busy.value = true
  const result = await archivePlan(props.plan.slug, currentActor())
  busy.value = false
  if (result.ok) {
    plans.dropPlan(props.plan.slug)
    emit('archived', props.plan.slug)
    emit('close')
  } else {
    refused.value = result.reason
  }
}
</script>

<template>
  <el-dialog :model-value="!!plan" :title="plan ? `Archive ${plan.title}?` : ''" width="480" data-testid="archive-dialog" @close="emit('close')">
    <template v-if="plan">
      <p>
        <strong data-testid="archive-title">{{ plan.title }}</strong> <code data-testid="archive-slug">{{ plan.slug }}</code>
      </p>
      <p data-testid="archive-what">
        It leaves every board. Its history stays, and you can restore it from "Archived plans" on this page.
      </p>
      <div v-if="consequences && (consequences.dependents.length || consequences.liveClaims.length)" class="bm-archive-depends" data-testid="archive-depends">
        <p v-if="consequences.dependents.length">
          Still depends on it: {{ consequences.dependents.join(', ') }} (an active plan depends on one of its nodes).
        </p>
        <p v-if="consequences.liveClaims.length">A claim on it is live: {{ consequences.liveClaims.join(', ') }}.</p>
      </div>
      <p v-else class="bm-archive-free" data-testid="archive-free">Nothing else depends on it, and no agent holds one of its nodes.</p>
      <p v-if="refused" class="bm-archive-refused" data-testid="archive-refused">Not archived: {{ refused }}</p>
    </template>
    <template #footer>
      <button type="button" class="bm-press" data-testid="archive-keep" @click="emit('close')">Keep</button>
      <button type="button" class="bm-press is-danger" data-testid="archive-confirm" :disabled="busy" @click="confirm">Archive</button>
    </template>
  </el-dialog>
</template>

<style scoped>
.bm-archive-depends {
  color: var(--bm-state-retrying);
}

.bm-archive-refused {
  color: var(--bm-state-failed);
}

.bm-archive-free {
  color: var(--stoat-neutral-500);
}
</style>
