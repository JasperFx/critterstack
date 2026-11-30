<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import { bobcatUiHref, bobcatUiReachable, bobcatUiUrl } from '@/lib/bobcatUi'

/**
 * What `/runs`, `/runs/:runId` and a run's specification page are now (stoat#128): a link to the
 * same page on `bobcat ui`. The run board was a copy of Bobcat's, and Bobcat keeps it; Stoat keeps
 * the runs themselves, for gates and the run tools, on its own receiver.
 *
 * The old routes stay so every link into them — an agent's runs, a repository's recent runs, a run
 * button's "open the run", a bookmark — lands somewhere that says where the page went.
 */
const route = useRoute()
const target = computed(() => bobcatUiHref(route.fullPath))
const what = computed(() =>
  route.name === 'spec' ? 'This specification' : route.name === 'run' ? 'This run' : 'The run board',
)

// null while asking, so the page never claims `bobcat ui` is down before it knows.
const reachable = ref<boolean | null>(null)
onMounted(async () => {
  reachable.value = await bobcatUiReachable()
})
</script>

<template>
  <div class="bm-bobcat-ui" data-testid="bobcat-ui-link">
    <h2>{{ what }} is in <code>bobcat ui</code></h2>
    <p>
      Bobcat's own UI shows runs, their specifications and the Event Model canvas. critterstack still receives every run
      its agents and gates make, so gates and the run tools work whether or not the UI is running.
    </p>
    <p>
      <a :href="target" target="_blank" rel="noopener" data-testid="bobcat-ui-target">Open {{ target }} ↗</a>
    </p>
    <p v-if="reachable === false" class="bm-bobcat-ui-down" data-testid="bobcat-ui-down">
      Nothing is answering at {{ bobcatUiUrl }}. Start it with <code>bobcat ui</code> (the free <code>bobcat</code>
      tool: <code>dotnet tool install -g Bobcat.Console</code>).
    </p>
  </div>
</template>

<style scoped>
.bm-bobcat-ui {
  max-width: 720px;
  margin: 48px auto;
  padding: 0 16px;
  line-height: 1.6;
}

.bm-bobcat-ui-down {
  color: var(--el-color-warning);
}
</style>
