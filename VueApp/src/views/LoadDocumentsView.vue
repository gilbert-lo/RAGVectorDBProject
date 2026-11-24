<script setup>
import { ref } from 'vue'
import { useRouter } from 'vue-router'
import { useDocumentLoader } from '@/composables/useDocumentLoader'
import DocumentCard from '@/components/DocumentCard.vue'

const router = useRouter()

const {
  documents,
  fileInfoList,
  loadDocuments,
  clearDocuments,
  isLoading,
  error,
  documentCount,
  supportedExtensions
} = useDocumentLoader()

// ─── Drag-and-drop state ──────────────────────────────────────────────────
const isDragging    = ref(false)
const selectedFiles = ref([])

const onDragOver = (e) => {
  e.preventDefault()
  isDragging.value = true
}
const onDragLeave = () => { isDragging.value = false }

const onDrop = (e) => {
  e.preventDefault()
  isDragging.value = false
  const dropped = Array.from(e.dataTransfer?.files ?? [])
  if (dropped.length) addFiles(dropped)
}

const onFileInput = (e) => {
  const files = Array.from(e.target.files ?? [])
  if (files.length) addFiles(files)
  e.target.value = '' // reset so same file can be re-selected
}

const addFiles = (newFiles) => {
  // Avoid duplicates by name
  const existing = new Set(selectedFiles.value.map((f) => f.name))
  const unique   = newFiles.filter((f) => !existing.has(f.name))
  selectedFiles.value = [...selectedFiles.value, ...unique]
}

const removeFile = (index) => {
  selectedFiles.value = selectedFiles.value.filter((_, i) => i !== index)
}

const handleLoad = async () => {
  if (!selectedFiles.value.length) return
  await loadDocuments(selectedFiles.value)
}

const handleClear = () => {
  selectedFiles.value = []
  clearDocuments()
}

const formatSize = (bytes) => {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1_048_576) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1_048_576).toFixed(1)} MB`
}
</script>

<template>
  <div class="max-w-3xl mx-auto space-y-6">

    <!-- Page header -->
    <div>
      <div class="flex items-center gap-2 text-sm text-gray-400 mb-1">
        <router-link to="/" class="hover:underline">Dashboard</router-link>
        <span>›</span>
        <span class="text-gray-600 font-medium">Stage 1 — Load Documents</span>
      </div>
      <h1 class="text-xl font-bold text-gray-900">📄 Load Documents</h1>
      <p class="text-gray-500 mt-0.5 text-sm">
        Upload your documents. Supported formats: PDF, DOCX, TXT.
      </p>
    </div>

    <!-- Error alert -->
    <div v-if="error" class="alert-error">
      <span>❌</span>
      <pre class="whitespace-pre-wrap text-sm">{{ error }}</pre>
    </div>

    <!-- Drop zone -->
    <div
      @dragover="onDragOver"
      @dragleave="onDragLeave"
      @drop="onDrop"
      :class="[
        'border-2 border-dashed rounded-xl p-10 text-center transition-all duration-200',
        isDragging
          ? 'border-primary-400 bg-primary-50'
          : 'border-gray-300 bg-gray-50 hover:border-gray-400 hover:bg-gray-100'
      ]"
    >
      <div class="text-4xl mb-3">{{ isDragging ? '📥' : '☁️' }}</div>
      <p class="font-semibold text-gray-700">
        {{ isDragging ? 'Drop files here' : 'Drag & drop files here' }}
      </p>
      <p class="text-sm text-gray-400 mt-1">or</p>
      <label class="btn-secondary mt-3 cursor-pointer inline-flex">
        Browse files
        <input
          type="file"
          multiple
          accept=".pdf,.docx,.txt"
          class="sr-only"
          @change="onFileInput"
        />
      </label>
      <p class="text-xs text-gray-400 mt-3">
        Accepted: {{ supportedExtensions.join(', ') }}
      </p>
    </div>

    <!-- Selected file list (pre-load) -->
    <div v-if="selectedFiles.length > 0 && !documentCount" class="card space-y-3">
      <div class="flex items-center justify-between">
        <h3 class="font-semibold text-gray-700">
          Selected Files ({{ selectedFiles.length }})
        </h3>
        <button @click="handleClear" class="text-sm text-red-500 hover:underline">Remove all</button>
      </div>

      <ul class="divide-y divide-gray-100">
        <li
          v-for="(file, i) in selectedFiles"
          :key="file.name"
          class="flex items-center justify-between py-2 text-sm"
        >
          <span class="text-gray-700 truncate mr-4">{{ file.name }}</span>
          <div class="flex items-center gap-3 flex-shrink-0">
            <span class="text-gray-400">{{ formatSize(file.size) }}</span>
            <button
              @click="removeFile(i)"
              class="text-red-400 hover:text-red-600 transition-colors"
              title="Remove"
            >✕</button>
          </div>
        </li>
      </ul>

      <button
        @click="handleLoad"
        :disabled="isLoading"
        class="btn-primary w-full"
      >
        <template v-if="isLoading">
          <svg class="animate-spin h-4 w-4" fill="none" viewBox="0 0 24 24">
            <circle class="opacity-25" cx="12" cy="12" r="10" stroke="currentColor" stroke-width="4"/>
            <path class="opacity-75" fill="currentColor" d="M4 12a8 8 0 018-8v8H4z"/>
          </svg>
          Loading…
        </template>
        <template v-else>📂 Load {{ selectedFiles.length }} File{{ selectedFiles.length !== 1 ? 's' : '' }}</template>
      </button>
    </div>

    <!-- Loaded documents -->
    <div v-if="documentCount > 0" class="space-y-3">
      <div class="flex items-center justify-between">
        <h3 class="font-semibold text-gray-700">
          ✅ Loaded — {{ documentCount }} page/document(s) from {{ fileInfoList.length }} file(s)
        </h3>
        <button @click="handleClear" class="text-sm text-red-500 hover:underline">Clear</button>
      </div>

      <DocumentCard
        v-for="info in fileInfoList"
        :key="info.name"
        :file-info="info"
      />

      <div class="flex justify-end pt-2">
        <router-link to="/chunk" class="btn-primary">
          Proceed to Stage 2: Chunk Text →
        </router-link>
      </div>
    </div>

  </div>
</template>
