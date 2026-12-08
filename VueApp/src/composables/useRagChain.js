import { ref } from 'vue'
import { usePipelineStore } from '@/stores/usePipelineStore'

/**
 * Composable for the "Build chain" stage.
 *
 * Retrieval and generation now run in the .NET API (POST /api/query), so there is no
 * client-side chain object any more. "Building" the chain checks that the API has OpenAI
 * configured and stores the retrieval settings ({ k }) in the pipeline store.
 *
 * @returns {{
 *   buildChain: (k?: number) => Promise<void>,
 *   updateK: (k: number) => Promise<void>,
 *   chain: import('vue').Ref<object|null>,
 *   isBuilding: import('vue').Ref<boolean>,
 *   isReady: import('vue').Ref<boolean>,
 *   error: import('vue').Ref<string|null>,
 *   kRetrieve: import('vue').Ref<number>
 * }}
 */
export function useRagChain() {
  const store = usePipelineStore()

  const chain      = ref(store.ragChain)
  const isBuilding = ref(false)
  const isReady    = ref(store.ragChain !== null)
  const error      = ref(null)

  /** Number of semantic results retrieved per query (keyword matches are added on top) */
  const kRetrieve = ref(store.ragChain?.k ?? 8)

  /**
   * Verify the API can answer questions and save the retrieval settings.
   * @param {number} [k] - Override the number of docs to retrieve (defaults to `kRetrieve`)
   * @returns {Promise<void>}
   */
  const buildChain = async (k = kRetrieve.value) => {
    console.log(`⛓️ [RagChain] Configuring API retrieval (k=${k})`)
    error.value      = null
    isBuilding.value = true
    isReady.value    = false

    try {
      if (!store.vectorDb) {
        throw new Error('Vector database not ready. Please complete Stage 3 first.')
      }

      const health = await store.refreshHealth()
      if (!health) {
        throw new Error('The API server is not responding. Make sure it is running (dotnet run in WebAPI).')
      }
      if (!health.openAi.configured) {
        throw new Error('The API server has no OpenAI key configured. Set OpenAI:ApiKey on the server.')
      }
      if (health.vectorStore.status !== 'connected') {
        throw new Error(health.vectorStore.message || 'The API server cannot reach the vector database.')
      }

      const config    = { k }
      kRetrieve.value = k
      chain.value     = config
      isReady.value   = true
      store.setRagChain(config)

      console.log(`✅ [RagChain] Ready — top-${k} chunks per query via /api/query`)
    } catch (err) {
      error.value = err.message || 'Failed to build RAG chain'
      console.error('❌ [RagChain] Build error:', err)
    } finally {
      isBuilding.value = false
    }
  }

  /**
   * Update k. No-op beyond storing the value if the vector DB isn't ready yet.
   * @param {number} newK
   * @returns {Promise<void>}
   */
  const updateK = async (newK) => {
    if (store.vectorDb) {
      await buildChain(newK)
    } else {
      kRetrieve.value = newK
    }
  }

  return {
    buildChain,
    updateK,
    chain,
    isBuilding,
    isReady,
    error,
    kRetrieve
  }
}
