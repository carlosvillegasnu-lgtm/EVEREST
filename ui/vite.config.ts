import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  server: { port: 5173, proxy: { '/api': 'http://127.0.0.1:5199' } },
  build: { outDir: '../src/Everest.Api/wwwroot', emptyOutDir: true, chunkSizeWarningLimit: 1500 },
})
