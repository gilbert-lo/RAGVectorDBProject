<script setup>
import { computed } from 'vue'

const props = defineProps({
  /** File info object from useDocumentLoader.fileInfoList */
  fileInfo: {
    type: Object,
    required: true
    // { name: string, size: number, type: 'pdf'|'docx'|'txt', pageCount: number, docCount: number }
  }
})

const formatSize = (bytes) => {
  if (bytes < 1024)       return `${bytes} B`
  if (bytes < 1_048_576)  return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1_048_576).toFixed(1)} MB`
}

const typeConfig = computed(() => ({
  pdf:  { icon: '📕', label: 'PDF',  bg: 'bg-red-50',    border: 'border-red-200',    text: 'text-red-700'  },
  docx: { icon: '📘', label: 'DOCX', bg: 'bg-blue-50',   border: 'border-blue-200',   text: 'text-blue-700' },
  txt:  { icon: '📃', label: 'TXT',  bg: 'bg-gray-50',   border: 'border-gray-200',   text: 'text-gray-700' }
}[props.fileInfo.type] ?? { icon: '📄', label: 'FILE', bg: 'bg-gray-50', border: 'border-gray-200', text: 'text-gray-700' }))
</script>

<template>
  <div
    :class="[
      'flex items-start gap-4 p-4 rounded-lg border transition-shadow duration-150 hover:shadow-sm',
      typeConfig.bg, typeConfig.border
    ]"
  >
    <!-- Type icon -->
    <div class="text-2xl flex-shrink-0 mt-0.5">{{ typeConfig.icon }}</div>

    <!-- File details -->
    <div class="flex-1 min-w-0">
      <p class="font-semibold text-gray-800 truncate" :title="fileInfo.name">
        {{ fileInfo.name }}
      </p>
      <div class="flex flex-wrap gap-3 mt-1 text-sm text-gray-500">
        <span>{{ formatSize(fileInfo.size) }}</span>
        <span v-if="fileInfo.type === 'pdf'">{{ fileInfo.pageCount }} page{{ fileInfo.pageCount !== 1 ? 's' : '' }}</span>
        <span>{{ fileInfo.docCount }} document{{ fileInfo.docCount !== 1 ? 's' : '' }} extracted</span>
      </div>
    </div>

    <!-- Type badge -->
    <span :class="['badge flex-shrink-0 font-mono font-bold', typeConfig.text, typeConfig.bg]">
      {{ typeConfig.label }}
    </span>
  </div>
</template>
