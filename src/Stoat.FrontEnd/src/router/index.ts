import { createRouter, createWebHistory } from 'vue-router'
import ReadyBoardView from '@/views/ReadyBoardView.vue'

/**
 * Coordination's SPA: the ready board, plans, agents, repositories and memories, plus the Event
 * Model page that carries Stoat's own warnings and the producers' halves.
 *
 * The run board, a run's detail and a specification's page moved to `bobcat ui` (stoat#128), on
 * 5525: they are link pages here. The cross-plan ready board keeps home, because "what is ready
 * across every plan, by leverage" is the question this tool exists to answer.
 */
// One component for the plan page and its node modal's deep link (stoat#139), so moving between them keeps the page.
const PlanView = () => import('@/views/PlanView.vue')

const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  routes: [
    {
      // The cross-plan ready board is home: what is ready, across every plan, by leverage.
      path: '/',
      name: 'board',
      component: ReadyBoardView,
    },
    {
      path: '/agents',
      name: 'agents',
      component: () => import('@/views/AgentsView.vue'),
    },
    {
      // The deep-link target (issue #11): a launcher — Perch, a hotkey, a chat message — opens
      // Stoat straight on one agent by its Claude Code session id. It is reached as a HARD
      // navigation from outside the SPA, which the embedded host's index.html fallback serves.
      path: '/agents/:sessionId',
      name: 'agent',
      component: () => import('@/views/AgentView.vue'),
      props: true,
    },
    {
      path: '/plans',
      name: 'plans',
      component: () => import('@/views/PlansView.vue'),
    },
    {
      path: '/plans/:slug',
      name: 'plan',
      component: PlanView,
      props: true,
    },
    {
      // A node zoomed in (stoat#139): the plan page with the node's modal open, so a callout notification or an
      // ask_person link opens straight onto it.
      path: '/plans/:slug/nodes/:nodeId',
      name: 'plan-node',
      component: PlanView,
      props: true,
    },
    // The run board, a run and a run's specification are `bobcat ui`'s now (stoat#128). The routes
    // stay, as one page linking to the same path there, so every link into them still lands.
    {
      path: '/runs',
      name: 'runs',
      component: () => import('@/views/BobcatUiView.vue'),
    },
    {
      path: '/runs/:runId',
      name: 'run',
      component: () => import('@/views/BobcatUiView.vue'),
    },
    {
      // The spec identity `{Feature}/{Scenario}` carries a slash, so the param takes the rest whole.
      path: '/runs/:runId/specs/:uid(.*)',
      name: 'spec',
      component: () => import('@/views/BobcatUiView.vue'),
    },
    {
      path: '/repositories',
      name: 'repositories',
      component: () => import('@/views/RepositoriesView.vue'),
    },
    {
      // The memory id is optional: /memories is the search, /memories/{id} opens one beside it.
      path: '/memories/:id?',
      name: 'memories',
      component: () => import('@/views/MemoriesView.vue'),
    },
    {
      path: '/event-model',
      name: 'event-model',
      // Lazy-loaded: pulls in the shared @jasperfx/event-model-vue renderer.
      component: () => import('@/views/EventModelPage.vue'),
    },
  ],
})

export default router
