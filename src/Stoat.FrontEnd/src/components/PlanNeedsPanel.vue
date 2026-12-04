<script setup lang="ts">
import type { PlanNeeds } from '@/stores/plans-store'
import PlanNeedLine from '@/components/PlanNeedLine.vue'
import { PersonIcon } from '@/lib/cardIcons'

/**
 * What a plan needs from a person, by action. The server says it, so this renders and decides nothing. With `plan` it stands on the ready
 * board and names the plan it is about, and its items go there instead of to a card here.
 */
/**
 * `addsBaseFix`: which `fix-base` items carry the button that adds the fix node, decided by the page (nothing fixes
 * the red yet). Left out, as on the ready board, none does.
 */
defineProps<{ needs: PlanNeeds; plan?: { slug: string; title: string }; addsBaseFix?: (node: string) => boolean }>()
const emit = defineEmits<{ jump: [node: string]; 'add-base-fix': [node: string] }>()
</script>

<template>
  <section class="bm-plan-needs" :class="{ 'is-stalled': needs.stalled }" data-test="plan-needs" aria-label="What this plan needs from you">
    <h3>
      <router-link v-if="plan" :to="{ name: 'plan', params: { slug: plan.slug } }">{{ plan.title }}</router-link>
      <span>{{ needs.headline }}</span>
    </h3>
    <div v-for="action in needs.actions" :key="action.kind" class="bm-plan-need" data-test="plan-need">
      <strong><span v-if="action.kind === 'person'" class="bm-plan-need-icon" data-test="person-icon" title="Steps a person does">{{ PersonIcon }}</span>{{ action.title }} <span class="bm-plan-need-count">{{ action.count }}</span></strong>
      <!-- On the ready board a person's steps are listed once, under Needs a human (critterstack#61): the box points there. -->
      <ul v-if="plan && action.kind === 'person'">
        <li><a href="#needs-a-human" data-test="person-pointer">{{ action.count }} waiting for you — under Needs a human</a></li>
      </ul>
      <ul v-else>
        <template v-for="item in action.items" :key="item.label">
          <PlanNeedLine :item="item" :plan="plan?.slug" @jump="(node) => emit('jump', node)" />
          <li v-if="action.kind === 'fix-base' && item.node && addsBaseFix?.(item.node)" class="bm-need-fix">
            <button
              type="button"
              data-test="need-add-base-fix"
              title="Nothing fixes it yet: add the node that will. You file and bind its issue."
              @click="emit('add-base-fix', item.node)"
            >add the fix node</button>
          </li>
        </template>
      </ul>
      <span v-if="action.count > action.items.length && !(plan && action.kind === 'person')" class="bm-plan-need-more">and {{ action.count - action.items.length }} more</span>
    </div>
  </section>
</template>

<style scoped>
.bm-plan-needs {
  border: 1px solid var(--stoat-neutral-700);
  border-radius: 6px;
  font-size: 12px;
  margin: 0 0 10px;
  padding: 8px 12px;
}

.bm-plan-needs.is-stalled {
  border-color: var(--el-color-warning);
}

.bm-plan-needs h3 {
  display: flex;
  font-size: 13px;
  gap: 8px;
  margin: 0 0 6px;
}

.bm-plan-need {
  display: grid;
  gap: 2px 12px;
  grid-template-columns: 190px 1fr;
  padding: 2px 0;
}

.bm-plan-need ul {
  grid-column: 2;
  grid-row: 1;
  list-style: none;
  margin: 0;
  padding: 0;
}

.bm-plan-need-icon {
  /* The template's whitespace condensing ate the space after the icon (critterstack#62): a margin cannot be eaten. */
  margin-right: 4px;
}

.bm-plan-need-count {
  font-weight: 400;
  opacity: 0.7;
}

.bm-need-fix {
  list-style: none;
  padding-left: 12px;
}

.bm-plan-need-more {
  grid-column: 2;
  opacity: 0.7;
}
</style>
