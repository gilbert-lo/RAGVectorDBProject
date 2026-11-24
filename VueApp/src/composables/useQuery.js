import { ref, computed } from 'vue'
import { api } from '@/services/apiClient'
import { usePipelineStore } from '@/stores/usePipelineStore'

/**
 * @typedef {object} SourceRef
 * @property {string}          source  - Filename of the source document
 * @property {number|undefined} page   - Page number if available
 * @property {string}          type    - File type (pdf / docx / txt)
 * @property {string}          snippet - First 200 chars of the chunk content
 */

/**
 * @typedef {object} ConversationEntry
 * @property {string}      id        - Unique message ID
 * @property {'user'|'assistant'} role
 * @property {string}      content   - Message text
 * @property {SourceRef[]} sources   - Retrieved source chunks (assistant only)
 * @property {Date}        timestamp
 * @property {boolean}     [isError] - True when the assistant reply is an error
 * @property {string}      [searchedFor] - The rewritten standalone question, when it differs from what was typed
 */

/**
 * How many earlier messages are sent as conversation context (6 = last 3 question/answer exchanges).
 * The server applies its own limit (Rag:MaxHistoryMessages) too.
 */
const MAX_HISTORY_MESSAGES = 6

/**
 * Composable for querying the RAG pipeline and managing conversation history.
 * Recent turns are sent with each question so follow-ups ("And for the home policy?") work;
 * the server rewrites them into standalone questions before searching.
 *
 * @returns {{
 *   askQuestion: (q: string) => Promise<void>,
 *   clearHistory: () => void,
 *   answer: import('vue').Ref<string>,
 *   sources: import('vue').Ref<SourceRef[]>,
 *   isThinking: import('vue').Ref<boolean>,
 *   error: import('vue').Ref<string|null>,
 *   conversationHistory: import('vue').Ref<ConversationEntry[]>,
 *   hasHistory: import('vue').ComputedRef<boolean>
 * }}
 */
export function useQuery() {
  const store = usePipelineStore()

  const answer              = ref('')
  const sources             = ref([])
  const isThinking          = ref(false)
  const error               = ref(null)

  /** @type {import('vue').Ref<ConversationEntry[]>} */
  const conversationHistory = ref([])

  const hasHistory = computed(() => conversationHistory.value.length > 0)

  // ─── Private helpers ────────────────────────────────────────────────────

  /**
   * Generate a lightweight unique message ID.
   * @returns {string}
   */
  const makeId = () => `msg_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`

  /**
   * Recent completed exchanges as API history (oldest first).
   * Questions whose answer failed are left out, so the model only sees real answers.
   * @returns {{ role: 'user'|'assistant', content: string }[]}
   */
  const buildHistory = () => {
    const entries = conversationHistory.value
    const turns = []
    for (let i = 0; i < entries.length - 1; i++) {
      const q = entries[i]
      const a = entries[i + 1]
      if (q.role === 'user' && a.role === 'assistant' && !a.isError) {
        turns.push({ role: 'user', content: q.content }, { role: 'assistant', content: a.content })
      }
    }
    return turns.slice(-MAX_HISTORY_MESSAGES)
  }

  /**
   * Normalise the API's context chunks ({ pageContent, metadata }) into our SourceRef shape.
   * @param {object[]} sourceDocs
   * @returns {SourceRef[]}
   */
  const extractSources = (sourceDocs) => {
    if (!Array.isArray(sourceDocs) || sourceDocs.length === 0) return []

    // De-duplicate by source+page
    const seen = new Set()
    return sourceDocs.reduce((acc, doc) => {
      const key = `${doc.metadata?.source ?? ''}:${doc.metadata?.page ?? ''}`
      if (seen.has(key)) return acc
      seen.add(key)

      acc.push({
        source:  doc.metadata?.source  ?? 'Unknown',
        page:    doc.metadata?.page    ?? undefined,
        type:    doc.metadata?.type    ?? 'unknown',
        snippet: doc.pageContent
          ? doc.pageContent.slice(0, 200) + (doc.pageContent.length > 200 ? '…' : '')
          : ''
      })
      return acc
    }, [])
  }

  // ─── Public API ─────────────────────────────────────────────────────────

  /**
   * Send a question to the RAG chain and append both turns to conversation history.
   * @param {string} question - Raw user input
   * @returns {Promise<void>}
   */
  const askQuestion = async (question) => {
    const q = question.trim()
    if (!q) return

    console.log(`❓ [Query] Question: "${q}"`)
    error.value     = null
    isThinking.value = true
    answer.value    = ''
    sources.value   = []

    // Earlier exchanges as context — taken before this question is added to the thread
    const history = buildHistory()

    // ── Append user turn immediately ──────────────────────────────
    conversationHistory.value.push({
      id:        makeId(),
      role:      'user',
      content:   q,
      sources:   [],
      timestamp: new Date()
    })

    try {
      if (!store.ragChain) {
        throw new Error('RAG chain is not ready. Please build the chain in Stage 3/4 first.')
      }

      // .NET API returns { answer, standaloneQuestion, context: [{ pageContent, metadata }] }
      const result = await api.query(q, store.ragChain.k, history)

      const answerText = result.answer ?? 'No answer generated.'
      const rawSources = result.context ?? []
      const searched   = result.standaloneQuestion?.trim()

      answer.value  = answerText
      sources.value = extractSources(rawSources)

      if (searched && searched !== q) console.log(`🔁 [Query] Follow-up searched as: "${searched}"`)

      conversationHistory.value.push({
        id:          makeId(),
        role:        'assistant',
        content:     answerText,
        sources:     sources.value,
        searchedFor: searched && searched !== q ? searched : undefined,
        timestamp:   new Date()
      })

      // Mark query stage active
      if (store.pipelineStage < 5) store.advanceToQuery()

      console.log(`✅ [Query] Answer: ${answerText.length} chars, ${sources.value.length} unique source(s)`)
    } catch (err) {
      error.value = err.message || 'Failed to get answer. Please try again.'
      console.error('❌ [Query] Error:', err)

      conversationHistory.value.push({
        id:        makeId(),
        role:      'assistant',
        content:   `⚠️ ${error.value}`,
        sources:   [],
        timestamp: new Date(),
        isError:   true
      })
    } finally {
      isThinking.value = false
    }
  }

  /**
   * Clear all conversation history and reset answer/source state.
   */
  const clearHistory = () => {
    conversationHistory.value = []
    answer.value  = ''
    sources.value = []
    error.value   = null
    console.log('🗑️ [Query] Conversation history cleared')
  }

  return {
    askQuestion,
    clearHistory,
    answer,
    sources,
    isThinking,
    error,
    conversationHistory,
    hasHistory
  }
}
