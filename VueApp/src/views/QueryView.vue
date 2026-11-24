<script setup>
import { ref, computed, nextTick, onMounted, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useQuery } from '@/composables/useQuery'
import { useRagChain } from '@/composables/useRagChain'
import { usePipelineStore } from '@/stores/usePipelineStore'
import { api } from '@/services/apiClient'
import { ensureProfile } from '@/services/profileAutoGen'
import AnswerCard from '@/components/AnswerCard.vue'

const router   = useRouter()
const pipeline = usePipelineStore()

const {
  askQuestion,
  clearHistory,
  isThinking,
  error,
  conversationHistory,
  hasHistory
} = useQuery()

const { kRetrieve, updateK } = useRagChain()

const userInput    = ref('')
const chatEndRef   = ref(null)
const textareaRef  = ref(null)

const canSend = computed(
  () => userInput.value.trim().length > 0 && !isThinking.value && pipeline.hasRagChain
)

// ─── Scroll to bottom on new messages ─────────────────────────────────────
const scrollToBottom = async () => {
  await nextTick()
  chatEndRef.value?.scrollIntoView({ behavior: 'smooth' })
}
watch(() => conversationHistory.value.length, scrollToBottom)

// ─── Send message ──────────────────────────────────────────────────────────
const send = async () => {
  const q = userInput.value.trim()
  if (!q || !canSend.value) return
  userInput.value = ''
  await askQuestion(q)
}

const onKeydown = (e) => {
  // Ctrl/Cmd+Enter to send; plain Enter adds newline
  if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
    e.preventDefault()
    send()
  }
}

// Suggested starter questions: generated from the documents (knowledge-base profile) when available
const GENERIC_SUGGESTIONS = [
  'Give me a summary of the main topics covered in the documents.',
  'What are the key points from the uploaded files?',
  'What definitions or terms are explained in the documents?',
  'Are there any important dates, deadlines, or numbers mentioned?'
]
const suggestions = computed(() =>
  pipeline.profile?.suggestedQuestions?.length ? pipeline.profile.suggestedQuestions : GENERIC_SUGGESTIONS
)

const sendSuggestion = (q) => {
  userInput.value = q
  send()
}

// Demo mode tightens limits (the API enforces them; the UI just matches)
const maxK = computed(() => (pipeline.isDemo ? pipeline.demoInfo?.maxK : null) ?? 10)
const maxQuestionLength = computed(() => (pipeline.isDemo ? pipeline.demoInfo?.maxQuestionLength : null) ?? undefined)

onMounted(async () => {
  scrollToBottom()
  // Load the profile if we got here without it (e.g. the chain was built in an earlier step),
  // and generate it in the background if the collection doesn't have one yet
  if (!pipeline.profile && pipeline.hasRagChain) {
    try {
      const info = await api.getCollection()
      pipeline.setProfile(info.profile)
      ensureProfile(pipeline, info)
    } catch { /* generic suggestions are fine */ }
  }
})
</script>

