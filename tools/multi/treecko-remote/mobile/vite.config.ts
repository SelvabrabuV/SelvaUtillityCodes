import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// In development the Vite server proxies the API and WebSocket to the agent on 127.0.0.1:47800.
// localhost is a secure context, so WebCrypto and WebCodecs work without HTTPS during development.
const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env ?? {};
const agent = env.TREECKO_AGENT_URL ?? 'http://127.0.0.1:47800';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': { target: agent, changeOrigin: false },
      '/ws': { target: agent.replace(/^http/, 'ws'), ws: true },
    },
  },
  build: {
    outDir: 'dist',
    sourcemap: false,
    target: 'es2022',
  },
  test: {
    environment: 'node',
    include: ['src/**/*.test.ts'],
  },
});
