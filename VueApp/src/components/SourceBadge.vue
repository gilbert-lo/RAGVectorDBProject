<script setup>
import { computed } from 'vue'

const props = defineProps({
  /** Source reference from useQuery */
  source: {
    type: Object,
    required: true
    // { source: string, page?: number, type: string, snippet: string }
  }
})

const shortName = computed(() => {
  const name = props.source.source ?? 'Unknown'
  // Strip leading path segments and show max 24 chars
  const base = name.split(/[/\\]/).pop() ?? name
  return base.length > 24 ? base.slice(0, 21) + '…' : base
})

const typeIcon = computed(() => ({
  pdf:  '📕',
  docx: '📘',
  txt:  '📃'
}[props.source.type] ?? '📄'))

const tooltipText = computed(() => {
  let t = props.source.source
  if (props.source.page) t += ` (page ${props.source.page})`
  if (props.source.snippet) t += `\n\n${props.source.snippet}`
  return t
})
</script>

<template>
  <span
    :title="tooltipText"
    class="inline-flex items-center gap-1 px-2 py-1 rounded-md text-xs font-medium
           bg-indigo-50 text-indigo-700 border border-indigo-200
           hover:bg-indigo-100 transition-colors duration-150 cursor-default"
  >
    <span>{{ typeIcon }}</span>
    <span class="truncate max-w-[10rem]">{{ shortName }}</span>
    <template v-if="source.page !== undefined">
      <span class="text-indigo-400">·</span>
      <span class="text-indigo-500">p.{{ source.page }}</span>
    </template>
  </span>
</template>
