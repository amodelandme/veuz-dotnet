/// <reference types="vitest/config" />
import { fileURLToPath } from 'node:url';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// The compiled SPA is written straight into the .NET server's wwwroot (ADR-0002), so the
// shipped tool serves static files and never needs Node.js at runtime.
const serverWwwroot = fileURLToPath(new URL('../Veuz.Server/wwwroot', import.meta.url));

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: serverWwwroot,
    emptyOutDir: true,
  },
  server: {
    // `npm run dev`: proxy API calls to a locally running `veuz-dotnet --port 5199`.
    proxy: {
      '/api': 'http://127.0.0.1:5199',
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
  },
});
