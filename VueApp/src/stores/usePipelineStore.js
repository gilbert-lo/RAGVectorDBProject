import { defineStore } from 'pinia'
import { ref, computed } from 'vue'
import { api } from '@/services/apiClient'

// Older versions kept OpenAI/Chroma keys in the browser. Keys now live only on the server,
// so wipe anything a previous version left behind.
try {
  localStorage.removeItem('demo_config')
  localStorage.removeItem('openai_api_key')
} catch { /* storage unavailable (private mode etc.) — nothing to clean */ }

/**
 * @typedef {{ pageContent: string, metadata: Record<string, string|number> }} DocumentDto
 */

/**
 * Global Pinia store for the RAG pipeline.
 * Shared across all composables and views — single source of truth.
 * The heavy lifting (parsing, chunking, embedding, retrieval) happens in the .NET API;
 * this store holds what the UI shows plus the server-side session id.
 */
export const usePipelineStore = defineStore('pipeline', () => {
  // ─── State ────────────────────────────────────────────────────────────────

  /** Last /api/health response, or null if the API couldn't be reached */
  const health = ref(null)

  /** @type {import('vue').Ref<'unknown'|'ok'|'degraded'|'down'>} */
  const healthStatus = ref('unknown')

  /** Server-side ingestion session holding the uploaded documents and chunks */
  const sessionId = ref(null)

  /** @type {import('vue').Ref<DocumentDto[]>} */
  const documents = ref([])

  /** @type {import('vue').Ref<DocumentDto[]>} */
  const chunks = ref([])

  /** @type {import('vue').Ref<{ name: string, count: number }|null>} Collection info once the DB is ready */
  const vectorDb = ref(null)

  /** @type {import('vue').Ref<{ k: number }|null>} Retrieval settings once the chain stage is done */
  const ragChain = ref(null)

  /**
   * Tracks the highest pipeline stage completed.
   * 0 = not started, 1 = docs loaded, 2 = chunked, 3 = embedded, 4 = chain built, 5 = queried
   * @type {import('vue').Ref<number>}
   */
  const pipelineStage = ref(0)

  /** @type {import('vue').Ref<boolean>} */
  const isDbReady = ref(false)

  /** True while the user is adding documents to an existing collection */
  const addToExistingMode = ref(false)

  /**
   * Generated description / key terms / suggested questions for the current collection.
   * @type {import('vue').Ref<import('@/services/apiClient').KnowledgeBaseProfile|null>}
   */
  const profile = ref(null)

  /** True while the profile is being generated automatically in the background */
  const profileGenerating = ref(false)


  // ─── Computed ─────────────────────────────────────────────────────────────

  const isBackendReady   = computed(() => healthStatus.value === 'ok')

  /** Public read-only demo: uploads/changes are disabled server-side, questions are rate-limited */
  const isDemo   = computed(() => health.value?.demo?.enabled === true)
  /** { enabled, maxQuestionLength, maxK, queriesPerDayPerVisitor } from /api/health */
  const demoInfo = computed(() => health.value?.demo ?? null)
  const hasDocuments     = computed(() => documents.value.length > 0)
  const hasChunks        = computed(() => chunks.value.length > 0)
  const hasVectorDb      = computed(() => vectorDb.value !== null)
  const hasRagChain      = computed(() => ragChain.value !== null)
  const pipelineComplete = computed(() => pipelineStage.value >= 5)

  /** Rich stage descriptor array consumed by PipelineProgress component */
  const stageStatuses = computed(() => [
    {
      stage: 1,
      label: 'Load',
      icon: '📄',
      route: 'load-documents',
      complete: pipelineStage.value >= 1,
      active: pipelineStage.value === 0
    },
    {
      stage: 2,
      label: 'Chunk',
      icon: '✂️',
      route: 'chunk',
      complete: pipelineStage.value >= 2,
      active: pipelineStage.value === 1
    },
    {
      stage: 3,
      label: 'Embed',
      icon: '🗄️',
      route: 'embed',
      complete: pipelineStage.value >= 3,
      active: pipelineStage.value === 2
    },
    {
      stage: 4,
      label: 'Chain',
      icon: '⛓️',
      route: 'embed',
      complete: pipelineStage.value >= 4,
      active: pipelineStage.value === 3
    },
    {
      stage: 5,
      label: 'Query',
      icon: '💬',
      route: 'query',
      complete: pipelineStage.value >= 5,
      active: pipelineStage.value === 4
    }
  ])

  // ─── Actions ──────────────────────────────────────────────────────────────

  /**
   * Ask the API whether it is up and whether OpenAI / Chroma are configured.
   * @returns {Promise<object|null>} the health response, or null if the API is down
   */
  async function refreshHealth() {
    try {
      health.value       = await api.health()
      healthStatus.value = health.value.status
    } catch {
      health.value       = null
      healthStatus.value = 'down'
    }
    return health.value
  }

  /**
   * Store parsed documents and their server session, and advance to stage 1.
   * Chunks from an earlier upload belong to the old session, so they are cleared.
   * @param {DocumentDto[]} docs
   * @param {string} newSessionId
   */
  function setDocuments(docs, newSessionId) {
    documents.value = docs
    sessionId.value = newSessionId
    chunks.value    = []
    if (pipelineStage.value < 1) pipelineStage.value = 1
    console.log(`📄 [Pipeline] Documents set: ${docs.length} document page(s)`)
  }

  /**
   * Store chunked documents and advance to stage 2.
   * @param {DocumentDto[]} chunkedDocs
   */
  function setChunks(chunkedDocs) {
    chunks.value = chunkedDocs
    if (pipelineStage.value < 2) pipelineStage.value = 2
    console.log(`✂️ [Pipeline] Chunks set: ${chunkedDocs.length} chunk(s)`)
  }

  /**
   * Mark the vector database ready and advance to stage 3.
   * @param {{ name: string, count: number }} info
   */
  function setVectorDb(info) {
    vectorDb.value  = info
    isDbReady.value = true
    if (pipelineStage.value < 3) pipelineStage.value = 3
    console.log('🗄️ [Pipeline] Vector database ready')
  }

  /** Mark the vector database as gone (after "remove all"). */
  function clearVectorDb() {
    vectorDb.value  = null
    ragChain.value  = null
    isDbReady.value = false
    profile.value   = null
  }

  /** @param {import('@/services/apiClient').KnowledgeBaseProfile|null} p */
  function setProfile(p) {
    profile.value = p ?? null
  }

  /**
   * Store the retrieval settings and advance to stage 4.
   * @param {{ k: number }} chain
   */
  function setRagChain(chain) {
    ragChain.value = chain
    if (pipelineStage.value < 4) pipelineStage.value = 4
    console.log('⛓️ [Pipeline] RAG chain ready')
  }

  /**
   * Manually advance to stage 5 (query mode active).
   */
  function advanceToQuery() {
    if (pipelineStage.value < 5) pipelineStage.value = 5
    console.log('💬 [Pipeline] Advanced to query stage')
  }

  /**
   * Advance stage by 1 (generic helper).
   */
  function advanceStage() {
    if (pipelineStage.value < 5) {
      pipelineStage.value++
      console.log(`➡️ [Pipeline] Advanced to stage ${pipelineStage.value}`)
    }
  }

  /**
   * Reset the entire pipeline to initial state (the knowledge base itself is untouched).
   */
  function resetPipeline() {
    sessionId.value  = null
    documents.value  = []
    chunks.value     = []
    vectorDb.value   = null
    ragChain.value   = null
    pipelineStage.value = 0
    isDbReady.value  = false
    addToExistingMode.value = false
    console.log('🔄 [Pipeline] Pipeline reset to initial state')
  }

  return {
    // State
    health,
    healthStatus,
    sessionId,
    documents,
    chunks,
    vectorDb,
    ragChain,
    pipelineStage,
    isDbReady,
    addToExistingMode,
    profile,
    profileGenerating,
    // Computed
    isBackendReady,
    isDemo,
    demoInfo,
    hasDocuments,
    hasChunks,
    hasVectorDb,
    hasRagChain,
    pipelineComplete,
    stageStatuses,
    // Actions
    refreshHealth,
    setDocuments,
    setChunks,
    setVectorDb,
    clearVectorDb,
    setProfile,
    setRagChain,
    advanceToQuery,
    advanceStage,
    resetPipeline
  }
})
