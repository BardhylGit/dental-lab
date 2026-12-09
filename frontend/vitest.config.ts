import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Tests never need the backend, a certificate or a running dev server: the API is mocked with MSW.
export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    restoreMocks: true,
    // Page tests click through several steps and the first render of a file loads a lazy chunk;
    // with many test files running in parallel, 5 s (the default) is too tight.
    testTimeout: 20_000,
  },
});
