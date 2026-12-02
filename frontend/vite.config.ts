/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';
import tailwindcss from '@tailwindcss/vite';

// The .NET API listens on http://localhost:5080 (backend/DeskRAG.Api/Properties/launchSettings.json).
const apiTarget = process.env.DESKRAG_API_URL ?? 'http://localhost:5080';

export default defineConfig({
  plugins: [tailwindcss(), svelte()],
  // Tests import .svelte.ts modules, so resolve Svelte's browser build rather than the server one.
  resolve: process.env.VITEST ? { conditions: ['browser'] } : undefined,
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.ts'],
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
    },
  },
  preview: {
    port: 4173,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
    },
  },
});
