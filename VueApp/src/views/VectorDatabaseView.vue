<script setup>
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useVectorDatabase } from '@/composables/useVectorDatabase'
import { useRagChain } from '@/composables/useRagChain'
import { usePipelineStore } from '@/stores/usePipelineStore'
import ProfileCard from '@/components/ProfileCard.vue'

const router   = useRouter()
const pipeline = usePipelineStore()

const {
  initializeDb,
  loadExistingDb,
  addToCollection,
  deleteDocument,
  checkConnection,
  isEmbedding,
  isConnecting,
  progress,
  currentChunk,
  totalChunks,
  dbReady,
  error: dbError,
  connectionStatus,
  connectionMessage,
  collectionName,
  storeLabel,
  listSources,
  regenerateProfile,
  isProfiling,
  statusMessage,
  profileWarning
} = useVectorDatabase()

const {
  buildChain,
  isBuilding,
  error: chainError,
  kRetrieve
} = useRagChain()

/**
 * view states:
 *  'select'  — choose Create New or Load Existing
 *  'new'     — has chunks, ready to embed (from Create New path)
 *  'editing' — Load Existing: show list with add/remove, pending changes
 *  'done'    — DB finalised, read-only list + Start Query
 */
const view             = ref('select')
const sources          = ref([])           // current sources in the vector database
const pendingRemovals  = ref([])           // sources marked for removal (not yet applied)
const pendingAddNames  = ref([])           // filenames of chunks waiting to be embedded
const isProcessing     = ref(false)

const hasChanges = computed(() =>
  pendingRemovals.value.length > 0 || pendingAddNames.value.length > 0
)

onMounted(async () => {
  await checkConnection()

  // Returning from Load → Chunk in add-documents mode
  if (pipeline.addToExistingMode && pipeline.hasChunks) {
    pendingAddNames.value = [...new Set(pipeline.chunks.map(c => c.metadata?.source).filter(Boolean))]
    sources.value = await listSources()
    view.value = 'editing'
    return
  }

  // Revisiting after DB was already finalised this session
  if (pipeline.isDbReady) {
    sources.value = await listSources()
    view.value = 'done'
    dbReady.value = true
    return
  }

  // Arrived from the normal Load → Chunk pipeline
  if (pipeline.hasChunks) {
    view.value = 'new'
  }
})

// ── Create New path ───────────────────────────────────────────────────────────

const goToCreateNew = () => router.push({ name: 'load-documents' })

const handleEmbed = async () => {
  await initializeDb()
  if (dbReady.value) {
    await buildChain()
    sources.value = await listSources()
    view.value = 'done'
  }
}

// ── Load Existing path ────────────────────────────────────────────────────────

const handleLoadExisting = async () => {
  sources.value = await listSources()
  view.value = 'editing'
}

const toggleRemoval = (source) => {
  const idx = pendingRemovals.value.indexOf(source)
  if (idx === -1) pendingRemovals.value.push(source)
  else            pendingRemovals.value.splice(idx, 1)
}

const handleAddDocuments = () => {
  pipeline.addToExistingMode = true
  router.push({ name: 'load-documents' })
}

const handleProcess = async () => {
  isProcessing.value = true
  try {
    // 1. Delete removed sources (stop at the first failure so the error stays visible)
    for (const source of [...pendingRemovals.value]) {
      await deleteDocument(source)
      if (dbError.value) return
      pendingRemovals.value = pendingRemovals.value.filter(s => s !== source)
    }

    // 2. Embed and add pending new chunks
    if (pipeline.hasChunks && pendingAddNames.value.length > 0) {
      await addToCollection()
      if (dbError.value) return
      pendingAddNames.value = []
      pipeline.addToExistingMode = false
    }

    // 3. Connect / rebuild chain
    await loadExistingDb()
    if (dbReady.value) {
      await buildChain()
      sources.value = await listSources()
      view.value = 'done'
    }
  } finally {
    isProcessing.value = false
  }
}

// ── Shared ────────────────────────────────────────────────────────────────────

