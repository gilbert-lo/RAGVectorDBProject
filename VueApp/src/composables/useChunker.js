import { ref, computed } from 'vue'
import { api } from '@/services/apiClient'
import { usePipelineStore } from '@/stores/usePipelineStore'

/**
 * Composable for splitting loaded documents into overlapping text chunks.
 * Chunking runs in the API (a port of LangChain's RecursiveCharacterTextSplitter,
 * so results match the old browser version). A "preview" mode shows the first
 * 5 chunks before committing.
 *
 * @returns {{
 *   chunks: import('vue').Ref,
 *   previewChunks: import('vue').Ref,
 *   chunkDocuments: () => Promise<void>,
 *   previewChunkDocuments: () => Promise<void>,
 *   clearChunks: () => void,
 *   isChunking: import('vue').Ref<boolean>,
 *   error: import('vue').Ref<string|null>,
 *   chunkSize: import('vue').Ref<number>,
 *   chunkOverlap: import('vue').Ref<number>,
 *   chunkCount: import('vue').ComputedRef<number>,
 *   previewCount: import('vue').ComputedRef<number>,
 *   avgChunkSize: import('vue').ComputedRef<number>,
 *   avgPreviewChunkSize: import('vue').ComputedRef<number>
 * }}
 */
export function useChunker() {
  const store = usePipelineStore()

  const chunks        = ref([])
  const previewChunks = ref([])
  const isChunking    = ref(false)
  const error         = ref(null)

  /** Slider-bound chunk size in characters (100–2000) */
  const chunkSize    = ref(500)
  /** Slider-bound overlap in characters (0–500) */
  const chunkOverlap = ref(75)

  // ─── Derived state ─────────────────────────────────────────────────────

  const chunkCount   = computed(() => chunks.value.length)
  const previewCount = computed(() => previewChunks.value.length)

  const average = (list) =>
    list.length === 0 ? 0 : Math.round(list.reduce((sum, c) => sum + c.pageContent.length, 0) / list.length)

  const avgChunkSize        = computed(() => average(chunks.value))
  const avgPreviewChunkSize = computed(() => average(previewChunks.value))

  // ─── Private helpers ────────────────────────────────────────────────────

  /**
   * Guard: ensure documents were uploaded before chunking.
   * @throws {Error} if no documents/session are available
   */
  const assertDocuments = () => {
    if (!store.sessionId || store.documents.length === 0) {
      throw new Error('No documents loaded. Please complete Stage 1 first.')
    }
  }

  /** Explain the overlap rule before the server rejects it. */
  const assertSettings = () => {
    if (chunkOverlap.value >= chunkSize.value) {
      throw new Error('Chunk overlap must be smaller than chunk size.')
    }
  }

  // ─── Public API ─────────────────────────────────────────────────────────

  /**
   * Generate a preview of the first 5 chunks without changing the pipeline.
   * Safe to call multiple times while the user adjusts sliders.
   * @returns {Promise<void>}
   */
  const previewChunkDocuments = async () => {
    console.log(`🔍 [Chunker] Preview (size=${chunkSize.value}, overlap=${chunkOverlap.value})`)
    error.value      = null
    isChunking.value = true

    try {
      assertDocuments()
      assertSettings()
      const result = await api.previewChunks(store.sessionId, chunkSize.value, chunkOverlap.value)
      previewChunks.value = result.chunks
      console.log(`✅ [Chunker] Preview: showing ${result.chunks.length} of ${result.totalChunks} total chunks`)
    } catch (err) {
      error.value = err.message || 'Failed to generate preview'
      console.error('❌ [Chunker] Preview error:', err)
    } finally {
      isChunking.value = false
    }
  }

  /**
   * Chunk all documents (the server keeps the chunks for embedding) and advance to stage 2.
   * @returns {Promise<void>}
   */
  const chunkDocuments = async () => {
    console.log(`✂️ [Chunker] Chunking (size=${chunkSize.value}, overlap=${chunkOverlap.value})`)
    error.value      = null
    isChunking.value = true
    chunks.value     = []

    try {
      assertDocuments()
      assertSettings()
      const result = await api.createChunks(store.sessionId, chunkSize.value, chunkOverlap.value)

      chunks.value = result.chunks
      store.setChunks(result.chunks)

      console.log(`✅ [Chunker] Created ${result.totalChunks} chunks, avg size ${result.avgChunkSize} chars`)
    } catch (err) {
      error.value = err.message || 'Failed to chunk documents'
      console.error('❌ [Chunker] Error:', err)
    } finally {
      isChunking.value = false
    }
  }

  /**
   * Clear local chunk state and preview (does not affect the pipeline store).
   */
  const clearChunks = () => {
    chunks.value        = []
    previewChunks.value = []
    error.value         = null
    console.log('🗑️ [Chunker] Local chunks cleared')
  }

  return {
    chunks,
    previewChunks,
    chunkDocuments,
    previewChunkDocuments,
    clearChunks,
    isChunking,
    error,
    chunkSize,
    chunkOverlap,
    chunkCount,
    previewCount,
    avgChunkSize,
    avgPreviewChunkSize
  }
}
