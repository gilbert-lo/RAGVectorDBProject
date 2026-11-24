import { createRouter, createWebHistory } from 'vue-router'
import { usePipelineStore } from '@/stores/usePipelineStore'

const routes = [
  {
    path: '/',
    name: 'home',
    component: () => import('@/views/HomeView.vue'),
    meta: { title: 'Dashboard' }
  },
  {
    path: '/load',
    name: 'load-documents',
    component: () => import('@/views/LoadDocumentsView.vue'),
    meta: { title: 'Load Documents' }
  },
  {
    path: '/chunk',
    name: 'chunk',
    component: () => import('@/views/ChunkingView.vue'),
    meta: { title: 'Chunk Documents', requiresStage: 1 }
  },
  {
    path: '/embed',
    name: 'embed',
    component: () => import('@/views/VectorDatabaseView.vue'),
    meta: { title: 'Vector Database', requiresStage: 2 }
  },
  {
    path: '/query',
    name: 'query',
    component: () => import('@/views/QueryView.vue'),
    meta: { title: 'Query Knowledge Base', requiresStage: 4 }
  }
]

const router = createRouter({
  history: createWebHistory(),
  routes,
  scrollBehavior: () => ({ top: 0 })
})

/**
 * Navigation guard:
 *  - Redirect to home if the required pipeline stage hasn't been reached.
 *    (API keys live on the server, so there is no key check here.)
 *  - Exception: /embed has a "load existing DB" path that skips stages 1–3,
 *    so we allow navigating to /embed without requiresStage if skipToDb query param is set.
 */
router.beforeEach((to, _from, next) => {
  // Pinia store must be accessed inside the guard (not at module level)
  const store = usePipelineStore()

  if (to.meta.requiresStage !== undefined) {
    const required = to.meta.requiresStage
    // Allow /embed without stage 2 when using skipToDb or returning from add-documents flow
    const skipToDb = to.name === 'embed' && (to.query.skipToDb === '1' || store.addToExistingMode)
    if (!skipToDb && store.pipelineStage < required) {
      console.log(`🔒 [Router] Stage ${required} required, current: ${store.pipelineStage}`)
      return next({ name: 'home', query: { reason: 'stage-incomplete' } })
    }
  }

  next()
})

export default router
