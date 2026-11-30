<script setup lang="ts">
import { computed } from 'vue'
import { docsLink } from '@/lib/docs'
import { keysOf, onMac, SHORTCUT_GROUPS, SHORTCUTS, type ShortcutGroup } from '@/lib/keyboard'

/**
 * The `?` overlay (stoat#254): every shortcut, drawn from the one table in `lib/keyboard.ts`, so it cannot drift from what the
 * keys do. The plan page's groups say where they work; "Anywhere" is every page.
 */
const props = defineProps<{ open: boolean }>()
const emit = defineEmits<{ close: [] }>()

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })
const mac = onMac()

const groups = computed(() => SHORTCUT_GROUPS.map((group: ShortcutGroup) => ({
  group,
  rows: SHORTCUTS.filter((s) => s.group === group).map((s) => ({ id: s.id, keys: keysOf(s.id, mac), does: s.does })),
})))

const where: Record<ShortcutGroup, string> = {
  Move: 'on a plan page',
  Find: 'on a plan page',
  'Act on a card': 'on the focused card, or the one open in its detail',
  'The page': 'on a plan page',
  'The table': "in a plan's table view",
  Anywhere: 'on every page',
}
</script>

<template>
  <el-dialog v-model="visible" width="760px" class="bm-shortcuts" title="Keyboard shortcuts" append-to-body data-test="shortcuts-overlay">
    <p class="bm-shortcuts-lead">
      Single keys never fire while you type in a field. Anything that changes the plan asks first exactly where its button does.
      <a :href="docsLink('guide/keyboard')" target="_blank" rel="noopener">More in the docs ↗</a>
    </p>
    <div class="bm-shortcuts-groups">
      <section v-for="g in groups" :key="g.group" class="bm-shortcuts-group">
        <h3>{{ g.group }} <span class="bm-shortcuts-where">{{ where[g.group] }}</span></h3>
        <table>
          <tbody>
            <tr v-for="row in g.rows" :key="row.id" :data-shortcut="row.id">
              <td class="bm-shortcuts-keys"><kbd>{{ row.keys }}</kbd></td>
              <td>{{ row.does }}</td>
            </tr>
          </tbody>
        </table>
      </section>
    </div>
  </el-dialog>
</template>

<style scoped>
.bm-shortcuts-lead {
  margin: 0 0 12px;
  font-size: 13px;
  color: var(--stoat-neutral-400);
}

.bm-shortcuts-groups {
  columns: 2;
  column-gap: 24px;
}

.bm-shortcuts-group {
  break-inside: avoid;
  margin-bottom: 14px;
}

.bm-shortcuts-group h3 {
  margin: 0 0 6px;
  font-size: 13px;
  font-weight: 600;
}

.bm-shortcuts-where {
  font-weight: 400;
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-shortcuts-group table {
  border-collapse: collapse;
  font-size: 12px;
}

.bm-shortcuts-group td {
  padding: 2px 6px 2px 0;
  vertical-align: top;
}

.bm-shortcuts-keys {
  white-space: nowrap;
}

kbd {
  display: inline-block;
  padding: 0 5px;
  border: 1px solid var(--stoat-neutral-700);
  border-bottom-width: 2px;
  border-radius: 4px;
  font-family: var(--stoat-font-mono, ui-monospace, monospace);
  font-size: 11px;
  line-height: 17px;
}

@media (max-width: 760px) {
  .bm-shortcuts-groups {
    columns: 1;
  }
}
</style>
