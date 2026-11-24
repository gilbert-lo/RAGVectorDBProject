import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath, URL } from 'node:url'

export default defineConfig({
  plugins: [vue()],

  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url))
    }
  },

  server: {
    proxy: {
      // .NET RAG API (../WebAPI). In production the API serves this app itself (same origin).
      '/api': {
        target: 'http://localhost:5080',
        changeOrigin: true
      }
    }
  }
})
