import { createApp } from 'vue'
import { createPinia } from 'pinia'
import router from './router/index.js'
import App from './App.vue'
import './style.css'

console.log('🚀 [App] RAG Pipeline starting up')
console.log('📦 [App] Stack: Vue 3 · Pinia · Vue Router · TailwindCSS → .NET API (OpenAI + ChromaDB)')

const app   = createApp(App)
const pinia = createPinia()

app.use(pinia)
app.use(router)

app.mount('#app')

console.log('✅ [App] App mounted — navigate to the Dashboard to get started')