<template>
  <div class="max-w-3xl mx-auto flex flex-col" style="height: calc(100vh - 10rem);">

    <!-- Header -->
    <div class="flex-shrink-0 mb-4">
      <div class="flex items-center gap-2 text-sm text-gray-400 mb-1">
        <router-link to="/" class="hover:underline">Dashboard</router-link>
        <span>›</span>
        <span class="text-gray-600 font-medium">Stage 5 — Query</span>
      </div>
      <div class="flex items-center justify-between">
        <div>
          <h1 class="text-xl font-bold text-gray-900">💬 Document Q&amp;A</h1>
          <p class="text-gray-500 text-sm mt-0.5 line-clamp-2" :title="pipeline.profile?.description">
            {{ pipeline.profile?.description ?? 'Ask questions about your documents.' }}
          </p>
        </div>
        <button
          v-if="hasHistory"
          @click="clearHistory"
          class="btn-secondary text-xs py-1 px-3"
        >
          🗑️ Clear
        </button>
      </div>

      <!-- k slider -->
      <div class="mt-3 flex items-center gap-4 text-sm">
        <label class="text-gray-600 font-medium flex-shrink-0">Retrieve top-k chunks:</label>
        <input
          v-model.number="kRetrieve"
          @change="updateK(kRetrieve)"
          type="range" min="1" :max="maxK" step="1"
          class="flex-1 h-2 rounded-lg appearance-none cursor-pointer"
        />
        <span class="font-mono font-bold text-primary-700 w-4 text-center">{{ kRetrieve }}</span>
      </div>
    </div>

    <!-- Chain not ready warning -->
    <div v-if="!pipeline.hasRagChain" class="alert-error flex-shrink-0 mb-4">
      <span>⚠️</span>
      <div>
        <p class="font-semibold">RAG chain not ready</p>
        <p class="text-sm">
          Please complete the
          <router-link to="/embed" class="underline font-semibold">vector database and chain build</router-link>
          first.
        </p>
      </div>
    </div>

    <!-- Chat thread -->
    <div
      class="flex-1 overflow-y-auto scrollbar-thin space-y-4 pr-1"
      aria-live="polite"
      aria-label="Conversation history"
    >
      <!-- Empty state -->
      <div
        v-if="!hasHistory"
        class="flex flex-col items-center justify-center h-full text-center text-gray-400 gap-6"
      >
        <div class="text-5xl">🏢</div>
        <div>
          <p class="font-semibold text-gray-600 text-lg">AI Assistant</p>
          <p class="text-sm mt-1 max-w-sm">
            Ask anything about your uploaded documents.
          </p>
        </div>

        <!-- Suggestion chips -->
        <div v-if="pipeline.hasRagChain" class="flex flex-col gap-2 w-full max-w-md">
          <p class="text-xs text-gray-400 font-medium uppercase tracking-wide">Try asking:</p>
          <p v-if="pipeline.profileGenerating" class="text-xs text-primary-600 animate-pulse">
            🧭 Tailoring suggestions to your documents…
          </p>
          <button
            v-for="suggestion in suggestions"
            :key="suggestion"
            @click="sendSuggestion(suggestion)"
            class="text-left text-sm px-4 py-2 rounded-xl border border-gray-200
                   bg-white hover:bg-primary-50 hover:border-primary-300
                   text-gray-700 transition-colors duration-150"
          >
            {{ suggestion }}
          </button>
        </div>
      </div>

      <!-- Messages -->
      <template v-else>
        <div
          v-for="entry in conversationHistory"
          :key="entry.id"
          :class="[
            'flex',
            entry.role === 'user' ? 'justify-end' : 'justify-start'
          ]"
        >
          <!-- User bubble -->
          <div
            v-if="entry.role === 'user'"
            class="bg-primary-600 text-white rounded-2xl rounded-tr-sm px-4 py-3
                   text-sm max-w-[80%] shadow-sm"
          >
            <p class="whitespace-pre-wrap">{{ entry.content }}</p>
            <p class="text-xs text-primary-200 mt-1 text-right">
              {{ new Date(entry.timestamp).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) }}
            </p>
          </div>

          <!-- Assistant card -->
          <AnswerCard v-else :entry="entry" />
        </div>

        <!-- Thinking indicator -->
        <div v-if="isThinking" class="flex justify-start">
          <div class="bg-white border border-gray-200 rounded-2xl rounded-tl-sm px-4 py-3 shadow-sm">
            <div class="flex items-center gap-2 text-gray-500 text-sm">
              <span class="flex gap-1">
                <span class="w-2 h-2 bg-gray-400 rounded-full animate-bounce" style="animation-delay:0ms"/>
                <span class="w-2 h-2 bg-gray-400 rounded-full animate-bounce" style="animation-delay:150ms"/>
                <span class="w-2 h-2 bg-gray-400 rounded-full animate-bounce" style="animation-delay:300ms"/>
              </span>
              Thinking…
            </div>
          </div>
        </div>
      </template>

      <!-- Invisible anchor for auto-scroll -->
      <div ref="chatEndRef" />
    </div>

    <!-- Input area -->
    <div class="flex-shrink-0 mt-4 border-t border-gray-200 pt-4">
      <div v-if="error" class="alert-error mb-3 text-xs">
        <span>❌</span>
        <p>{{ error }}</p>
      </div>

      <div class="flex gap-2 items-end">
        <textarea
          ref="textareaRef"
          v-model="userInput"
          @keydown="onKeydown"
          :disabled="!pipeline.hasRagChain || isThinking"
          placeholder="Ask a question about your documents… (Ctrl+Enter to send)"
          :maxlength="maxQuestionLength"
          rows="2"
          class="input-field flex-1 resize-none text-sm"
          style="min-height: 3rem; max-height: 8rem;"
        />
        <button
          @click="send"
          :disabled="!canSend"
          class="btn-primary flex-shrink-0 h-12 px-5"
          title="Send (Ctrl+Enter)"
        >
          <template v-if="isThinking">
            <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
              <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
              <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
            </svg>
          </template>
          <template v-else>Send ↑</template>
        </button>
      </div>
      <p class="text-xs text-gray-400 mt-1 flex justify-between gap-2">
        <span>
          Follow-up questions use the last 3 exchanges as context · <em>Clear</em> starts a new conversation
          <template v-if="pipeline.isDemo"> · Demo: up to {{ pipeline.demoInfo?.queriesPerDayPerVisitor }} questions per day</template>
        </span>
        <span class="flex-shrink-0">Ctrl+Enter to send</span>
      </p>
    </div>

  </div>
</template>
