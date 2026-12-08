import { ref } from 'vue'
import { api } from '@/services/apiClient'
import { ensureProfile } from '@/services/profileAutoGen'
import { usePipelineStore } from '@/stores/usePipelineStore'

const COLLECTION_NAME = 'knowledge-base'  // display default; the server's Qdrant:CollectionName is authoritative

/**
 * Composable for the vector database stage.
 * Everything runs in the .NET API: embedding (OpenAI) and storage (Qdrant) use the
 * server's credentials, and embedding progress is streamed back to update the progress bar.
 *
 * @returns {{
 *   initializeDb: () => Promise<void>,
 *   loadExistingDb: () => Promise<void>,
 *   addToCollection: () => Promise<{ added: string[], replaced: string[] }>,
 *   listSources: () => Promise<string[]>,
 *   deleteDocument: (source: string) => Promise<void>,
 *   removeAll: () => Promise<void>,
 *   checkConnection: () => Promise<boolean>,
 *   isEmbedding: import('vue').Ref<boolean>,
 *   isConnecting: import('vue').Ref<boolean>,
 *   progress: import('vue').Ref<number>,
 *   currentChunk: import('vue').Ref<number>,
 *   totalChunks: import('vue').Ref<number>,
 *   totalVectors: import('vue').Ref<number>,
 *   dbReady: import('vue').Ref<boolean>,
 *   error: import('vue').Ref<string|null>,
 *   connectionStatus: import('vue').Ref<string>,
 *   connectionMessage: import('vue').Ref<string|null>,
 *   collectionName: import('vue').Ref<string>,
 *   storeLabel: string
 * }}
 */