const goToQuery = () => router.push({ name: 'query' })

const connDotClass = {
  connected:    'bg-green-400',
  disconnected: 'bg-red-400',
  unknown:      'bg-yellow-400 animate-pulse'
}
const connLabel = {
  connected:    'Connected',
  disconnected: 'Disconnected',
  unknown:      'Checking…'
}
</script>

<template>
  <div class="max-w-3xl mx-auto space-y-6">

    <!-- Breadcrumb -->
    <div>
      <div class="flex items-center gap-2 text-sm text-gray-400 mb-1">
        <router-link to="/" class="hover:underline">Dashboard</router-link>
        <span>›</span>
        <span class="text-gray-600 font-medium">Stage 3 — Vector Database</span>
      </div>
      <h1 class="text-xl font-bold text-gray-900">🗄️ Vector Database</h1>
      <p class="text-gray-500 text-sm mt-0.5">Embed documents into Qdrant and build the retrieval chain.</p>
    </div>

    <!-- Errors -->
    <div v-if="dbError" class="alert-error"><span>❌</span><p class="text-sm whitespace-pre-wrap">{{ dbError }}</p></div>
    <div v-if="chainError" class="alert-error"><span>❌</span><p class="text-sm">{{ chainError }}</p></div>

    <!-- Connection status -->
    <div class="card">
      <div class="flex items-center justify-between">
        <div class="flex items-center gap-3">
          <span :class="['w-3 h-3 rounded-full flex-shrink-0', connDotClass[connectionStatus]]" />
          <div>
            <p class="font-semibold text-gray-800 text-sm">Qdrant — {{ connLabel[connectionStatus] }}</p>
            <p class="text-xs text-gray-400">{{ storeLabel }} · collection: <code>{{ collectionName }}</code></p>
          </div>
        </div>
        <button @click="checkConnection" :disabled="isConnecting" class="btn-secondary text-xs py-1 px-3">
          {{ isConnecting ? 'Checking…' : 'Re-check' }}
        </button>
      </div>
      <div v-if="connectionStatus === 'disconnected'" class="alert-error mt-3 text-xs">
        <span>⚠️</span>
        <p>
          The API server cannot reach Qdrant.
          <span v-if="connectionMessage" class="block mt-1 font-mono">{{ connectionMessage }}</span>
        </p>
      </div>
    </div>

    <!-- ── Choose option ─────────────────────────────────────────────── -->
    <div v-if="view === 'select'" class="card">
      <h2 class="font-semibold text-gray-800 mb-4">Choose an Option</h2>
      <div class="grid grid-cols-2 gap-4">
        <button
          @click="goToCreateNew"
          :disabled="connectionStatus !== 'connected'"
          class="p-5 rounded-xl border-2 border-gray-200 hover:border-primary-400 hover:bg-primary-50 text-left transition-all duration-150 disabled:opacity-50 disabled:cursor-not-allowed"
        >
          <p class="text-3xl mb-2">✨</p>
          <p class="font-semibold text-gray-800">Rebuild Collection</p>
          <p class="text-xs text-gray-500 mt-1">Upload documents, chunk and embed into a fresh collection.</p>
        </button>
        <button
          @click="handleLoadExisting"
          :disabled="connectionStatus !== 'connected' || isConnecting"
          class="p-5 rounded-xl border-2 border-gray-200 hover:border-primary-400 hover:bg-primary-50 text-left transition-all duration-150 disabled:opacity-50 disabled:cursor-not-allowed"
        >
          <p class="text-3xl mb-2">📂</p>
          <p class="font-semibold text-gray-800">Load Existing Collection</p>
          <p class="text-xs text-gray-500 mt-1">Connect to an existing <code>{{ collectionName }}</code> collection.</p>
        </button>
      </div>
    </div>

    <!-- ── Create New: embed ready ───────────────────────────────────── -->
    <div v-if="view === 'new' && !dbReady" class="card space-y-4">
      <div class="alert-info text-sm">
        <span>ℹ️</span>
        <p><strong>{{ pipeline.chunks.length }}</strong> chunks ready to embed.</p>
      </div>
      <button
        @click="handleEmbed"
        :disabled="isEmbedding || connectionStatus !== 'connected'"
        class="btn-primary w-full"
      >
        <template v-if="isEmbedding">
          <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
            <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
            <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
          </svg>
          Embedding chunk {{ currentChunk }} of {{ totalChunks }}…
        </template>
        <template v-else>✨ Embed &amp; Store ({{ pipeline.chunks.length }} chunks)</template>
      </button>
    </div>

    <!-- ── Load Existing: editing state ─────────────────────────────── -->
    <div v-if="view === 'editing'" class="card space-y-5">
      <h2 class="font-semibold text-gray-800">Manage Documents</h2>

      <!-- Current documents -->
      <div>
        <p class="text-xs font-medium text-gray-500 uppercase tracking-wide mb-2">In Collection</p>
        <div v-if="sources.length > 0" class="space-y-1">
          <div
            v-for="source in sources"
            :key="source"
            :class="[
              'flex items-center justify-between rounded-lg px-3 py-2.5 transition-colors',
              pendingRemovals.includes(source) ? 'bg-red-50 border border-red-200' : 'bg-gray-50'
            ]"
          >
            <div class="flex items-center gap-2 min-w-0">
              <span class="text-gray-400 text-xs flex-shrink-0">📄</span>
              <span :class="['text-sm font-mono truncate', pendingRemovals.includes(source) ? 'line-through text-red-400' : 'text-gray-700']">
                {{ source }}
              </span>
              <span v-if="pendingRemovals.includes(source)" class="text-xs text-red-500 flex-shrink-0">— will be removed</span>
            </div>
            <button
              @click="toggleRemoval(source)"
              :class="['ml-4 text-xs font-medium flex-shrink-0', pendingRemovals.includes(source) ? 'text-gray-500 hover:text-gray-700' : 'text-red-500 hover:text-red-700']"
            >
              {{ pendingRemovals.includes(source) ? 'Undo' : 'Remove' }}
            </button>
          </div>
        </div>
        <p v-else class="text-sm text-gray-400 italic">No documents in collection.</p>
      </div>

      <!-- What the knowledge base is about (regenerated automatically after adding/removing documents) -->
      <ProfileCard
        v-if="sources.length > 0"
        :profile="pipeline.profile"
        :is-generating="isProfiling || pipeline.profileGenerating"
        @regenerate="regenerateProfile"
      />

      <!-- Pending additions -->
      <div v-if="pendingAddNames.length > 0">
        <p class="text-xs font-medium text-gray-500 uppercase tracking-wide mb-2">Pending Addition</p>
        <div class="space-y-1">
          <div
            v-for="name in pendingAddNames"
            :key="name"
            class="flex items-center gap-2 bg-green-50 border border-green-200 rounded-lg px-3 py-2.5"
          >
            <span class="text-green-500 text-xs">➕</span>
            <span class="text-sm font-mono text-green-700 truncate">{{ name }}</span>
            <span class="text-xs text-green-600">— will be added</span>
          </div>
        </div>
      </div>

      <!-- Actions -->
      <div class="flex gap-3 pt-2 border-t border-gray-100">
        <button
          @click="handleAddDocuments"
          :disabled="isProcessing"
          class="btn-secondary flex-1"
        >
          ➕ Add Documents
        </button>

        <template v-if="hasChanges">
          <button
            @click="handleProcess"
            :disabled="isProcessing || connectionStatus !== 'connected'"
            class="btn-primary flex-1"
          >
            <template v-if="isProcessing">
              <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
                <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
                <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
              </svg>
              Processing…
            </template>
            <template v-else>⚡ Process &amp; Update DB</template>
          </button>
        </template>

        <template v-else>
          <button
            @click="handleProcess"
            :disabled="isProcessing || connectionStatus !== 'connected'"
            class="btn-success flex-1"
          >
            <template v-if="isProcessing">
              <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
                <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
                <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
              </svg>
              Loading…
            </template>
            <template v-else>💬 Start Querying →</template>
          </button>
        </template>
      </div>
    </div>

    <!-- ── Embedding / processing progress ───────────────────────────── -->
    <div v-if="isEmbedding" class="card space-y-3">
      <div class="flex justify-between text-sm text-gray-600">
        <span>{{ statusMessage ? '🧭 ' + statusMessage : '🔄 Embedding chunks…' }}</span>
        <span class="font-mono font-bold">{{ progress }}%</span>
      </div>
      <div class="w-full bg-gray-200 rounded-full h-3 overflow-hidden">
        <div class="bg-primary-500 h-3 rounded-full transition-all duration-300" :style="{ width: `${progress}%` }" />
      </div>
      <p class="text-xs text-gray-400 text-center">
        {{ statusMessage ? 'All chunks embedded · summarising the documents' : `Chunk ${currentChunk} of ${totalChunks}` }}
      </p>
    </div>

    <!-- Documents were saved, but the profile couldn't be generated -->
    <div v-if="profileWarning" class="alert-info text-sm"><span>ℹ️</span><p>{{ profileWarning }}</p></div>

    <!-- ── Chain building ─────────────────────────────────────────────── -->
    <div v-if="isBuilding" class="card flex items-center gap-3">
      <svg class="animate-spin h-5 w-5 text-primary-500" fill="none" viewBox="0 0 24 24">
        <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
        <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
      </svg>
      <div>
        <p class="font-semibold text-gray-700 text-sm">⛓️ Building retrieval chain…</p>
        <p class="text-xs text-gray-400">Connecting GPT-4o with the vector retriever (k={{ kRetrieve }})</p>
      </div>
    </div>

    <!-- ── Done: read-only list + Start Query ────────────────────────── -->
    <div v-if="view === 'done'" class="card space-y-5">

      <div class="space-y-2">
        <div class="alert-success">
          <span class="text-xl">✅</span>
          <div>
            <p class="font-semibold">Vector database ready</p>
            <p class="text-sm">Collection: <code>{{ collectionName }}</code></p>
          </div>
        </div>
        <div v-if="pipeline.hasRagChain" class="alert-success">
          <span class="text-xl">⛓️</span>
          <div>
            <p class="font-semibold">RAG chain ready</p>
            <p class="text-sm">GPT-4o · top-{{ kRetrieve }} chunks per query</p>
          </div>
        </div>
      </div>

      <!-- Read-only document list -->
      <div>
        <p class="text-sm font-semibold text-gray-700 mb-2">Documents in collection</p>
        <div v-if="sources.length > 0" class="space-y-1">
          <div
            v-for="source in sources"
            :key="source"
            class="flex items-center gap-2 bg-gray-50 rounded-lg px-3 py-2"
          >
            <span class="text-gray-400 text-xs">📄</span>
            <span class="text-sm text-gray-700 font-mono truncate">{{ source }}</span>
          </div>
        </div>
        <p v-else class="text-sm text-gray-400 italic">No documents found.</p>
        <p class="text-xs text-gray-400 mt-2">
          To change documents, reset the pipeline from the
          <router-link to="/" class="underline hover:text-gray-600">Dashboard</router-link>.
        </p>
      </div>

      <ProfileCard
        v-if="sources.length > 0"
        :profile="pipeline.profile"
        :is-generating="isProfiling || pipeline.profileGenerating"
        @regenerate="regenerateProfile"
      />

      <div class="flex justify-between items-center pt-2 border-t border-gray-100">
        <div v-if="!pipeline.hasRagChain && !isBuilding">
          <button @click="buildChain()" class="btn-primary">⛓️ Build Retrieval Chain</button>
        </div>
        <div v-else />
        <button v-if="pipeline.hasRagChain" @click="goToQuery" class="btn-success">
          💬 Start Querying →
        </button>
      </div>
    </div>

  </div>
</template>
