import { api } from '@/services/apiClient'

/** Collections we already tried to profile in this browser session (don't retry on every page view). */
const attempted = new Set()

/**
 * Generate the knowledge-base profile in the background when a collection with documents has none yet
 * (e.g. it was built before profiles existed). Not awaited by callers: the UI shows generic suggestions
 * until the profile arrives, then switches to tailored ones.
 *
 * Skipped in demo mode (the API is read-only there — prepare the demo's profile beforehand).
 * If it fails, the "Generate" button on the profile card is still available.
 *
 * @param {ReturnType<typeof import('@/stores/usePipelineStore').usePipelineStore>} store
 * @param {{ name: string, exists: boolean, sources: string[], profile: object|null }} info - from GET /api/collection
 */
export async function ensureProfile(store, info) {
  if (store.isDemo || !info?.exists || !info.sources?.length || info.profile || store.profile) return
  if (attempted.has(info.name)) return
  attempted.add(info.name)

  console.log(`🧭 [Profile] "${info.name}" has no profile yet — generating it in the background`)
  store.profileGenerating = true
  try {
    store.setProfile(await api.regenerateProfile())
    console.log('✅ [Profile] Generated')
  } catch (err) {
    console.warn('⚠️ [Profile] Automatic generation failed (use the Generate button to retry):', err.message)
  } finally {
    store.profileGenerating = false
  }
}
