<script setup>
import { computed, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import PipelineProgress from '@/components/PipelineProgress.vue'
import { usePipelineStore } from '@/stores/usePipelineStore'

const route    = useRoute()
const pipeline = usePipelineStore()

onMounted(() => pipeline.refreshHealth())

/** Header dot: is the API up, and are OpenAI + Chroma configured on it? */
const backendDot = computed(() => ({
  ok:       { cls: 'bg-green-400',                title: 'API server ready' },
  degraded: { cls: 'bg-yellow-400',               title: 'API server is running but not fully configured' },
  down:     { cls: 'bg-red-400',                  title: 'API server not responding' },
  unknown:  { cls: 'bg-gray-300 animate-pulse',   title: 'Checking API server…' }
}[pipeline.healthStatus]))

const pageTitle = computed(() => {
  const titles = {
    'home':           '🏠 Dashboard',
    'load-documents': '📄 Load Documents',
    'chunk':          '✂️ Chunk Documents',
    'embed':          '🗄️ Vector Database',
    'query':          '💬 Query'
  }
  return titles[route.name] ?? 'RAG Pipeline'
})
</script>

<template>
  <div class="min-h-screen bg-gray-50 flex flex-col">

    <!-- ── Top app bar ─────────────────────────────────────────────────── -->
    <header class="bg-white border-b border-gray-200 shadow-sm">
      <div class="max-w-5xl mx-auto px-4 h-14 flex items-center justify-between">
        <router-link
          to="/"
          class="flex items-center gap-2 font-bold text-gray-800 hover:text-primary-700 transition-colors"
        >
          <span class="text-xl">🏢</span>
          <span class="hidden sm:inline">RAG Pipeline</span>
          <span class="sm:hidden">RAG</span>
        </router-link>

        <div class="flex items-center gap-4 text-sm text-gray-500">
          <!-- Stage indicator -->
          <span
            v-if="pipeline.isDemo"
            class="text-xs font-semibold uppercase tracking-wide bg-amber-100 text-amber-800 rounded px-2 py-0.5"
            title="Read-only demo with limited questions per day"
          >Demo</span>
          <span v-else-if="pipeline.pipelineStage > 0" class="hidden sm:flex items-center gap-1.5">
            <span class="w-2 h-2 rounded-full bg-green-400"></span>
            Stage {{ pipeline.pipelineStage }} / 5
          </span>

          <!-- Backend status dot -->
          <router-link
            to="/"
            :title="backendDot.title"
            :class="['w-2.5 h-2.5 rounded-full', backendDot.cls]"
          />

          <router-link to="/" class="hover:text-primary-600 transition-colors">Dashboard</router-link>
          <router-link
            v-if="pipeline.hasRagChain"
            to="/query"
            class="btn-primary text-xs py-1 px-3"
          >
            💬 Query
          </router-link>
        </div>
      </div>
    </header>

    <!-- ── Pipeline progress stepper ─────────────────────────────────── -->
    <PipelineProgress v-if="!pipeline.isDemo" />

    <!-- ── Main content ───────────────────────────────────────────────── -->
    <main class="flex-1 max-w-5xl w-full mx-auto px-4 py-6">
      <router-view v-slot="{ Component }">
        <transition name="fade" mode="out-in">
          <component :is="Component" />
        </transition>
      </router-view>
    </main>

    <!-- ── Footer ─────────────────────────────────────────────────────── -->
    <footer class="border-t border-gray-200 bg-white py-3 text-center text-xs text-gray-400">
      RAG Pipeline · Vue + .NET API · ChromaDB · GPT-4o
    </footer>

  </div>
</template>

<style scoped>
.fade-enter-active,
.fade-leave-active {
  transition: opacity 0.15s ease;
}
.fade-enter-from,
.fade-leave-to {
  opacity: 0;
}
</style>
