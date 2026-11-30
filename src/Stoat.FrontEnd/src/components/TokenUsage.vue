<script setup lang="ts">
import type { ModelTokens } from '@/stores/plans-store'
import { tokens } from '@/lib/planCost'

// What the attempts used, per model (stoat#183). Cache reads and writes have their own columns: they are most of a worker's bill.
defineProps<{ usage: ModelTokens[] }>()
</script>

<template>
  <table class="bm-token-usage" data-test="token-usage">
    <thead>
      <tr><th>Model</th><th>Input</th><th>Output</th><th>Cache read</th><th>Cache write</th><th>Cost</th></tr>
    </thead>
    <tbody>
      <tr v-for="row in usage" :key="row.model" data-test="token-usage-row">
        <td>{{ row.model }}</td>
        <td>{{ tokens(row.input) }}</td>
        <td>{{ tokens(row.output) }}</td>
        <td>{{ tokens(row.cacheRead) }}</td>
        <td>{{ tokens(row.cacheWrite) }}</td>
        <td>{{ row.costUsd === null || row.costUsd === undefined ? '' : `$${row.costUsd.toFixed(2)}` }}</td>
      </tr>
    </tbody>
  </table>
</template>

<style scoped>
.bm-token-usage {
  border-collapse: collapse;
  font-size: 12px;
}

.bm-token-usage th,
.bm-token-usage td {
  padding: 1px 12px 1px 0;
  text-align: right;
  white-space: nowrap;
}

.bm-token-usage th:first-child,
.bm-token-usage td:first-child {
  text-align: left;
}

.bm-token-usage th {
  font-weight: 500;
  opacity: 0.7;
}
</style>
