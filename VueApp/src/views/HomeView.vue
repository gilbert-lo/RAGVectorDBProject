<script setup>
import { ref, computed, onMounted } from 'vue'
import { useRouter, useRoute } from 'vue-router'
import { usePipelineStore } from '@/stores/usePipelineStore'
import { useVectorDatabase } from '@/composables/useVectorDatabase'
import { useRagChain } from '@/composables/useRagChain'
import { api } from '@/services/apiClient'

const router   = useRouter()
const route    = useRoute()
const pipeline = usePipelineStore()

const bannerReason = ref('')
const isChecking   = ref(false)

const recheck = async () => {
  isChecking.value = true
  try {
    await pipeline.refreshHealth()
  } finally {
    isChecking.value = false
  }
}

onMounted(async () => {
  if (route.query.reason === 'stage-incomplete') bannerReason.value = 'You must complete the previous pipeline stages before proceeding.'
  if (route.query.reason === 'demo') bannerReason.value = 'This is a read-only demo: uploading and changing documents is turned off.'
  await recheck()
  // In the demo, show what the knowledge base contains straight away
  if (pipeline.isDemo && !pipeline.profile && pipeline.health?.vectorStore?.collectionExists) {
    try { pipeline.setProfile((await api.getCollection()).profile) } catch { /* the Start button reports errors */ }
  }
})

// ─── Demo: one click from the dashboard to the Query page ────────────────────
const { loadExistingDb, error: dbError } = useVectorDatabase()
const { buildChain, error: chainError }  = useRagChain()
const isStarting = ref(false)
const startError = computed(() => dbError.value || chainError.value)

const startDemo = async () => {
  isStarting.value = true
  try {
    if (!pipeline.hasRagChain) {
      await loadExistingDb()
      if (pipeline.isDbReady) await buildChain()
    }
    if (pipeline.hasRagChain) router.push({ name: 'query' })
  } finally {
    isStarting.value = false
  }
}

// ─── Server status rows (OpenAI / Qdrant keys are configured on the server) ──
const storeLabels = {
  'connected':      { text: 'Connected',      ok: true  },
  'unauthorized':   { text: 'Credentials rejected', ok: false },
  'disconnected':   { text: 'Unreachable',    ok: false },
  'not-configured': { text: 'Not configured', ok: false }
}

const statusRows = computed(() => {
  const h = pipeline.health
  if (!h) return []
  const vs = storeLabels[h.vectorStore.status] ?? { text: h.vectorStore.status, ok: false }
  return [
    { label: 'OpenAI',        detail: 'Embeddings + GPT-4o',              text: h.openAi.configured ? 'Configured' : 'Not configured', ok: h.openAi.configured },
    { label: h.vectorStore.provider, detail: 'Vector database',   text: vs.text, ok: vs.ok },
    { label: 'Knowledge base', detail: `Collection: ${h.vectorStore.collection}`,
      text: h.vectorStore.collectionExists ? 'Has documents' : 'Empty', ok: h.vectorStore.collectionExists, neutral: !h.vectorStore.collectionExists }
  ]
})

/** Offer "Load existing collection" when the knowledge base already has data */
const hasExistingCollection = computed(() => pipeline.health?.vectorStore?.collectionExists === true)

const stageCards = computed(() => [
  {
    stage: 1,
    title: 'Load Documents',
    description: 'Upload PDF, DOCX, or TXT documents to the pipeline.',
    icon: '📄',
    route: 'load-documents',
    requiresKey: true,
    count: pipeline.documents.length,
    countLabel: 'pages loaded'
  },
  {
    stage: 2,
    title: 'Chunk Text',
    description: 'Split documents into overlapping chunks for retrieval accuracy.',
    icon: '✂️',
    route: 'chunk',
    requiresKey: true,
    count: pipeline.chunks.length,
    countLabel: 'chunks created'
  },
  {
    stage: 3,
    title: 'Embed & Store',
    description: 'Generate embeddings and store vectors in Qdrant.',
    icon: '🗄️',
    route: 'embed',
    requiresKey: true,
    count: null,
    countLabel: null
  },
  {
    stage: 4,
    title: 'Build Chain',
    description: 'Configure hybrid retrieval (semantic + keyword) with GPT-4o.',
    icon: '⛓️',
    route: 'embed',
    requiresKey: true,
    count: null,
    countLabel: null
  },
  {
    stage: 5,
    title: 'Query',
    description: 'Ask questions about your document knowledge base.',
    icon: '💬',
    route: 'query',
    requiresKey: true,
    count: null,
    countLabel: null
  }
])

