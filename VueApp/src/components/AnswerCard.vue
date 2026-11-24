<script setup>
import SourceBadge from './SourceBadge.vue'

defineProps({
  /** ConversationEntry from useQuery */
  entry: {
    type: Object,
    required: true
    // { id, role, content, sources, timestamp, isError?, searchedFor? }
  }
})

const formatTime = (date) =>
  new Date(date).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
</script>

<template>
  <!-- Assistant answer card -->
  <div
    :class="[
      'rounded-xl p-4 shadow-sm border max-w-[85%]',
      entry.isError
        ? 'bg-red-50 border-red-200 text-red-800'
        : 'bg-white border-gray-200 text-gray-800'
    ]"
  >
    <!-- Header row -->
    <div class="flex items-center justify-between mb-2">
      <div class="flex items-center gap-2">
        <span class="text-base">{{ entry.isError ? '⚠️' : '🤖' }}</span>
        <span class="text-xs font-semibold text-gray-500 uppercase tracking-wide">
          {{ entry.isError ? 'Error' : 'AI Assistant' }}
        </span>
      </div>
      <span class="text-xs text-gray-400">{{ formatTime(entry.timestamp) }}</span>
    </div>

    <!-- Follow-up interpretation: shown when the question was rewritten using the conversation -->
    <p
      v-if="entry.searchedFor"
      class="text-xs text-gray-400 italic mb-2"
      :title="'Your follow-up was combined with the conversation to search the documents'"
    >
      🔁 Searched for: “{{ entry.searchedFor }}”
    </p>

    <!-- Answer text (preserves newlines) -->
    <p class="text-sm leading-relaxed whitespace-pre-wrap">{{ entry.content }}</p>

    <!-- Source citations -->
    <div v-if="entry.sources && entry.sources.length > 0" class="mt-3 pt-3 border-t border-gray-100">
      <p class="text-xs text-gray-400 mb-1.5 font-medium">Sources used:</p>
      <div class="flex flex-wrap gap-1.5">
        <SourceBadge
          v-for="(src, i) in entry.sources"
          :key="i"
          :source="src"
        />
      </div>
    </div>
  </div>
</template>
