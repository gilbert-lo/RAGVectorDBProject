<script setup>
import { ref, computed } from 'vue'
import { useRouter } from 'vue-router'
import { useChunker } from '@/composables/useChunker'
import { usePipelineStore } from '@/stores/usePipelineStore'
import ChunkPreview from '@/components/ChunkPreview.vue'

const router   = useRouter()
const pipeline = usePipelineStore()

const proceedToEmbed = () => {
  const query = pipeline.addToExistingMode ? { skipToDb: '1' } : {}
  router.push({ name: 'embed', query })
}

const {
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
} = useChunker()

const confirmed = ref(false)

const handlePreview = async () => {
  confirmed.value = false
  await previewChunkDocuments()
}

const handleConfirm = async () => {
  await chunkDocuments()
  if (!error.value) {
    confirmed.value = true
  }
}

const handleReset = () => {
  clearChunks()
  confirmed.value = false
}

// Estimated chunk count based on current settings and document sizes
const estimatedChunkCount = computed(() => {
  const totalChars = pipeline.documents.reduce((s, d) => s + d.pageContent.length, 0)
  if (totalChars === 0 || chunkSize.value === 0) return 0
  const stepSize = chunkSize.value - chunkOverlap.value
  return Math.ceil(totalChars / stepSize)
})
</script>

<template>
  <div class="max-w-3xl mx-auto space-y-6">

    <!-- Breadcrumb -->
    <div>
      <div class="flex items-center gap-2 text-sm text-gray-400 mb-1">
        <router-link to="/" class="hover:underline">Dashboard</router-link>
        <span>›</span>
        <router-link to="/load" class="hover:underline">Load</router-link>
        <span>›</span>
        <span class="text-gray-600 font-medium">Stage 2 — Chunk</span>
      </div>
      <h1 class="text-xl font-bold text-gray-900">✂️ Chunk Documents</h1>
      <p class="text-gray-500 text-sm mt-0.5">
        Split your documents into overlapping text chunks for accurate retrieval.
        {{ pipeline.documents.length }} source page(s) available.
      </p>
    </div>

    <!-- Error -->
    <div v-if="error" class="alert-error">
      <span>❌</span>
      <p>{{ error }}</p>
    </div>

    <!-- Config sliders -->
    <div class="card space-y-6">
      <h2 class="font-semibold text-gray-800">Chunking Configuration</h2>

      <!-- Chunk size -->
      <div>
        <div class="flex justify-between items-center mb-2">
          <label class="text-sm font-medium text-gray-700">Chunk Size</label>
          <span class="text-sm font-mono font-bold text-primary-700">{{ chunkSize }} chars</span>
        </div>
        <input
          v-model.number="chunkSize"
          type="range" min="100" max="2000" step="50"
          class="w-full h-2 rounded-lg appearance-none cursor-pointer"
        />
        <div class="flex justify-between text-xs text-gray-400 mt-1">
          <span>100</span><span>2000</span>
        </div>
        <p class="text-xs text-gray-400 mt-1">
          Larger chunks = more context per retrieval. Smaller = more granular matching.
        </p>
      </div>

      <!-- Chunk overlap -->
      <div>
        <div class="flex justify-between items-center mb-2">
          <label class="text-sm font-medium text-gray-700">Chunk Overlap</label>
          <span class="text-sm font-mono font-bold text-primary-700">{{ chunkOverlap }} chars</span>
        </div>
        <input
          v-model.number="chunkOverlap"
          type="range" min="0" max="500" step="25"
          class="w-full h-2 rounded-lg appearance-none cursor-pointer"
        />
        <div class="flex justify-between text-xs text-gray-400 mt-1">
          <span>0</span><span>500</span>
        </div>
        <p class="text-xs text-gray-400 mt-1">
          Overlap ensures clauses spanning chunk boundaries are still retrievable.
        </p>
      </div>

      <!-- Estimated stats -->
      <div class="flex gap-4 p-3 bg-gray-50 rounded-lg text-sm">
        <div>
          <p class="text-gray-500 text-xs">Est. chunks</p>
          <p class="font-bold text-gray-800">~{{ estimatedChunkCount.toLocaleString() }}</p>
        </div>
        <div>
          <p class="text-gray-500 text-xs">Source pages</p>
          <p class="font-bold text-gray-800">{{ pipeline.documents.length }}</p>
        </div>
      </div>

      <!-- Preview button -->
      <button
        @click="handlePreview"
        :disabled="isChunking || !pipeline.hasDocuments"
        class="btn-secondary w-full"
      >
        <template v-if="isChunking">
          <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
            <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
            <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
          </svg>
          Generating preview…
        </template>
        <template v-else>🔍 Preview First 5 Chunks</template>
      </button>
    </div>

    <!-- Chunk Preview -->
    <div v-if="previewCount > 0" class="space-y-3">
      <div class="flex items-center justify-between">
        <h3 class="font-semibold text-gray-700">
          Chunk Preview — avg {{ avgPreviewChunkSize }} chars per chunk
        </h3>
        <span class="text-sm text-gray-400">First {{ previewCount }} of ~{{ estimatedChunkCount }}</span>
      </div>
      <ChunkPreview
        v-for="(chunk, i) in previewChunks"
        :key="i"
        :chunk="chunk"
        :index="i + 1"
      />
    </div>

    <!-- Confirmed chunk stats -->
    <div v-if="chunkCount > 0 && confirmed" class="alert-success">
      <span>✅</span>
      <div>
        <p class="font-semibold">Chunking complete!</p>
        <p class="text-sm">
          Created <strong>{{ chunkCount.toLocaleString() }}</strong> chunks
          with an average size of <strong>{{ avgChunkSize }}</strong> characters.
        </p>
      </div>
    </div>

    <!-- Actions -->
    <div class="flex gap-3 justify-between">
      <button
        v-if="chunkCount > 0"
        @click="handleReset"
        class="btn-secondary"
      >
        Reset
      </button>

      <div class="flex gap-3 ml-auto">
        <button
          v-if="!confirmed"
          @click="handleConfirm"
          :disabled="isChunking || !pipeline.hasDocuments"
          class="btn-primary"
        >
          <template v-if="isChunking">
            <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
              <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
              <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
            </svg>
            Chunking…
          </template>
          <template v-else>✂️ Confirm &amp; Chunk All</template>
        </button>

        <button
          v-if="confirmed && chunkCount > 0"
          @click="proceedToEmbed"
          class="btn-primary"
        >
          Proceed to Stage 3: Embed &amp; Store →
        </button>
      </div>
    </div>

  </div>
</template>
