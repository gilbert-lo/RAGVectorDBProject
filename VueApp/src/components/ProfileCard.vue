<script setup>
defineProps({
  /** KnowledgeBaseProfile from the API, or null when none has been generated yet */
  profile: { type: Object, default: null },
  /** Show the Generate/Regenerate button (hidden in the read-only demo) */
  canRegenerate: { type: Boolean, default: true },
  isGenerating: { type: Boolean, default: false }
})

defineEmits(['regenerate'])

const formatDate = (iso) =>
  iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : ''
</script>

<template>
  <div class="rounded-xl border border-primary-100 bg-primary-50/40 p-4 space-y-3">
    <div class="flex items-start justify-between gap-3">
      <div>
        <p class="text-sm font-semibold text-gray-800">🧭 Knowledge base profile</p>
        <p class="text-xs text-gray-500 mt-0.5">
          Generated from the documents. It tailors the AI's instructions and the suggested questions.
        </p>
      </div>
      <button
        v-if="canRegenerate"
        @click="$emit('regenerate')"
        :disabled="isGenerating"
        class="btn-secondary text-xs py-1 px-3 flex-shrink-0"
      >
        {{ isGenerating ? 'Generating…' : (profile ? '🔄 Regenerate' : '✨ Generate') }}
      </button>
    </div>

    <template v-if="profile">
      <p class="text-sm text-gray-700">{{ profile.description }}</p>

      <div v-if="profile.keyTerms?.length" class="flex flex-wrap gap-1.5">
        <span
          v-for="term in profile.keyTerms"
          :key="term"
          class="text-xs bg-white border border-gray-200 text-gray-600 rounded-full px-2 py-0.5"
        >{{ term }}</span>
      </div>

      <div v-if="profile.suggestedQuestions?.length">
        <p class="text-xs font-medium text-gray-500 uppercase tracking-wide mb-1">Suggested questions</p>
        <ul class="text-sm text-gray-700 list-disc list-inside space-y-0.5">
          <li v-for="q in profile.suggestedQuestions" :key="q">{{ q }}</li>
        </ul>
      </div>

      <p class="text-xs text-gray-400">Generated {{ formatDate(profile.generatedAt) }}</p>
    </template>

    <p v-else class="text-sm text-gray-500 italic">
      No profile yet. {{ canRegenerate ? 'Generate one to get tailored answers and suggested questions.' : '' }}
    </p>
  </div>
</template>
