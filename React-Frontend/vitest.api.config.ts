import path from 'node:path'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Tests that talk to a running backend (skipped unless PSICX_API=1 or PSICX_SEED=1; see src/api/README.md).
export default defineConfig({
  plugins: [react()],
  resolve: { alias: { '@': path.resolve(import.meta.dirname, './src') } },
  test: { environment: 'node', include: ['src/api/**/*.test.{ts,tsx}'], testTimeout: 120_000, css: false },
})
