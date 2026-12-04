import { createRouter, createWebHistory } from 'vue-router'
import ReadyBoardView from '@/views/ReadyBoardView.vue'
import { leaveForConsole } from '@/lib/runConsole'

/**
 * critterstack's SPA: the ready board, plans, repositories and memories, plus the Event Model page with the canvas,
 * critterstack's tool warnings and the producers' halves.
 *
 * The run board, a run, a specification and a runner are the composed run console's own pages (Bobcat.Ui's), on this
 * same origin under critterstack's bar (critterstack#5). Their routes stay here by name, so a router-link into a run still
 * resolves, and leave for the console's page with a full load. The cross-plan ready board keeps home, because "what is
 * ready across every plan, by leverage" is the question this tool exists to answer.
 */
// Never rendered: every console route leaves before it would be.
const ConsolePage = { render: () => null }
// One component for the plan page and its node modal's deep link, so moving between them keeps the page.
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
      // critterstack straight on one agent by its Claude Code session id. It is reached as a HARD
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
      // A node zoomed in: the plan page with the node's modal open, so a callout notification or an
      // ask_person link opens straight onto it.
      path: '/plans/:slug/nodes/:nodeId',
      name: 'plan-node',
      component: PlanView,
      props: true,
    },
    // The run console's pages: Bobcat.Ui's own SPA on this origin. Named, so a link into a run still resolves.
    {
      path: '/runs',
      name: 'runs',
      component: ConsolePage,
      beforeEnter: (to) => leaveForConsole(to),
    },
    {
      path: '/runs/:runId',
      name: 'run',
      component: ConsolePage,
      beforeEnter: (to) => leaveForConsole(to),
    },
    {
      // The spec identity `{Feature}/{Scenario}` carries a slash, so the param takes the rest whole.
      path: '/runs/:runId/specs/:uid(.*)',
      name: 'spec',
      component: ConsolePage,
      beforeEnter: (to) => leaveForConsole(to),
    },
    {
      path: '/runners/:runnerId',
      name: 'runner',
      component: ConsolePage,
      beforeEnter: (to) => leaveForConsole(to),
    },
    {
      // Every agent's progress, runs, claims and reports, newest first (critterstack#52).
      path: '/timeline',
      name: 'timeline',
      component: () => import('@/views/TimelineView.vue'),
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