export function useVectorDatabase() {
  const store = usePipelineStore()

  const isEmbedding       = ref(false)
  const isConnecting      = ref(false)
  const progress          = ref(0)
  const currentChunk      = ref(0)
  const totalChunks       = ref(0)
  const totalVectors      = ref(0)
  const dbReady           = ref(false)
  const error             = ref(null)
  /** @type {import('vue').Ref<'unknown'|'connected'|'disconnected'>} */
  const connectionStatus  = ref('unknown')
  /** Explanation from the API when the vector database isn't reachable (never contains secrets) */
  const connectionMessage = ref(null)
  const collectionName    = ref(store.health?.vectorStore?.collection ?? COLLECTION_NAME)
  /** Step shown after embedding, e.g. "Generating knowledge base profile…" */
  const statusMessage     = ref(null)
  /** Set when documents were saved but the profile couldn't be generated */
  const profileWarning    = ref(null)
  const isProfiling       = ref(false)

  // ─── Private helpers ───────────────────────────────────────────────────

  const resetProgress = () => {
    progress.value       = 0
    currentChunk.value   = 0
    totalChunks.value    = store.chunks.length
    statusMessage.value  = null
    profileWarning.value = null
  }

  /** Status callback for the ingest stream. */
  const onStatus = (message) => {
    statusMessage.value = message
    console.log(`ℹ️ [VectorDB] ${message}`)
  }

  /** Store the profile returned by ingest/delete, and surface a warning if it failed. */
  const applyProfileResult = (result) => {
    store.setProfile(result.profile)
    profileWarning.value = result.profileWarning ?? null
    if (result.profile) console.log(`🧭 [VectorDB] Profile: ${result.profile.description}`)
  }

  /** Progress callback for the ingest stream. */
  const onProgress = ({ current, total }) => {
    currentChunk.value = current
    totalChunks.value  = total
    progress.value     = total > 0 ? Math.round((current / total) * 100) : 0
    console.log(`📈 [VectorDB] Embedding chunk ${current} of ${total}`)
  }

  const assertChunks = () => {
    if (!store.sessionId || store.chunks.length === 0) {
      throw new Error('No chunks available. Please complete Stage 2 first.')
    }
  }

  // ─── Public API ────────────────────────────────────────────────────────

  /**
   * Ask the API whether it can reach the vector database with the server's credentials.
   * Updates `connectionStatus` / `connectionMessage` reactively.
   * @returns {Promise<boolean>}
   */
  const checkConnection = async () => {
    console.log('🔌 [VectorDB] Checking the vector database via /api/health')
    isConnecting.value = true
    try {
      const health = await store.refreshHealth()
      if (!health) {
        connectionStatus.value  = 'disconnected'
        connectionMessage.value = 'The API server is not responding. Make sure it is running (dotnet run in WebAPI).'
      } else {
        connectionStatus.value  = health.vectorStore.status === 'connected' ? 'connected' : 'disconnected'
        connectionMessage.value = health.vectorStore.message
        collectionName.value    = health.vectorStore.collection
      }
    } finally {
      isConnecting.value = false
    }
    console.log(`🔌 [VectorDB] Connection: ${connectionStatus.value}`)
    return connectionStatus.value === 'connected'
  }

  /**
   * "Rebuild Collection": replace the whole collection with the current chunks.
   * The server deletes the old collection only when embedding starts.
   * Advances pipeline to stage 3 on success.
   * @returns {Promise<void>}
   */
  const initializeDb = async () => {
    console.log('🗄️ [VectorDB] Rebuilding collection')
    error.value       = null
    isEmbedding.value = true
    dbReady.value     = false
    resetProgress()

    try {
      assertChunks()
      const result = await api.ingest(store.sessionId, 'replace', onProgress, onStatus)

      totalVectors.value = result.count
      dbReady.value      = true
      store.setVectorDb({ name: collectionName.value, count: result.count })
      applyProfileResult(result)

      console.log(`✅ [VectorDB] Stored ${result.count} vectors in "${collectionName.value}"`)
    } catch (err) {
      error.value = err.message || 'Failed to initialize vector database'
      console.error('❌ [VectorDB] Init error:', err)
    } finally {
      isEmbedding.value   = false
      statusMessage.value = null
    }
  }

  /**
   * Use the existing collection without re-embedding.
   * Advances pipeline to stage 3 on success.
   * @returns {Promise<void>}
   */
  const loadExistingDb = async () => {
    console.log(`🗄️ [VectorDB] Loading existing collection: "${collectionName.value}"`)
    error.value        = null
    isConnecting.value = true
    dbReady.value      = false

    try {
      const info = await api.getCollection()
      if (!info.exists) throw new Error('the collection does not exist yet — upload documents first')

      collectionName.value = info.name
      totalVectors.value   = info.count
      dbReady.value        = true
      progress.value       = 100
      store.setVectorDb({ name: info.name, count: info.count })
      store.setProfile(info.profile)
      ensureProfile(store, info)   // background: only if this collection has no profile yet

      console.log(`✅ [VectorDB] Loaded existing DB with ${totalVectors.value} vectors`)
    } catch (err) {
      error.value = `Could not load collection "${collectionName.value}": ${err.message}`
      console.error('❌ [VectorDB] Load error:', err)
    } finally {
      isConnecting.value = false
    }
  }

  /**
   * "Add Documents": embed the current chunks into the existing collection.
   * A file that's already in the collection has its old vectors replaced (no duplicates).
   * @returns {Promise<{ added: string[], replaced: string[] }>}
   */
  const addToCollection = async () => {
    console.log('➕ [VectorDB] Adding documents to existing collection')
    error.value       = null
    isEmbedding.value = true
    resetProgress()

    try {
      assertChunks()
      const result = await api.ingest(store.sessionId, 'append', onProgress, onStatus)

      totalVectors.value = result.count
      dbReady.value      = true
      store.setVectorDb({ name: collectionName.value, count: result.count })
      applyProfileResult(result)

      console.log(`✅ [VectorDB] Done. Added: [${result.added.join(', ')}] Replaced: [${result.replaced.join(', ')}]`)
      return { added: result.added, replaced: result.replaced }
    } catch (err) {
      error.value = err.message || 'Failed to add documents to collection'
      console.error('❌ [VectorDB] Add error:', err)
      return { added: [], replaced: [] }
    } finally {
      isEmbedding.value   = false
      statusMessage.value = null
    }
  }

  /**
   * List the source file names stored in the collection.
   * @returns {Promise<string[]>}
   */
  const listSources = async () => {
    try {
      const info = await api.getCollection()
      store.setProfile(info.profile)   // keep the profile in step with the document list
      ensureProfile(store, info)       // background: only if this collection has no profile yet
      return info.sources
    } catch (err) {
      console.error('❌ [VectorDB] listSources error:', err)
      return []
    }
  }

  /**
   * Delete all vectors for one source file.
   * @param {string} source - the source filename to remove
   * @returns {Promise<void>}
   */
  const deleteDocument = async (source) => {
    console.log(`🗑️ [VectorDB] Deleting vectors for source: ${source}`)
    error.value = null
    try {
      const result = await api.deleteSource(source)
      totalVectors.value = result.count
      applyProfileResult(result)
      console.log(`✅ [VectorDB] Deleted vectors for "${source}"`)
    } catch (err) {
      error.value = err.message || `Failed to delete "${source}"`
      console.error('❌ [VectorDB] Delete error:', err)
    }
  }

  /**
   * Delete the entire collection and reset state.
   * @returns {Promise<void>}
   */
  const removeAll = async () => {
    console.log('🗑️ [VectorDB] Removing entire collection')
    error.value = null
    try {
      await api.deleteCollection()
      dbReady.value      = false
      totalVectors.value = 0
      store.clearVectorDb()
      console.log('✅ [VectorDB] Collection removed')
    } catch (err) {
      error.value = err.message || 'Failed to remove collection'
      console.error('❌ [VectorDB] Remove all error:', err)
    }
  }

  /**
   * Regenerate the knowledge-base profile from the current documents
   * (e.g. for a collection built before profiles existed).
   * @returns {Promise<void>}
   */
  const regenerateProfile = async () => {
    console.log('🧭 [VectorDB] Regenerating knowledge-base profile')
    error.value          = null
    profileWarning.value = null
    isProfiling.value    = true
    try {
      store.setProfile(await api.regenerateProfile())
    } catch (err) {
      error.value = err.message || 'Failed to generate the knowledge base profile'
      console.error('❌ [VectorDB] Profile error:', err)
    } finally {
      isProfiling.value = false
    }
  }

  return {
    regenerateProfile,
    isProfiling,
    statusMessage,
    profileWarning,
    initializeDb,
    loadExistingDb,
    addToCollection,
    listSources,
    deleteDocument,
    removeAll,
    checkConnection,
    isEmbedding,
    isConnecting,
    progress,
    currentChunk,
    totalChunks,
    totalVectors,
    dbReady,
    error,
    connectionStatus,
    connectionMessage,
    collectionName,
    storeLabel: 'Qdrant (via API server)'
  }
}
