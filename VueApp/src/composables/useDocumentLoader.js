import { ref, computed } from 'vue'
import { api } from '@/services/apiClient'
import { usePipelineStore } from '@/stores/usePipelineStore'

// ─── Constants ────────────────────────────────────────────────────────────
const SUPPORTED_EXTENSIONS = ['.pdf', '.docx', '.txt']

/**
 * Composable for loading documents.
 * Files are uploaded to the API, which extracts the text (PDF per page, DOCX, TXT)
 * and keeps it in a server-side session for the chunk and embed stages.
 *
 * @returns {{
 *   documents: import('vue').Ref<{ pageContent: string, metadata: object }[]>,
 *   fileInfoList: import('vue').Ref<object[]>,
 *   loadDocuments: (files: File[]) => Promise<void>,
 *   clearDocuments: () => void,
 *   isLoading: import('vue').Ref<boolean>,
 *   error: import('vue').Ref<string|null>,
 *   documentCount: import('vue').ComputedRef<number>,
 *   supportedExtensions: string[]
 * }}
 */
export function useDocumentLoader() {
  const store = usePipelineStore()

  const documents    = ref([])
  const fileInfoList = ref([])
  const isLoading    = ref(false)
  const error        = ref(null)

  const documentCount = computed(() => documents.value.length)

  /**
   * Quick client-side check so obviously wrong files fail before uploading.
   * The server validates again.
   * @param {File[]} files
   * @returns {string[]} error messages
   */
  const validateFiles = (files) =>
    files
      .filter((f) => !SUPPORTED_EXTENSIONS.includes('.' + f.name.split('.').pop().toLowerCase()))
      .map((f) => `"${f.name}" is unsupported. Accepted: PDF, DOCX, TXT.`)

  /**
   * Upload files to the API and store the extracted documents in Pinia.
   * @param {File[]} files
   * @returns {Promise<void>}
   */
  const loadDocuments = async (files) => {
    const list = Array.from(files)
    console.log(`📂 [Loader] Uploading ${list.length} file(s)`)
    error.value        = null
    isLoading.value    = true
    documents.value    = []
    fileInfoList.value = []

    try {
      const errors = validateFiles(list)
      if (errors.length) throw new Error(errors.join('\n'))

      const result = await api.uploadDocuments(list)

      documents.value    = result.documents
      fileInfoList.value = result.files
      store.setDocuments(result.documents, result.sessionId)

      console.log(`✅ [Loader] Loaded ${result.documents.length} page/document(s) from ${list.length} file(s)`)
    } catch (err) {
      error.value = err.message || 'Failed to load documents'
      console.error('❌ [Loader] Error:', err)
    } finally {
      isLoading.value = false
    }
  }

  /**
   * Clear all loaded documents and reset local state.
   */
  const clearDocuments = () => {
    documents.value    = []
    fileInfoList.value = []
    error.value        = null
    console.log('🗑️ [Loader] Documents cleared')
  }

  return {
    documents,
    fileInfoList,
    loadDocuments,
    clearDocuments,
    isLoading,
    error,
    documentCount,
    supportedExtensions: SUPPORTED_EXTENSIONS
  }
}
