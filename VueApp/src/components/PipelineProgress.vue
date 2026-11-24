<script setup>
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { usePipelineStore } from '@/stores/usePipelineStore'

const router = useRouter()
const pipeline = usePipelineStore()

/**
 * Determine the visual state of each step.
 * @param {number} stageNum - 1-indexed stage number
 * @returns {'complete'|'active'|'pending'}
 */
const getStatus = (stageNum) => {
  if (pipeline.pipelineStage >= stageNum) return 'complete'
  if (pipeline.pipelineStage === stageNum - 1) return 'active'
  return 'pending'
}

const canNavigate = (stage) => {
  const status = getStatus(stage.stage)
  return (status === 'complete' || status === 'active') && stage.route
}

const navigate = (stage) => {
  if (!canNavigate(stage)) return
  router.push({ name: stage.route })
}

const connectorFilled = (index) =>
  pipeline.pipelineStage > index + 1  // connector after step index
</script>

<template>
  <nav class="bg-white border-b border-gray-200 shadow-sm sticky top-0 z-30">
    <div class="max-w-5xl mx-auto px-4 py-3">
      <ol class="flex items-center">
        <template v-for="(stage, index) in pipeline.stageStatuses" :key="stage.stage">
          <!-- Step pill -->
          <li class="flex items-center">
            <button
              @click="navigate(stage)"
              :disabled="!canNavigate(stage)"
              :title="stage.label"
              :class="[
                'flex items-center gap-2 rounded-full px-3 py-1.5 text-sm font-medium transition-all duration-200',
                getStatus(stage.stage) === 'complete'
                  ? 'bg-green-100 text-green-800 hover:bg-green-200 cursor-pointer'
                  : getStatus(stage.stage) === 'active'
                    ? 'bg-primary-100 text-primary-800 ring-2 ring-primary-400'
                    : 'bg-gray-100 text-gray-400 cursor-not-allowed'
              ]"
            >
              <!-- Icon -->
              <span
                :class="[
                  'flex items-center justify-center w-6 h-6 rounded-full text-xs font-bold',
                  getStatus(stage.stage) === 'complete'
                    ? 'bg-green-500 text-white'
                    : getStatus(stage.stage) === 'active'
                      ? 'bg-primary-500 text-white animate-pulse'
                      : 'bg-gray-300 text-gray-500'
                ]"
              >
                <template v-if="getStatus(stage.stage) === 'complete'">✓</template>
                <template v-else>{{ stage.stage }}</template>
              </span>
              <!-- Label — hidden on very small screens -->
              <span class="hidden sm:inline">{{ stage.label }}</span>
            </button>
          </li>

          <!-- Connector line between steps -->
          <li
            v-if="index < pipeline.stageStatuses.length - 1"
            :class="[
              'flex-1 h-0.5 mx-1 min-w-4 rounded transition-colors duration-300',
              connectorFilled(index) ? 'bg-green-400' : 'bg-gray-200'
            ]"
            aria-hidden="true"
          />
        </template>
      </ol>
    </div>
  </nav>
</template>
