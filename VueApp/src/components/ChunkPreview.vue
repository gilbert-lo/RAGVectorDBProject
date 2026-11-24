<script setup>
import { computed } from 'vue'

const props = defineProps({
  /** Chunk from the API: { pageContent, metadata } */
  chunk: {
    type: Object,
    required: true
    // { pageContent: string, metadata: { source, page?, type } }
  },
  /** 1-based display index */
  index: {
    type: Number,
    required: true
  }
})

const charCount  = computed(() => props.chunk.pageContent.length)
const wordCount  = computed(() => props.chunk.pageContent.trim().split(/\s+/).filter(Boolean).length)
const sourceName = computed(() => props.chunk.metadata?.source ?? 'Unknown')
const pageNum    = computed(() => props.chunk.metadata?.page   ?? null)

/** Truncate long chunks for display (full text in a tooltip/title) */
const displayText = computed(() =>
  props.chunk.pageContent.length > 400
    ? props.chunk.pageContent.slice(0, 400) + '…'
    : props.chunk.pageContent
)
</script>

<template>
  <div class="border border-gray-200 rounded-lg overflow-hidden bg-white">
    <!-- Header -->
    <div class="flex items-center justify-between px-4 py-2 bg-gray-50 border-b border-gray-200">
      <div class="flex items-center gap-2">
        <span class="text-xs font-bold text-gray-500 uppercase tracking-wide">
          Chunk {{ index }}
        </span>
        <span class="text-gray-300">·</span>
        <span class="text-xs text-gray-500 truncate max-w-xs" :title="sourceName">
          {{ sourceName }}
          <template v-if="pageNum !== null"> — p.{{ pageNum }}</template>
        </span>
      </div>
      <div class="flex items-center gap-3 text-xs text-gray-400 flex-shrink-0">
        <span>{{ charCount }} chars</span>
        <span>{{ wordCount }} words</span>
      </div>
    </div>

    <!-- Chunk text -->
    <div class="px-4 py-3">
      <p class="text-sm text-gray-700 leading-relaxed whitespace-pre-wrap font-mono">{{ displayText }}</p>
      <p v-if="props.chunk.pageContent.length > 400" class="text-xs text-gray-400 mt-1 italic">
        … {{ props.chunk.pageContent.length - 400 }} more characters
      </p>
    </div>
  </div>
</template>
