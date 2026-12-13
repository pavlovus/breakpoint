import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// The API (Breakpoint.Api, launchSettings "https" profile) listens on http://localhost:5101 in development.
const apiUrl = process.env.BREAKPOINT_API_URL ?? 'http://localhost:5101'

export default defineConfig({
  plugins: [react(), tailwindcss()],
  build: {
    // The control plane serves the SPA from its wwwroot (one deployable, ADR-001).
    outDir: '../src/Breakpoint.Api/wwwroot',
    emptyOutDir: true,
  },
  server: {
    // Same-origin in dev too: cookies + antiforgery behave exactly like in production.
    proxy: {
      '/api': apiUrl,
      '/health': apiUrl,
      '/hubs': { target: apiUrl, ws: true },
    },
  },
  test: {
    environment: 'jsdom',
    restoreMocks: true,
    setupFiles: ['./src/test/setup.ts'],
  },
})