const getStageStatus = (stage) => {
  if (pipeline.pipelineStage >= stage) return 'complete'
  if (pipeline.pipelineStage === stage - 1) return 'active'
  return 'pending'
}

const canNavigate = (card) => pipeline.pipelineStage >= card.stage - 1

const navigate = (card) => {
  if (!canNavigate(card)) return
  router.push({ name: card.route })
}

const skipToExistingDb = () => {
  router.push({ name: 'embed', query: { skipToDb: '1' } })
}
</script>

<template>
  <div class="max-w-4xl mx-auto space-y-6">

    <!-- Banner from redirect -->
    <div v-if="bannerReason" class="alert-info">
      <span class="text-lg">ℹ️</span>
      <span>{{ bannerReason }}</span>
    </div>

    <!-- ── Demo mode: a simple "just ask" entry point ─────────────────── -->
    <template v-if="pipeline.isDemo">
      <div>
        <h1 class="text-2xl font-bold text-gray-900">Document Q&amp;A Demo</h1>
        <p class="text-gray-500 mt-1">
          Ask questions in plain language about a set of sample documents. Answers come only from
          the documents and cite their sources. Follow-up questions understand the conversation.
        </p>
      </div>

      <div class="card space-y-4">
        <div v-if="pipeline.profile">
          <p class="text-xs font-medium text-gray-500 uppercase tracking-wide mb-1">About this knowledge base</p>
          <p class="text-sm text-gray-700">{{ pipeline.profile.description }}</p>
          <div v-if="pipeline.profile.documents?.length" class="flex flex-wrap gap-1.5 mt-3">
            <span
              v-for="doc in pipeline.profile.documents"
              :key="doc"
              class="text-xs font-mono bg-gray-100 text-gray-600 rounded px-2 py-0.5"
            >📄 {{ doc }}</span>
          </div>
        </div>

        <div v-if="pipeline.healthStatus === 'down' || pipeline.healthStatus === 'degraded'" class="alert-error text-sm">
          <span>⚠️</span>
          <p>The demo is temporarily unavailable. Please try again later.</p>
        </div>
        <div v-if="startError" class="alert-error text-sm"><span>❌</span><p>{{ startError }}</p></div>

        <button
          @click="startDemo"
          :disabled="isStarting || pipeline.healthStatus !== 'ok'"
          class="btn-primary w-full"
        >
          {{ isStarting ? 'Starting…' : '💬 Start asking questions →' }}
        </button>

        <p class="text-xs text-gray-400 text-center">
          Read-only demo · up to {{ pipeline.demoInfo?.queriesPerDayPerVisitor }} questions per day ·
          uploading documents is turned off
        </p>
      </div>
    </template>

    <template v-else>
    <!-- Header -->
    <div>
      <h1 class="text-2xl font-bold text-gray-900">RAG Pipeline</h1>
      <p class="text-gray-500 mt-1">
        A retrieval-augmented generation system for your document knowledge base.
        Complete each stage in order to enable intelligent Q&amp;A.
      </p>
    </div>

    <!-- Server status (keys are configured on the API server, never in the browser) -->
    <div class="card">
      <div class="flex items-start justify-between">
        <div>
          <h2 class="font-semibold text-gray-800 flex items-center gap-2">
            <span>🖥️</span> Server Status
          </h2>
          <p class="text-sm text-gray-500 mt-0.5">API keys are configured securely on the server.</p>
        </div>
        <div class="flex items-center gap-2">
          <span v-if="pipeline.healthStatus === 'ok'" class="badge-complete">Ready</span>
          <span v-else-if="pipeline.healthStatus === 'degraded'" class="badge-error">Needs setup</span>
          <span v-else-if="pipeline.healthStatus === 'down'" class="badge-error">Offline</span>
          <span v-else class="badge-pending">Checking…</span>
          <button @click="recheck" :disabled="isChecking" class="btn-secondary text-xs py-1 px-3">
            {{ isChecking ? 'Checking…' : 'Re-check' }}
          </button>
        </div>
      </div>

      <!-- API not running -->
      <div v-if="pipeline.healthStatus === 'down'" class="alert-error mt-4 text-sm">
        <span>⚠️</span>
        <p>
          The API server is not responding. Start it with
          <code class="font-mono bg-red-100 px-1 py-0.5 rounded">cd WebAPI; dotnet run</code>
        </p>
      </div>

      <!-- Per-service status -->
      <div v-else-if="statusRows.length" class="mt-4 divide-y divide-gray-100">
        <div v-for="row in statusRows" :key="row.label" class="flex items-center justify-between py-2">
          <div>
            <p class="text-sm font-medium text-gray-700">{{ row.label }}</p>
            <p class="text-xs text-gray-400">{{ row.detail }}</p>
          </div>
          <span
            :class="[
              'text-xs font-medium flex items-center gap-1.5',
              row.ok ? 'text-green-600' : row.neutral ? 'text-gray-500' : 'text-red-500'
            ]"
          >
            <span :class="['w-2 h-2 rounded-full', row.ok ? 'bg-green-400' : row.neutral ? 'bg-gray-300' : 'bg-red-400']" />
            {{ row.text }}
          </span>
        </div>
        <p v-if="pipeline.health?.vectorStore?.message" class="pt-2 text-xs text-red-500 font-mono">
          {{ pipeline.health.vectorStore.message }}
        </p>
      </div>
    </div>

    <!-- Skip to existing DB -->
    <div v-if="hasExistingCollection && !pipeline.isDbReady" class="alert-info">
      <span class="text-lg">💡</span>
      <div>
        <p class="font-medium">Already ingested documents?</p>
        <p class="text-sm mt-0.5">
          If Qdrant already contains your data you can skip Stages 1–3.
          <button @click="skipToExistingDb" class="underline font-semibold hover:text-blue-900">
            Load existing collection →
          </button>
        </p>
      </div>
    </div>

    <!-- Stage Cards -->
    <div>
      <h2 class="text-lg font-semibold text-gray-800 mb-3">Pipeline Stages</h2>
      <div class="grid gap-3">
        <div
          v-for="card in stageCards"
          :key="card.stage"
          @click="navigate(card)"
          :class="[
            'flex items-start gap-4 p-4 rounded-xl border transition-all duration-200',
            getStageStatus(card.stage) === 'complete'
              ? 'bg-green-50 border-green-200 cursor-pointer hover:shadow-md'
              : getStageStatus(card.stage) === 'active'
                ? 'bg-primary-50 border-primary-300 cursor-pointer hover:shadow-md ring-1 ring-primary-300'
                : 'bg-gray-50 border-gray-200 cursor-not-allowed opacity-60'
          ]"
        >
          <!-- Stage number circle -->
          <div
            :class="[
              'w-9 h-9 rounded-full flex items-center justify-center text-sm font-bold flex-shrink-0 mt-0.5',
              getStageStatus(card.stage) === 'complete'
                ? 'bg-green-500 text-white'
                : getStageStatus(card.stage) === 'active'
                  ? 'bg-primary-500 text-white'
                  : 'bg-gray-300 text-gray-500'
            ]"
          >
            <template v-if="getStageStatus(card.stage) === 'complete'">✓</template>
            <template v-else>{{ card.stage }}</template>
          </div>

          <!-- Content -->
          <div class="flex-1">
            <div class="flex items-center gap-2">
              <span class="text-base">{{ card.icon }}</span>
              <h3 class="font-semibold text-gray-800">{{ card.title }}</h3>
            </div>
            <p class="text-sm text-gray-500 mt-0.5">{{ card.description }}</p>
            <p
              v-if="card.count !== null && card.count > 0"
              class="text-xs font-medium text-green-600 mt-1"
            >
              ✓ {{ card.count.toLocaleString() }} {{ card.countLabel }}
            </p>
          </div>

          <!-- Status badge -->
          <div class="flex-shrink-0">
            <span v-if="getStageStatus(card.stage) === 'complete'" class="badge-complete">Complete</span>
            <span v-else-if="getStageStatus(card.stage) === 'active'"  class="badge-active">Ready</span>
            <span v-else class="badge-pending">Pending</span>
          </div>
        </div>
      </div>
    </div>

    <!-- Reset button -->
    <div v-if="pipeline.pipelineStage > 0" class="flex justify-end">
      <button
        @click="pipeline.resetPipeline()"
        class="btn-danger"
      >
        🔄 Reset Pipeline
      </button>
    </div>
    </template>

  </div>
</template>
